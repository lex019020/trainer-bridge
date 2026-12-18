import Foundation

public struct ClickButtons: OptionSet, Hashable, CustomStringConvertible {
    public let rawValue: Int
    public init(rawValue: Int) { self.rawValue = rawValue }

    public static let plus  = ClickButtons(rawValue: 1 << 0)
    public static let b     = ClickButtons(rawValue: 1 << 1)
    public static let a     = ClickButtons(rawValue: 1 << 2)
    public static let y     = ClickButtons(rawValue: 1 << 3)
    public static let z     = ClickButtons(rawValue: 1 << 4)

    // Left puck
    public static let left  = ClickButtons(rawValue: 1 << 5)
    public static let up    = ClickButtons(rawValue: 1 << 6)
    public static let right = ClickButtons(rawValue: 1 << 7)
    public static let down  = ClickButtons(rawValue: 1 << 8)
    public static let minus = ClickButtons(rawValue: 1 << 9)

    public var description: String {
        var names: [String] = []
        if contains(.plus)  { names.append("+") }
        if contains(.b)     { names.append("B") }
        if contains(.a)     { names.append("A") }
        if contains(.y)     { names.append("Y") }
        if contains(.z)     { names.append("Z") }
        if contains(.left)  { names.append("Left") }
        if contains(.up)    { names.append("Up") }
        if contains(.right) { names.append("Right") }
        if contains(.down)  { names.append("Down") }
        if contains(.minus) { names.append("-") }
        return names.isEmpty ? "None" : names.joined(separator: ",")
    }
}

public enum ClickSide: String {
    case right = "click-right"
    case left = "click-left"
}

public enum ClickUnlock: String {
    case unknown
    case enabled
    case notEnabled
}

public enum ZwiftClickProtocol {
    public static let zwiftCompanyId: UInt16 = 0x094A
    public static let handshake: [UInt8] = [0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x04] // "RideOn" 02 04
    public static let initGet: [UInt8] = [0x00, 0x08, 0x80, 0x08]

    public static let opControllerNotification: UInt8 = 0x23
    public static let opBattery: UInt8 = 0x19
    public static let opEmpty: UInt8 = 0x15
    public static let opReset: UInt8 = 0x18
    public static let opDeviceInfo: UInt8 = 0x2A
    public static let opVendor: UInt8 = 0xFF

    // Button bits (0 = pressed)
    private static let bitA: UInt32 = 0x10
    private static let bitB: UInt32 = 0x20
    private static let bitY: UInt32 = 0x40
    private static let bitZ: UInt32 = 0x80 | 0x100
    private static let bitPlus: UInt32 = 0x1000 | 0x2000

    private static let bitLeft: UInt32 = 0x1
    private static let bitUp: UInt32 = 0x2
    private static let bitRight: UInt32 = 0x4
    private static let bitDown: UInt32 = 0x8
    private static let bitMinus: UInt32 = 0x100 | 0x200

    public static func isHandshakeReply(_ frame: [UInt8]) -> Bool {
        frame.count >= 6 && Array(frame[0..<6]) == Array(handshake[0..<6])
    }

    public static func buttonMap(_ frame: [UInt8]) -> UInt32? {
        guard frame.count >= 2, frame[0] == opControllerNotification else { return nil }
        guard let v = ProtobufLite.varint(Array(frame.dropFirst()), field: 1) else { return nil }
        return UInt32(truncatingIfNeeded: v)
    }

    public static func battery(_ frame: [UInt8]) -> Int? {
        guard frame.count >= 2, frame[0] == opBattery else { return nil }
        guard let v = ProtobufLite.varint(Array(frame.dropFirst()), field: 2) else { return nil }
        return Int(v)
    }

    public static func pressed(_ map: UInt32, side: ClickSide) -> ClickButtons {
        let down = ~map
        var r: ClickButtons = []
        switch side {
        case .right:
            if (down & bitPlus) != 0 { r.insert(.plus) }
            if (down & bitB) != 0    { r.insert(.b) }
            if (down & bitA) != 0    { r.insert(.a) }
            if (down & bitY) != 0    { r.insert(.y) }
            if (down & bitZ) != 0    { r.insert(.z) }
        case .left:
            if (down & bitLeft) != 0  { r.insert(.left) }
            if (down & bitUp) != 0    { r.insert(.up) }
            if (down & bitRight) != 0 { r.insert(.right) }
            if (down & bitDown) != 0  { r.insert(.down) }
            if (down & bitMinus) != 0 { r.insert(.minus) }
        }
        return r
    }

