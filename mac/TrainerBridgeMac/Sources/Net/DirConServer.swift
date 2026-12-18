import Foundation
import Network

// MARK: - DirCon Protocol Types

public enum DirConMsg: UInt8 {
    case discoverServices = 0x01
    case discoverCharacteristics = 0x02
    case read = 0x03
    case write = 0x04
    case enableNotifications = 0x05
    case notification = 0x06
    case echo = 0x07
}

public enum DirConRc: UInt8 {
    case success = 0
    case unknownMessage = 1
    case unexpectedError = 2
    case serviceNotFound = 3
    case characteristicNotFound = 4
    case notSupported = 5
    case writeFailed = 6
    case unknownProtocol = 7
}

public struct DirConProps: OptionSet {
    public let rawValue: UInt8
    public init(rawValue: UInt8) { self.rawValue = rawValue }
    public static let read     = DirConProps(rawValue: 0x01)
    public static let write    = DirConProps(rawValue: 0x02)
    public static let notify   = DirConProps(rawValue: 0x04)
    public static let indicate = DirConProps(rawValue: 0x08)
}

public struct WriteResult {
    public let rc: DirConRc
    public let indication: [UInt8]?
    public init(_ rc: DirConRc, indication: [UInt8]? = nil) {
        self.rc = rc
        self.indication = indication
    }
}

public final class VirtualCharacteristic {
    public let uuid: UUID
    public let props: DirConProps
    public var onRead: (() -> [UInt8])?
    public var onWrite: (([UInt8]) -> WriteResult)?
    public var onSubscribed: (() -> [UInt8]?)?
    public var quiet: Bool
    public var notifyAlways: Bool

    public var canNotify: Bool { !props.intersection([.notify, .indicate]).isEmpty }

    public init(
        uuid: UUID,
        props: DirConProps,
        quiet: Bool = false,
        notifyAlways: Bool = false,
        onRead: (() -> [UInt8])? = nil,
        onWrite: (([UInt8]) -> WriteResult)? = nil,
        onSubscribed: (() -> [UInt8]?)? = nil
    ) {
        self.uuid = uuid
        self.props = props
        self.quiet = quiet
        self.notifyAlways = notifyAlways
        self.onRead = onRead
        self.onWrite = onWrite
        self.onSubscribed = onSubscribed
    }
}

public struct VirtualService {
    public let uuid: UUID
    public let characteristics: [VirtualCharacteristic]
    public init(uuid: UUID, characteristics: [VirtualCharacteristic]) {
        self.uuid = uuid
        self.characteristics = characteristics
    }
}

// MARK: - DirCon TCP Server

public final class DirConServer {
    private static let headerSize = 6
    private static let version: UInt8 = 1
    private static let maxRequestPayload = 16 + 512

    private let services: [VirtualService]
    private let charsByUuid: [UUID: VirtualCharacteristic]
    private let port: UInt16
    private let queue = DispatchQueue(label: "bridge.dircon")
    private var listener: NWListener?
    private var sessions: [Int: Session] = [:]
    private var nextId = 1

    public var replyInWriteResponse: Bool = true
    public var onClientsChanged: ((Int) -> Void)?

    public var clientCount: Int {
        queue.sync { sessions.count }
    }

    public init(services: [VirtualService], port: Int) {
        self.services = services
        var map: [UUID: VirtualCharacteristic] = [:]
        for s in services {
            for c in s.characteristics where map[c.uuid] == nil {
                map[c.uuid] = c
            }
        }
        self.charsByUuid = map
        self.port = UInt16(port)
    }

    public func start() throws {
        let params = NWParameters.tcp
        params.allowLocalEndpointReuse = true
        let l = try NWListener(using: params, on: NWEndpoint.Port(rawValue: port)!)
        l.stateUpdateHandler = { state in
            switch state {
            case .ready:
                Logger.shared.info("dircon: listening on TCP port \(self.port)")
            case .failed(let err):
                Logger.shared.error("dircon: listener failed: \(err)")
            default:
                break
            }
        }
        l.newConnectionHandler = { [weak self] conn in
            self?.accept(conn)
        }
        l.start(queue: queue)
        self.listener = l
    }

    public func stop() {
        queue.async {
            self.listener?.cancel()
            self.listener = nil
            for s in self.sessions.values { s.close() }
            self.sessions.removeAll()
        }
    }

