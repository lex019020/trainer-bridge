import Foundation

// MARK: - Bluetooth SIG & Zwift UUIDs

public enum BleUuids {
    public static func short(_ v: UInt16) -> UUID {
        let hex = String(format: "0000%04x-0000-1000-8000-00805f9b34fb", v)
        return UUID(uuidString: hex)!
    }

    public static func shortName(_ u: UUID) -> String {
        let s = u.uuidString.uppercased()
        if s.hasPrefix("0000") && s.hasSuffix("-0000-1000-8000-00805F9B34FB") {
            let start = s.index(s.startIndex, offsetBy: 4)
            let end = s.index(s.startIndex, offsetBy: 8)
            return String(s[start..<end])
        }
        return s
    }

    public static func toBytes(_ u: UUID) -> [UInt8] {
        var bytes = [UInt8](repeating: 0, count: 16)
        withUnsafeBytes(of: u.uuid) { raw in
            for i in 0..<16 { bytes[i] = raw[i] }
        }
        return bytes
    }

    public static func fromBytes(_ b: ArraySlice<UInt8>) -> UUID? {
        guard b.count >= 16 else { return nil }
        let a = Array(b.prefix(16))
        let tuple: uuid_t = (
            a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7],
            a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]
        )
        return UUID(uuid: tuple)
    }

    // FTMS (0x1826)
    public static let ftmsService = short(0x1826)
    public static let ftmsFeature = short(0x2ACC)
    public static let indoorBikeData = short(0x2AD2)
    public static let trainingStatus = short(0x2AD3)
    public static let supportedResistanceRange = short(0x2AD6)
    public static let supportedPowerRange = short(0x2AD8)
    public static let ftmsControlPoint = short(0x2AD9)
    public static let fitnessMachineStatus = short(0x2ADA)

    // Cycling Power (0x1818)
    public static let cyclingPowerService = short(0x1818)
    public static let cyclingPowerMeasurement = short(0x2A63)
    public static let cyclingPowerFeature = short(0x2A65)
    public static let sensorLocation = short(0x2A5D)

    // Battery (0x180F)
    public static let batteryService = short(0x180F)
    public static let batteryLevel = short(0x2A19)

    // Zwift Click v2
    public static let clickService = short(0xFC82)
    public static let clickServiceAlt = UUID(uuidString: "00000001-19ca-4651-86e5-fa29dcdd09d1")!
    public static let clickAsync = UUID(uuidString: "00000002-19ca-4651-86e5-fa29dcdd09d1")!
    public static let clickSyncRx = UUID(uuidString: "00000003-19ca-4651-86e5-fa29dcdd09d1")!
    public static let clickSyncTx = UUID(uuidString: "00000004-19ca-4651-86e5-fa29dcdd09d1")!

    // OpenBikeControl
    public static let obcServiceUuidString = "d273f680-d548-419d-b9d1-fa0472345229"
}

// MARK: - Little/Big Endian helpers

public extension Array where Element == UInt8 {
    func readUInt16LE(_ offset: Int) -> UInt16 {
        UInt16(self[offset]) | (UInt16(self[offset + 1]) << 8)
    }

    func readInt16LE(_ offset: Int) -> Int16 {
        Int16(bitPattern: readUInt16LE(offset))
    }

    func readUInt16BE(_ offset: Int) -> UInt16 {
        (UInt16(self[offset]) << 8) | UInt16(self[offset + 1])
    }

    var hexString: String {
        map { String(format: "%02X", $0) }.joined(separator: " ")
    }
}

public func writeUInt16LE(_ v: UInt16) -> [UInt8] {
    [UInt8(v & 0xFF), UInt8((v >> 8) & 0xFF)]
}

public func writeInt16LE(_ v: Int16) -> [UInt8] {
    writeUInt16LE(UInt16(bitPattern: v))
}

public func writeUInt32LE(_ v: UInt32) -> [UInt8] {
    [
        UInt8(v & 0xFF),
        UInt8((v >> 8) & 0xFF),
        UInt8((v >> 16) & 0xFF),
        UInt8((v >> 24) & 0xFF),
    ]
}

// MARK: - FTMS

public enum FtmsOp: UInt8 {
    case requestControl = 0x00
    case reset = 0x01
    case setTargetSpeed = 0x02
    case setTargetInclination = 0x03
    case setTargetResistance = 0x04
    case setTargetPower = 0x05
    case setTargetHeartRate = 0x06
    case startOrResume = 0x07
    case stopOrPause = 0x08
    case setIndoorBikeSimulation = 0x11
    case setWheelCircumference = 0x12
    case spinDownControl = 0x13
    case setTargetedCadence = 0x14
    case responseCode = 0x80
}

public enum FtmsResult: UInt8, CustomStringConvertible {
    case success = 0x01
    case opCodeNotSupported = 0x02
    case invalidParameter = 0x03
    case operationFailed = 0x04
    case controlNotPermitted = 0x05

