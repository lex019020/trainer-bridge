import Foundation

public struct BridgeConfig: Codable {
    // Discovered CoreBluetooth peripheral UUIDs (empty = auto-discover)
    public var trainerUuid: String = ""
    public var rightClickUuid: String = ""
    public var leftClickUuid: String = ""

    // Network
    public var deviceName: String = "Trainer Bridge"
    public var serialNumber: String = "20260001"
    public var dirConPort: Int = 36868
    public var obcPort: Int = 36867
    public var obcEnabled: Bool = true

    // Rider & Physics (calibrated for Van Rysel D500 V2)
    public var riderMassKg: Double = 75.0
    public var bikeMassKg: Double = 10.0
    public var totalMassKg: Double { riderMassKg + bikeMassKg }
    public var wheelCircumferenceM: Double = 2.105
    public var cda: Double = 0.40
    public var crr: Double = 0.004
    public var gradeScale: Double = 1.0
    public var trainerGearRatio: Double = 2.6
    public var trainerSimMassKg: Double = 85.0
    public var trainerCwFactor: Double = 0.26

    // Gears & Modes
    public var gearPreset: GearPreset = .zwift
    public var startGear: Int = 12
    public var maxPowerW: Int = 1000
    public var ergIntensityStep: Int = 5
    public var ownErgStepW: Int = 10
    public var sprintsInGears: Bool = true
    public var sprintJump: Double = 2.0
    public var sprintMinW: Int = 400
    public var rideSwitchHoldMs: Int = 2500
    public var gearRepeatDelayMs: Int = 500
    public var gearRepeatMs: Int = 250

    // Click keep-alive (RESET before sleep/lock)
    public var rightKeepAliveSeconds: Int = 50
    public var leftKeepAliveSeconds: Int = 40

    // Also forward shift presses to OpenBikeControl (0x01/0x02) if user wants native MyWhoosh shifting test
    public var forwardShiftsToObc: Bool = false

    // UI
    public var showOverlay: Bool = true
    public var overlayX: Double? = nil
    public var overlayY: Double? = nil

    public init() {}

    public static var appSupportDir: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        let dir = base.appendingPathComponent("TrainerBridge", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    public static var configURL: URL { appSupportDir.appendingPathComponent("config.json") }
    public static var logURL: URL { appSupportDir.appendingPathComponent("bridge.log") }

    public static func load() -> BridgeConfig {
        guard let data = try? Data(contentsOf: configURL),
              let cfg = try? JSONDecoder().decode(BridgeConfig.self, from: data) else {
            let fresh = BridgeConfig()
            fresh.save()
            return fresh
        }
        return cfg
    }

    public func save() {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let data = try? enc.encode(self) {
            try? data.write(to: Self.configURL, options: .atomic)
        }
    }
}

public final class Logger {
    public static let shared = Logger()
    private let queue = DispatchQueue(label: "bridge.log")
    private let df: DateFormatter
    private var recentLines: [String] = []
    private let maxRecent = 200

    public var onLog: ((String) -> Void)?

    private init() {
        df = DateFormatter()
        df.dateFormat = "HH:mm:ss.SSS"
        // Start fresh session separator
        appendLine("=== TrainerBridge Mac started (\(ISO8601DateFormatter().string(from: Date()))) ===")
    }

    public func info(_ msg: String) { write("INFO", msg) }
    public func warn(_ msg: String) { write("WARN", msg) }
    public func error(_ msg: String) { write("ERR ", msg) }

    public func recent() -> [String] {
        queue.sync { recentLines }
    }

    private func write(_ level: String, _ msg: String) {
        let line = "[\(df.string(from: Date()))] [\(level)] \(msg)"
        queue.async {
            self.recentLines.append(line)
            if self.recentLines.count > self.maxRecent {
                self.recentLines.removeFirst(self.recentLines.count - self.maxRecent)
            }
            self.appendLine(line)
            let cb = self.onLog
            if let cb {
                DispatchQueue.main.async { cb(line) }
            }
        }
        print(line)
        fflush(stdout)
    }

    private func appendLine(_ line: String) {
        guard let data = (line + "\n").data(using: .utf8) else { return }
        let url = BridgeConfig.logURL
        if FileManager.default.fileExists(atPath: url.path),
           let fh = try? FileHandle(forWritingTo: url) {
            fh.seekToEndOfFile()
            fh.write(data)
            try? fh.close()
        } else {
            try? data.write(to: url)
        }
    }
}