    public func notify(uuid: UUID, value: [UInt8]) {
        queue.async {
            let always = self.charsByUuid[uuid]?.notifyAlways == true
            for s in self.sessions.values {
                if always || s.isSubscribed(uuid) {
                    s.sendNotification(uuid: uuid, value: value)
                }
            }
        }
    }

    private func accept(_ conn: NWConnection) {
        let id = nextId
        nextId += 1
        let session = Session(id: id, conn: conn, server: self)
        sessions[id] = session
        Logger.shared.info("dircon #\(id): connected from \(conn.endpoint)")
        let count = sessions.count
        DispatchQueue.main.async { self.onClientsChanged?(count) }
        session.start(on: queue)
    }

    fileprivate func removeSession(_ id: Int) {
        guard sessions.removeValue(forKey: id) != nil else { return }
        Logger.shared.info("dircon #\(id): disconnected")
        let count = sessions.count
        DispatchQueue.main.async { self.onClientsChanged?(count) }
    }

    private final class Session {
        let id: Int
        let conn: NWConnection
        unowned let server: DirConServer
        private var buffer: [UInt8] = []
        private var subs: Set<UUID> = []
        private var quietCounts: [UUID: Int] = [:]
        private var closed = false

        init(id: Int, conn: NWConnection, server: DirConServer) {
            self.id = id
            self.conn = conn
            self.server = server
        }

        func isSubscribed(_ uuid: UUID) -> Bool { subs.contains(uuid) }