    public var description: String {
        switch self {
        case .success: return "Success"
        case .opCodeNotSupported: return "OpCodeNotSupported"
        case .invalidParameter: return "InvalidParameter"
        case .operationFailed: return "OperationFailed"
        case .controlNotPermitted: return "ControlNotPermitted"
        }
    }
}

public struct SimParams: Equatable, CustomStringConvertible {
    public var windMps: Double
    public var gradePercent: Double
    public var crr: Double
    public var cwKgPerM: Double

    public static let flat = SimParams(windMps: 0, gradePercent: 0, crr: 0.004, cwKgPerM: 0.51)

    public init(windMps: Double, gradePercent: Double, crr: Double, cwKgPerM: Double) {
        self.windMps = windMps
        self.gradePercent = gradePercent
        self.crr = crr
        self.cwKgPerM = cwKgPerM
    }

    public static func parse(_ payload: [UInt8]) -> SimParams {
        let wind = payload.count >= 2 ? Double(payload.readInt16LE(0)) / 1000.0 : 0
        let grade = payload.count >= 4 ? Double(payload.readInt16LE(2)) / 100.0 : 0
        let crr = payload.count >= 5 ? Double(payload[4]) / 10000.0 : 0.004
        let cw = payload.count >= 6 ? Double(payload[5]) / 100.0 : 0.51
        return SimParams(windMps: wind, gradePercent: grade, crr: crr, cwKgPerM: cw)
    }

    public func encode() -> [UInt8] {
        let w = clampInt16(windMps * 1000.0)
        let g = clampInt16(gradePercent * 100.0)
        let r = UInt8(max(0, min(255, Int((crr * 10000.0).rounded()))))
        let c = UInt8(max(0, min(255, Int((cwKgPerM * 100.0).rounded()))))
        return [FtmsOp.setIndoorBikeSimulation.rawValue] + writeInt16LE(w) + writeInt16LE(g) + [r, c]
    }

    private func clampInt16(_ v: Double) -> Int16 {
        Int16(max(Double(Int16.min), min(Double(Int16.max), v.rounded())))
    }

    public var description: String {
        String(format: "grade %.2f%% wind %.2f m/s crr %.4f cw %.2f", gradePercent, windMps, crr, cwKgPerM)
    }
}

public struct IndoorBikeData: Equatable {
    public var speedKmh: Double?
    public var cadenceRpm: Double?
    public var powerW: Int?
    public var heartRate: Int?

    public static func parse(_ b: [UInt8]) -> IndoorBikeData? {
        guard b.count >= 2 else { return nil }
        let flags = Int(b.readUInt16LE(0))
        var p = 2
        var speed: Double?
        var cadence: Double?
        var power: Int?
        var hr: Int?

        func need(_ n: Int) -> Bool { p + n <= b.count }

        if (flags & 0x0001) == 0 {
            guard need(2) else { return nil }
            speed = Double(b.readUInt16LE(p)) / 100.0
            p += 2
        }
        if (flags & 0x0002) != 0 { p += 2 } // avg speed
        if (flags & 0x0004) != 0 {
            guard need(2) else { return nil }
            cadence = Double(b.readUInt16LE(p)) / 2.0
            p += 2
        }
        if (flags & 0x0008) != 0 { p += 2 } // avg cadence
        if (flags & 0x0010) != 0 { p += 3 } // total distance
        if (flags & 0x0020) != 0 { p += 2 } // resistance level
        if (flags & 0x0040) != 0 {
            guard need(2) else { return nil }
            power = Int(b.readInt16LE(p))
            p += 2
        }
        if (flags & 0x0080) != 0 { p += 2 } // avg power
        if (flags & 0x0100) != 0 { p += 5 } // expended energy
        if (flags & 0x0200) != 0 {
            if need(1) { hr = Int(b[p]); p += 1 }
        }
        return IndoorBikeData(speedKmh: speed, cadenceRpm: cadence, powerW: power, heartRate: hr)
    }

    public func encode() -> [UInt8] {
        var flags: UInt16 = 0x0004 | 0x0040 // cadence + power; bit0=0 means instantaneous speed present
        if heartRate != nil { flags |= 0x0200 }
        let sp = UInt16(max(0, min(65535, Int(((speedKmh ?? 0) * 100.0).rounded()))))
        let cad = UInt16(max(0, min(65535, Int(((cadenceRpm ?? 0) * 2.0).rounded()))))
        let pw = Int16(max(Int(Int16.min), min(Int(Int16.max), powerW ?? 0)))
        var out = writeUInt16LE(flags) + writeUInt16LE(sp) + writeUInt16LE(cad) + writeInt16LE(pw)
        if let h = heartRate {
            out.append(UInt8(max(0, min(255, h))))
        }
        return out
    }
}

public enum TrainerCommand: Equatable, CustomStringConvertible {
    case power(Int)
    case simulation(SimParams)
    case resistance(Double)

    public func encode() -> [UInt8] {
        switch self {
        case .power(let w): return Ftms.setTargetPower(w)
        case .simulation(let s): return s.encode()
        case .resistance(let r): return Ftms.setTargetResistance(r)
        }
    }

