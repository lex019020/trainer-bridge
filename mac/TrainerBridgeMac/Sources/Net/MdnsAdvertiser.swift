import Foundation
import Darwin

/// Registers DirCon (_wahoo-fitness-tnp._tcp) and OpenBikeControl (_openbikecontrol._tcp)
/// via macOS's built-in /usr/bin/dns-sd (Apple Bonjour).
public final class MdnsAdvertiser {
    private let lock = NSLock()
    private var dirConProc: Process?
    private var obcProc: Process?
    private var timer: DispatchSourceTimer?
    private var currentIp: String?
    private var stopped = false

    private var deviceName: String = "Trainer Bridge"
    private var dirConPort: Int = 36868
    private var serial: String = "20260001"
    private var obcPort: Int? = nil

    public private(set) var isRunning = false
    public private(set) var problem: String? = nil

    public init() {}

    public func start(deviceName: String, dirConPort: Int, serial: String, obcPort: Int?) {
        lock.lock()
        self.deviceName = deviceName
        self.dirConPort = dirConPort
        self.serial = serial
        self.obcPort = obcPort
        self.stopped = false
        lock.unlock()

        checkAndLaunch()

        let t = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .utility))
        t.schedule(deadline: .now() + 5, repeating: 5)
        t.setEventHandler { [weak self] in self?.checkAndLaunch() }
        t.resume()
        lock.lock()
        self.timer = t
        lock.unlock()
    }

    public func stop() {
        lock.lock()
        stopped = true
        timer?.cancel()
        timer = nil
        killProc(&dirConProc)
        killProc(&obcProc)
        isRunning = false
        lock.unlock()
    }

    deinit {
        stop()
    }

    private func checkAndLaunch() {
        lock.lock()
        defer { lock.unlock() }
        guard !stopped else { return }

        guard let (ip, mac) = Self.pickLanAddress() else {
            if currentIp != nil || problem == nil {
                Logger.shared.warn("mdns: no LAN IPv4 address yet (Wi-Fi/Ethernet?)")
            }
            killProc(&dirConProc)
            currentIp = nil
            problem = "No LAN IPv4"
            isRunning = false
            return
        }

        // DirCon proxy record (-P) needs its own host record ("Trainer-Bridge.local") with IPv4
        let hostName = deviceName.replacingOccurrences(of: " ", with: "-") + ".local"
        if dirConProc == nil || !(dirConProc?.isRunning ?? false) || currentIp != ip {
            killProc(&dirConProc)
            currentIp = ip
            let args = [
                "-P", deviceName, "_wahoo-fitness-tnp._tcp", "local", "\(dirConPort)",
                hostName, ip,
                "ble-service-uuids=0x1826,0x1818",
                "mac-address=\(mac)",
                "serial-number=\(serial)"
            ]
            dirConProc = launchDnsSd(args: args, label: "dircon \(hostName) -> \(ip):\(dirConPort)")
        }

        // OpenBikeControl plain service (-R)
        if let obcPort {
            if obcProc == nil || !(obcProc?.isRunning ?? false) {
                killProc(&obcProc)
                let args = [
                    "-R", deviceName, "_openbikecontrol._tcp", "local", "\(obcPort)",
                    "version=1",
                    "id=4242",
                    "name=\(deviceName)",
                    "service-uuids=\(BleUuids.obcServiceUuidString)",
                    "manufacturer=OpenBikeControl",
                    "model=Trainer Bridge"
                ]
                obcProc = launchDnsSd(args: args, label: "obc port \(obcPort)")
            }
        }

        let dirOk = dirConProc?.isRunning ?? false
        let obcOk = obcPort == nil || (obcProc?.isRunning ?? false)
        isRunning = dirOk && obcOk
        problem = isRunning ? nil : "dns-sd failed"
    }

    private func launchDnsSd(args: [String], label: String) -> Process? {
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/dns-sd")
        proc.arguments = args
        proc.standardOutput = FileHandle.nullDevice
        proc.standardError = FileHandle.nullDevice
        do {
            try proc.run()
            Logger.shared.info("mdns: registered \(label) (pid \(proc.processIdentifier))")
            return proc
        } catch {
            Logger.shared.error("mdns: failed to start dns-sd for \(label): \(error)")
            return nil
        }
    }

    private func killProc(_ proc: inout Process?) {
        if let p = proc {
            if p.isRunning { p.terminate() }
            proc = nil
        }
    }

    /// Finds the best active non-loopback IPv4 LAN address and a matching MAC address.
    public static func pickLanAddress() -> (ip: String, mac: String)? {
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0, let first = ifaddr else { return nil }
        defer { freeifaddrs(ifaddr) }

        var ips: [(name: String, ip: String, priority: Int)] = []
        var macs: [String: String] = [:]

        var ptr: UnsafeMutablePointer<ifaddrs>? = first
        while let p = ptr {
            defer { ptr = p.pointee.ifa_next }
            let flags = Int32(p.pointee.ifa_flags)
            guard (flags & IFF_UP) != 0, (flags & IFF_RUNNING) != 0, (flags & IFF_LOOPBACK) == 0 else { continue }
            guard let sa = p.pointee.ifa_addr else { continue }
            let name = String(cString: p.pointee.ifa_name)

            if sa.pointee.sa_family == UInt8(AF_LINK) {
                let sdl = sa.withMemoryRebound(to: sockaddr_dl.self, capacity: 1) { $0.pointee }
                let alen = Int(sdl.sdl_alen)
                if alen == 6 {
                    let base = UnsafeRawPointer(sa).advanced(by: MemoryLayout<sockaddr_dl>.offset(of: \.sdl_data)! + Int(sdl.sdl_nlen))
                    let bytes = (0..<6).map { base.load(fromByteOffset: $0, as: UInt8.self) }
                    macs[name] = bytes.map { String(format: "%02X", $0) }.joined(separator: "-")
                }
            } else if sa.pointee.sa_family == UInt8(AF_INET) {
                var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                if getnameinfo(sa, socklen_t(sa.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 {
                    let ip = String(cString: host)
                    if ip.hasPrefix("169.254.") || ip.hasPrefix("127.") { continue }
                    let prio: Int
                    if name == "en0" { prio = 0 }
                    else if name.hasPrefix("en") { prio = 1 }
                    else if name.hasPrefix("bridge") || name.hasPrefix("utun") { prio = 3 }
                    else { prio = 2 }
                    ips.append((name, ip, prio))
                }
            }
        }

        guard let best = ips.sorted(by: { $0.priority < $1.priority }).first else { return nil }
        let mac = macs[best.name] ?? "02-00-00-42-42-01"
        return (best.ip, mac)
    }
}