        func start(on queue: DispatchQueue) {
            conn.stateUpdateHandler = { [weak self] state in
                guard let self else { return }
                switch state {
                case .failed, .cancelled:
                    self.close()
                default:
                    break
                }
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

        private func receiveNext() {
            conn.receive(minimumIncompleteLength: 1, maximumLength: 4096) { [weak self] data, _, isComplete, err in
                guard let self, !self.closed else { return }
                if let data, !data.isEmpty {
                    self.buffer.append(contentsOf: data)
                    self.drainBuffer()
                }
                if isComplete || err != nil {
                    self.close()
                } else {
                    self.receiveNext()
                }
            }
        }

        private func drainBuffer() {
            while buffer.count >= DirConServer.headerSize {
                let len = Int(buffer.readUInt16BE(4))
                if len > DirConServer.maxRequestPayload {
                    Logger.shared.warn("dircon #\(id): bogus payload length \(len), closing")
                    close()
                    return
                }
                let frameLen = DirConServer.headerSize + len
                if buffer.count < frameLen { break }
                let ver = buffer[0]
                let msgId = buffer[1]
                let seq = buffer[2]
                let payload = Array(buffer[DirConServer.headerSize..<frameLen])
                buffer.removeFirst(frameLen)
                handleFrame(version: ver, msgId: msgId, seq: seq, payload: payload)
            }
        }

        private func handleFrame(version: UInt8, msgId: UInt8, seq: UInt8, payload: [UInt8]) {
            if version != DirConServer.version {
                sendFrame(id: msgId, seq: seq, rc: .unknownProtocol, payload: [])
                return
            }
            guard let msg = DirConMsg(rawValue: msgId) else {
                Logger.shared.info("dircon #\(id): unknown msg 0x\(String(format: "%02X", msgId))")
                sendFrame(id: msgId, seq: seq, rc: .unknownMessage, payload: [])
                return
            }

            switch msg {
            case .discoverServices:
                let out = server.services.flatMap { BleUuids.toBytes($0.uuid) }
                let names = server.services.map { BleUuids.shortName($0.uuid) }.joined(separator: ", ")
                Logger.shared.info("dircon #\(id): discover services -> \(names)")
                sendFrame(id: msgId, seq: seq, rc: .success, payload: out)

            case .discoverCharacteristics where payload.count >= 16:
                guard let su = BleUuids.fromBytes(payload[0..<16]),
                      let svc = server.services.first(where: { $0.uuid == su }) else {
                    sendFrame(id: msgId, seq: seq, rc: .serviceNotFound, payload: [])
                    return
                }
                var out = BleUuids.toBytes(su)
                for c in svc.characteristics {
                    out.append(contentsOf: BleUuids.toBytes(c.uuid))
                    out.append(c.props.rawValue)
                }
                Logger.shared.info("dircon #\(id): discover chars \(BleUuids.shortName(su)) -> \(svc.characteristics.count) chars")
                sendFrame(id: msgId, seq: seq, rc: .success, payload: out)

            case .read where payload.count >= 16:
                guard let cu = BleUuids.fromBytes(payload[0..<16]),
                      let c = server.charsByUuid[cu] else {
                    sendFrame(id: msgId, seq: seq, rc: .characteristicNotFound, payload: [])
                    return
                }
                guard c.props.contains(.read), let onRead = c.onRead else {
                    sendFrame(id: msgId, seq: seq, rc: .notSupported, payload: [])
                    return
                }
                let val = onRead()
                Logger.shared.info("dircon #\(id): read \(BleUuids.shortName(cu)) -> [\(val.hexString)]")
                sendFrame(id: msgId, seq: seq, rc: .success, payload: BleUuids.toBytes(cu) + val)

            case .write where payload.count >= 16:
                guard let cu = BleUuids.fromBytes(payload[0..<16]),
                      let c = server.charsByUuid[cu] else {
                    sendFrame(id: msgId, seq: seq, rc: .characteristicNotFound, payload: [])
                    return
                }
                guard c.props.contains(.write), let onWrite = c.onWrite else {
                    sendFrame(id: msgId, seq: seq, rc: .notSupported, payload: [])
                    return
                }
                let data = Array(payload.dropFirst(16))
                let res = onWrite(data)
                var replyPayload = BleUuids.toBytes(cu)
                if server.replyInWriteResponse, let ind = res.indication {
                    replyPayload.append(contentsOf: ind)
                }
                sendFrame(id: msgId, seq: seq, rc: res.rc, payload: replyPayload)
                if let ind = res.indication, (subs.contains(cu) || c.notifyAlways) {
                    sendNotification(uuid: cu, value: ind)
                }

            case .enableNotifications where payload.count >= 16:
                guard let cu = BleUuids.fromBytes(payload[0..<16]),
                      let c = server.charsByUuid[cu] else {
                    sendFrame(id: msgId, seq: seq, rc: .characteristicNotFound, payload: [])
                    return
                }
                guard c.canNotify else {
                    sendFrame(id: msgId, seq: seq, rc: .notSupported, payload: [])
                    return
                }
                let on = payload.count < 17 || payload[16] != 0
                if on { subs.insert(cu) } else { subs.remove(cu) }
                Logger.shared.info("dircon #\(id): notifications \(BleUuids.shortName(cu)) \(on ? "on" : "off")")
                sendFrame(id: msgId, seq: seq, rc: .success, payload: BleUuids.toBytes(cu))
                if on, let first = c.onSubscribed?() {
                    sendNotification(uuid: cu, value: first)
                }

            case .echo:
                sendFrame(id: msgId, seq: seq, rc: .success, payload: payload)

            default:
                sendFrame(id: msgId, seq: seq, rc: .unknownMessage, payload: [])
            }
        }

        func sendNotification(uuid: UUID, value: [UInt8]) {
            guard !closed else { return }
            if let c = server.charsByUuid[uuid], c.quiet {
                let n = quietCounts[uuid] ?? 0
                quietCounts[uuid] = n + 1
                if n < 3 {
                    Logger.shared.info("dircon #\(id): notify \(BleUuids.shortName(uuid)) [\(value.hexString)] (first ones only)")
                }
            } else {
                Logger.shared.info("dircon #\(id): notify \(BleUuids.shortName(uuid)) [\(value.hexString)]")
            }
            sendFrame(id: DirConMsg.notification.rawValue, seq: 0, rc: .success, payload: BleUuids.toBytes(uuid) + value)
        }

        private func sendFrame(id msgId: UInt8, seq: UInt8, rc: DirConRc, payload: [UInt8]) {
            guard !closed else { return }
            let body = rc == .success ? payload : []
            let len = UInt16(body.count)
            var frame: [UInt8] = [
                DirConServer.version,
                msgId,
                seq,
                rc.rawValue,
                UInt8((len >> 8) & 0xFF),
                UInt8(len & 0xFF)
            ]
            frame.append(contentsOf: body)
            conn.send(content: Data(frame), completion: .contentProcessed { _ in })
        }
    }
}