    public static func status(_ frame: [UInt8]) -> (field: Int, mode: Int)? {
        guard frame.count >= 4, frame[0] == opVendor, frame[1] == 0x05 else { return nil }
        let msg = Array(frame.dropFirst(3))
        for field in [93, 95] {
            if let inner = ProtobufLite.bytes(msg, field: field) {
                let mode = Int(ProtobufLite.varint(inner, field: 2) ?? 0)
                return (field, mode)
            }
        }
        return nil
    }

    public static func isLock(_ frame: [UInt8]) -> Bool {
        if let st = status(frame) { return st.field == 93 && st.mode == 1 }
        return false
    }

    public static func isChallenge(_ frame: [UInt8]) -> Bool {
        frame.count >= 3 && frame[0] == opVendor && frame[1] == 0x03
    }
}

public final class ClickEdgeDetector {
    public private(set) var held: ClickButtons = []
    public private(set) var released: ClickButtons = []

    public init() {}

    public func feed(_ pressed: ClickButtons) -> ClickButtons {
        let rising = pressed.subtracting(held)
        released = held.subtracting(pressed)
        held = pressed
        return rising
    }

    public func reset() -> ClickButtons {
        let was = held
        held = []
        released = []
        return was
    }
}

public final class LeftUnlockCheck {
    public static let firstBefore: TimeInterval = 12
    public static let decideAt: TimeInterval = 30
    public static let lockAfter: TimeInterval = 55

    private let lock = NSLock()
    private var start: Date?
    private var challenges = 0
    private var early = false
    private var repeatSeen = false
    private var framesAfterLock = false
    private var lockFrameSeen = false

    public init() {}

    public func reset(now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        start = now
        challenges = 0
        early = false
        repeatSeen = false
        framesAfterLock = false
        lockFrameSeen = false
    }

    public func noteChallenge(now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        guard let s = start else { return }
        let up = now.timeIntervalSince(s)
        if up >= Self.decideAt { return }
        challenges += 1
        if challenges == 1 && up < Self.firstBefore { early = true }
        else { repeatSeen = true }
    }

    public func noteButtonFrame(now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        if let s = start, now.timeIntervalSince(s) >= Self.lockAfter {
            framesAfterLock = true
        }
    }

    public func noteLock() {
        lock.lock(); defer { lock.unlock() }
        lockFrameSeen = true
    }

    public func upSeconds(now: Date = Date()) -> TimeInterval {
        lock.lock(); defer { lock.unlock() }
        guard let s = start else { return 0 }
        return now.timeIntervalSince(s)
    }

    public func verdict(now: Date = Date()) -> ClickUnlock {
        lock.lock(); defer { lock.unlock() }
        guard let s = start else { return .unknown }
        if lockFrameSeen { return .notEnabled }
        if framesAfterLock { return .enabled }
        if repeatSeen { return .notEnabled }
        if now.timeIntervalSince(s) >= Self.decideAt && early { return .enabled }
        return .unknown
    }
}

public enum ProtobufLite {
    public static func bytes(_ msg: [UInt8], field: Int) -> [UInt8]? {
        var p = 0
        while p < msg.count {
            guard let key = readVarint(msg, &p) else { return nil }
            let f = Int(key >> 3), wire = Int(key & 7)
            switch wire {
            case 0: if readVarint(msg, &p) == nil { return nil }
            case 1: if !skip(msg, &p, 8) { return nil }
            case 2:
                guard let len = readVarint(msg, &p), len <= UInt64(msg.count - p) else { return nil }
                let n = Int(len)
                if f == field { return Array(msg[p..<(p + n)]) }
                p += n
            case 5: if !skip(msg, &p, 4) { return nil }
            default: return nil
            }
        }
        return nil
    }

    public static func varint(_ msg: [UInt8], field: Int) -> UInt64? {
        var p = 0
        while p < msg.count {
            guard let key = readVarint(msg, &p) else { return nil }
            let f = Int(key >> 3), wire = Int(key & 7)
            switch wire {
            case 0:
                guard let v = readVarint(msg, &p) else { return nil }
                if f == field { return v }
            case 1: if !skip(msg, &p, 8) { return nil }
            case 2:
                guard let len = readVarint(msg, &p), len <= UInt64(msg.count - p) else { return nil }
                p += Int(len)
            case 5: if !skip(msg, &p, 4) { return nil }
            default: return nil
            }
        }
        return nil
    }

    private static func skip(_ b: [UInt8], _ p: inout Int, _ n: Int) -> Bool {
        guard b.count - p >= n else { return false }
        p += n
        return true
    }

    private static func readVarint(_ b: [UInt8], _ p: inout Int) -> UInt64? {
        var value: UInt64 = 0
        var shift: UInt64 = 0
        while shift < 64 && p < b.count {
            let x = b[p]
            p += 1
            value |= UInt64(x & 0x7F) << shift
            if (x & 0x80) == 0 { return value }
            shift += 7
        }
        return nil
    }
}