    public var description: String {
        switch self {
        case .power(let w): return "SetTargetPower \(w) W"
        case .simulation(let s): return "SetSimulation \(s)"
        case .resistance(let r): return String(format: "SetTargetResistance %.1f", r)
        }
    }
}

public enum Ftms {
    public static func requestControl() -> [UInt8] { [FtmsOp.requestControl.rawValue] }
    public static func reset() -> [UInt8] { [FtmsOp.reset.rawValue] }
    public static func start() -> [UInt8] { [FtmsOp.startOrResume.rawValue] }

    public static func setTargetPower(_ watts: Int) -> [UInt8] {
        let w = Int16(max(0, min(Int(Int16.max), watts)))
        return [FtmsOp.setTargetPower.rawValue] + writeInt16LE(w)
    }

    public static func setTargetResistance(_ level: Double) -> [UInt8] {
        let v = UInt8(max(0, min(255, Int((level * 10.0).rounded()))))
        return [FtmsOp.setTargetResistance.rawValue, v]
    }

    public static func response(_ requestOp: UInt8, _ result: FtmsResult) -> [UInt8] {
        [FtmsOp.responseCode.rawValue, requestOp, result.rawValue]
    }

    public static func statusTargetPower(_ watts: Int) -> [UInt8] {
        let w = Int16(max(0, min(Int(Int16.max), watts)))
        return [0x08] + writeInt16LE(w)
    }

    public static func statusSimulation(_ s: SimParams) -> [UInt8] {
        var e = s.encode()
        e[0] = 0x12
        return e
    }

    public static func statusReset() -> [UInt8] { [0x01] }
    public static func statusStarted() -> [UInt8] { [0x04] }
    public static func statusStopped() -> [UInt8] { [0x02, 0x01] }
    public static func statusTargetResistance(_ level: UInt8) -> [UInt8] { [0x07, level] }

    public static func feature(machine: UInt32, target: UInt32) -> [UInt8] {
        writeUInt32LE(machine) + writeUInt32LE(target)
    }

    public static func range(min minV: Int16, max maxV: Int16, step: UInt16) -> [UInt8] {
        writeInt16LE(minV) + writeInt16LE(maxV) + writeUInt16LE(step)
    }

    public static func describe(_ cp: [UInt8]) -> String {
        guard !cp.isEmpty else { return "(empty)" }
        let p = Array(cp.dropFirst())
        switch FtmsOp(rawValue: cp[0]) {
        case .requestControl: return "RequestControl"
        case .reset: return "Reset"
        case .startOrResume: return "Start"
        case .stopOrPause: return "Stop(\(p.first ?? 0))"
        case .setTargetPower where p.count >= 2: return "SetTargetPower \(p.readInt16LE(0)) W"
        case .setTargetResistance where p.count >= 1: return String(format: "SetTargetResistance %.1f", Double(p[0]) / 10.0)
        case .setIndoorBikeSimulation: return "SetSimulation \(SimParams.parse(p))"
        case .setWheelCircumference where p.count >= 2: return String(format: "SetWheelCircumference %.1f mm", Double(p.readUInt16LE(0)) / 10.0)
        case .spinDownControl: return "SpinDown"
        case .responseCode where p.count >= 2:
            let req = FtmsOp(rawValue: p[0]).map { "\($0)" } ?? String(format: "0x%02X", p[0])
            let res = FtmsResult(rawValue: p[1]).map { "\($0)" } ?? String(format: "0x%02X", p[1])
            return "Response(\(req): \(res))"
        default: return String(format: "op 0x%02X [%@]", cp[0], cp.hexString)
        }
    }
}

// MARK: - Cycling Power & Crank Synthesizer

public enum CyclingPower {
    public static func encode(powerW: Int, crankRevs: UInt16, crankEventTime1024: UInt16) -> [UInt8] {
        let flags: UInt16 = 0x0020 // crank revolution data present
        let pw = Int16(max(0, min(Int(Int16.max), powerW)))
        return writeUInt16LE(flags) + writeInt16LE(pw) + writeUInt16LE(crankRevs) + writeUInt16LE(crankEventTime1024)
    }
}

public final class CrankSynth {
    private var revs: Double = 0
    private var eventTime: Double = 0
    private var now: Double = 0

    public var crankRevs: UInt16 { UInt16(Int64(revs) & 0xFFFF) }
    public var eventTime1024: UInt16 { UInt16(Int64(eventTime * 1024.0) & 0xFFFF) }

    public init() {}

    public func advance(cadenceRpm: Double, dtSeconds: Double) {
        now += dtSeconds
        guard cadenceRpm > 0 else { return }
        let before = floor(revs)
        revs += (cadenceRpm / 60.0) * dtSeconds
        let after = floor(revs)
        if after > before {
            let frac = (revs - after) / (cadenceRpm / 60.0)
            eventTime = now - frac
        }
    }
}
