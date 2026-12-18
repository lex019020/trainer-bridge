import Foundation
import Network

/// OpenBikeControl TCP server (_openbikecontrol._tcp) for MyWhoosh steering, UI navigation,
/// camera, emotes, and optional native virtual shifting buttons.
public final class ObcServer {
    public static let msgPing: UInt8 = 0x00
    public static let msgButtonState: UInt8 = 0x01
    public static let msgDeviceStatus: UInt8 = 0x02
    public static let msgHaptic: UInt8 = 0x03
    public static let msgAppInfo: UInt8 = 0x04

    // Standard OpenBikeControl Button IDs
    public enum ButtonId: UInt8 {
        case shiftUp = 0x01
        case shiftDown = 0x02
        case navUp = 0x10
        case navDown = 0x11
        case navLeft = 0x12
        case navRight = 0x13
        case select = 0x14
        case back = 0x15
        case menu = 0x16
        case home = 0x17
        case steerLeft = 0x18
        case steerRight = 0x19
        case brake = 0x1A
        case rideOn = 0x20
        case wave = 0x21
        case ergUp = 0x30
        case ergDown = 0x31
        case camera = 0x40
        case hudToggle = 0x41
    }

    private let port: UInt16
    private let queue = DispatchQueue(label: "bridge.obc")
    private var listener: NWListener?
    private var sessions: [Int: Session] = [:]
    private var statusTimer: DispatchSourceTimer?
    private var nextId = 1

    public var batteryProvider: (() -> Int?)?
    public var onClientsChanged: ((Int) -> Void)?
    public var onAppInfo: ((String) -> Void)?
    public private(set) var appInfo: String? = nil

    public var clientCount: Int {
        queue.sync { sessions.count }
    }

    public init(port: Int) {
        self.port = UInt16(port)
    }

    public func start() throws {
        let params = NWParameters.tcp
        params.allowLocalEndpointReuse = true
        let l = try NWListener(using: params, on: NWEndpoint.Port(rawValue: port)!)
        l.stateUpdateHandler = { state in
            switch state {
            case .ready:
                Logger.shared.info("obc: listening on TCP port \(self.port)")
            case .failed(let err):
                Logger.shared.error("obc: listener failed: \(err)")
            default:
                break
            }
        }
        l.newConnectionHandler = { [weak self] conn in
            self?.accept(conn)
        }
        l.start(queue: queue)
        self.listener = l

        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now() + 30, repeating: 30)
        t.setEventHandler { [weak self] in self?.broadcastStatus() }
        t.resume()
        self.statusTimer = t
    }

    public func stop() {
        queue.async {
            self.statusTimer?.cancel()
            self.statusTimer = nil
            self.listener?.cancel()
            self.listener = nil
            for s in self.sessions.values { s.close() }
            self.sessions.removeAll()
        }
    }

    public func sendButton(_ id: UInt8, pressed: Bool) {
        let msg = Data([Self.msgButtonState, id, pressed ? 0x01 : 0x00])
        queue.async {
            for s in self.sessions.values {
                s.send(msg)
            }
        }
    }

    public func tapButton(_ id: UInt8, durationMs: Int = 120) {
        sendButton(id, pressed: true)
        queue.asyncAfter(deadline: .now() + .milliseconds(durationMs)) { [weak self] in
            self?.sendButton(id, pressed: false)
        }
    }

    private func broadcastStatus() {
        let pct = batteryProvider?()
        let b: UInt8 = (pct != nil && pct! >= 0 && pct! <= 100) ? UInt8(pct!) : 0xFF
        let msg = Data([Self.msgDeviceStatus, b, 0x01])
        for s in sessions.values { s.send(msg) }
    }

    private func accept(_ conn: NWConnection) {
        let id = nextId
        nextId += 1
        let s = Session(id: id, conn: conn, server: self)
        sessions[id] = s
        Logger.shared.info("obc #\(id): connected from \(conn.endpoint)")
        let count = sessions.count
        DispatchQueue.main.async { self.onClientsChanged?(count) }
        s.start(on: queue)
    }

    fileprivate func removeSession(_ id: Int) {
        guard sessions.removeValue(forKey: id) != nil else { return }
        Logger.shared.info("obc #\(id): disconnected")
        let count = sessions.count
        DispatchQueue.main.async { self.onClientsChanged?(count) }
    }

    fileprivate func noteAppInfo(_ info: String) {
        self.appInfo = info
        DispatchQueue.main.async { self.onAppInfo?(info) }
    }

    private final class Session {
        let id: Int
        let conn: NWConnection
        unowned let server: ObcServer
        private var buffer: [UInt8] = []
        private var closed = false

        init(id: Int, conn: NWConnection, server: ObcServer) {
            self.id = id
            self.conn = conn
            self.server = server
        }

        func start(on queue: DispatchQueue) {
            conn.stateUpdateHandler = { [weak self] state in
                if case .failed = state { self?.close() }
                if case .cancelled = state { self?.close() }
            }
            conn.start(queue: queue)
            receiveNext()
        }

        func close() {
            guard !closed else { return }
            closed = true
            conn.cancel()
            server.removeSession(id)
        }

        func send(_ data: Data) {
            guard !closed else { return }
            conn.send(content: data, completion: .contentProcessed { _ in })
        }

        private func receiveNext() {
            conn.receive(minimumIncompleteLength: 1, maximumLength: 2048) { [weak self] data, _, isComplete, err in
                guard let self, !self.closed else { return }
                if let data, !data.isEmpty {
                    self.buffer.append(contentsOf: data)
                    self.drainBuffer()
                }
                if isComplete || err != nil { self.close() }
                else { self.receiveNext() }
            }
        }

        private func drainBuffer() {
            while !buffer.isEmpty {
                let used = consume(buffer)
                if used <= 0 { break }
                buffer.removeFirst(used)
            }
        }

        private func consume(_ b: [UInt8]) -> Int {
            switch b[0] {
            case ObcServer.msgPing:
                return 1
            case ObcServer.msgHaptic:
                return b.count >= 4 ? 4 : 0
            case ObcServer.msgAppInfo:
                guard let (info, used) = parseAppInfo(b) else { return 0 }
                Logger.shared.info("obc #\(id): AppInfo = \(info)")
                server.noteAppInfo(info)
                return used
            default:
                var n = 1
                while n < b.count && b[n] != ObcServer.msgPing && b[n] != ObcServer.msgHaptic && b[n] != ObcServer.msgAppInfo {
                    n += 1
                }
                Logger.shared.info("obc #\(id): unknown [\(Array(b[0..<n]).hexString)]")
                return n
            }
        }

        private func parseAppInfo(_ b: [UInt8]) -> (String, Int)? {
            guard b.count >= 3 else { return nil }
            var p = 2
            let idLen = Int(b[p]); p += 1
            guard b.count >= p + idLen + 1 else { return nil }
            let appId = String(bytes: b[p..<(p + idLen)], encoding: .utf8) ?? "?"
            p += idLen
            let verLen = Int(b[p]); p += 1
            guard b.count >= p + verLen + 1 else { return nil }
            let appVer = String(bytes: b[p..<(p + verLen)], encoding: .utf8) ?? "?"
            p += verLen
            let count = Int(b[p]); p += 1
            guard b.count >= p + count else { return nil }
            let buttons = b[p..<(p + count)].map { String(format: "0x%02X", $0) }
            let btnStr = count == 0 ? "all" : buttons.joined(separator: " ")
            return ("\(appId) \(appVer) buttons: [\(btnStr)]", p + count)
        }
    }
}
