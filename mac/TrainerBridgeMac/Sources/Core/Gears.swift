import Foundation

public enum GearPreset: String, Codable, CaseIterable {
    case zwift = "Zwift (24)"
    case climbing = "Climbing (24)"
    case fine = "Fine (30)"
    case flatRoad = "FlatRoad (30)"
}

public enum RideMode: String, Codable {
    case sim = "SIM"
    case flat = "FLAT"
    case erg = "ERG"
    case sprint = "SPRINT"
}

public enum GearTable {
    public static let zwiftDefault: [Double] = [
        0.75, 0.87, 0.99, 1.11, 1.23, 1.38, 1.53, 1.68, 1.86, 2.04, 2.22, 2.40,
        2.61, 2.82, 3.03, 3.24, 3.49, 3.74, 3.99, 4.24, 4.54, 4.84, 5.14, 5.49,
    ]
    public static let climbing: [Double] = even(easiest: 0.50, hardest: 3.50, count: 24)
    public static let fine: [Double] = even(easiest: 0.50, hardest: 3.50, count: 30)
    public static let flatRoad: [Double] = even(easiest: 1.60, hardest: 5.00, count: 30)

    public static let startRatio: Double = 2.40

    public static func even(easiest: Double, hardest: Double, count: Int) -> [Double] {
        let n = max(2, min(60, count))
        return (0..<n).map { i in
            let r = easiest * pow(hardest / easiest, Double(i) / Double(n - 1))
            return (r * 1000.0).rounded() / 1000.0
        }
    }

    public static func ratios(for preset: GearPreset) -> [Double] {
        switch preset {
        case .zwift: return zwiftDefault
        case .climbing: return climbing
        case .fine: return fine
        case .flatRoad: return flatRoad
        }
    }

    public static func nearest(_ ratios: [Double], to ratio: Double) -> Int {
        guard !ratios.isEmpty, ratio > 0 else { return 1 }
        var best = 0
        for i in 1..<ratios.count {
            if abs(log(ratios[i] / ratio)) < abs(log(ratios[best] / ratio)) {
                best = i
            }
        }
        return best + 1
    }
}

public enum Physics {
    public static let g: Double = 9.80665
    public static let airDensity: Double = 1.225

    public static func speedMps(cadenceRpm: Double, gearRatio: Double, wheelCircumferenceM: Double) -> Double {
        max(0, cadenceRpm) / 60.0 * gearRatio * wheelCircumferenceM
    }

    public static func powerW(speedMps: Double, gradePercent: Double, massKg: Double, crr: Double, cda: Double, windMps: Double = 0) -> Double {
        let theta = atan(gradePercent / 100.0)
        let rolling = massKg * g * crr * cos(theta)
        let gravity = massKg * g * sin(theta)
        let air = speedMps + windMps
        let aero = 0.5 * airDensity * cda * air * abs(air)
        return (rolling + gravity + aero) * speedMps
    }
}

public final class GearBox {
    public private(set) var ratios: [Double]
    public private(set) var gear: Int
    public private(set) var chosenRatio: Double

    public var count: Int { ratios.count }
    public var ratio: Double { ratios[gear - 1] }

    public init(ratios: [Double], startGear: Int) {
        self.ratios = ratios
        self.gear = max(1, min(ratios.count, startGear))
        self.chosenRatio = ratios[self.gear - 1]
    }

    public func replace(ratios newRatios: [Double]) {
        guard !newRatios.isEmpty else { return }
        ratios = newRatios
        gear = GearTable.nearest(newRatios, to: chosenRatio)
    }

    @discardableResult
    public func up() -> Bool {
        guard gear < ratios.count else { return false }
        gear += 1
        chosenRatio = ratio
        return true
    }

    @discardableResult
    public func down() -> Bool {
        guard gear > 1 else { return false }
        gear -= 1
        chosenRatio = ratio
        return true
    }

    public func set(_ g: Int) {
        gear = max(1, min(ratios.count, g))
        chosenRatio = ratio
    }

    public func setRatio(_ r: Double) {
        guard r > 0 else { return }
        chosenRatio = r
        gear = GearTable.nearest(ratios, to: r)
    }
}

/// Virtual gears through the trainer's own FTMS simulation mode (calibrated for Van Rysel D500 V2).
public enum TrainerSimGears {
    public static let sentCw: Double = 0.01

    public static func forTrainer(app: SimParams, virtualRatio: Double, trainerSpeedMps: Double, cfg: BridgeConfig) -> SimParams {
        let k = virtualRatio / cfg.trainerGearRatio
        let crr = app.crr > 0 ? app.crr : cfg.crr
        let theta = atan(app.gradePercent * cfg.gradeScale / 100.0)
        let cw = 0.5 * Physics.airDensity * cfg.cda
        let air = k * max(0, trainerSpeedMps) + app.windMps
        let force = k * (cfg.totalMassKg * Physics.g * (crr * cos(theta) + sin(theta)) + cw * air * abs(air))
        let cwPart = cfg.trainerCwFactor * sentCw * trainerSpeedMps * trainerSpeedMps
        let sinT = max(-0.3, min(0.4, (force - cwPart) / (cfg.trainerSimMassKg * Physics.g) - crr))
        let grade = tan(asin(sinT)) * 100.0
        let roundedGrade = (max(-20.0, min(40.0, grade)) * 10.0).rounded() / 10.0
        return SimParams(windMps: 0, gradePercent: roundedGrade, crr: crr, cwKgPerM: sentCw)
    }
}

/// D500 cadence glitch fixer & coasting detector (ported directly from TrainerCadence.cs).
public final class TrainerCadence {
    public static let pushW: Double = 25
    private static let offRpm: Double = 10
    private static let offShare: Double = 0.15
    private static let steadyRpm: Double = 3
    private static let steadyFor: TimeInterval = 3
    private static let newGearShare: Double = 0.2
    private static let newGearFor: TimeInterval = 15
    private static let holdZero: TimeInterval = 4
    private static let holdUnpushed: TimeInterval = 2.5
    private static let lowShare: Double = 0.6
    private static let coastFor: TimeInterval = 3
    private static let coastDropKmh: Double = 1
    private static let coastDropShare: Double = 0.04
    private static let riseKmh: Double = 0.3

    private var k: Double
    private var learnt = false
    private var steadyRpmVal: Double = 0
    private var steadyKmhVal: Double = 0
    private var steadySince: Date?
    private var lastLearn: Date = .distantPast
    private var lastGoodAt: Date = .distantPast
    private var lastPushAt: Date = .distantPast
    private var lastGood: Double = 0
    private var lowSince: Date?
    private var lowTopKmh: Double = 0
    private var lowBottomKmh: Double = 0
    private var coastEndW: Double = 0

    public private(set) var replacing = false
    public private(set) var coasting = false

    public init(gearRatio: Double, wheelCircumferenceM: Double) {
        self.k = gearRatio * wheelCircumferenceM * 0.06
    }

    public func next(trainerRpm: Double?, speedKmh: Double, powerW: Int?, now: Date, targetW: Int? = nil) -> Double {
        let c = trainerRpm ?? 0
        let w = Double(powerW ?? 0)
        coasting = checkCoast(w: w, speedKmh: speedKmh, targetW: targetW, now: now)
        if coasting {
            replacing = false
            steadySince = nil
            return 0
        }
        learn(c: c, speedKmh: speedKmh, w: w, now: now)
        if w >= Self.pushW { lastPushAt = now }
        let fromSpeed = speedKmh / k
        replacing = learnt && w >= Self.pushW && speedKmh > 5 && (c <= 0 || abs(c - fromSpeed) > max(Self.offRpm, Self.offShare * fromSpeed))
        let result: Double
        if replacing {
            result = fromSpeed
        } else if c > 0 {
            result = c
        } else if speedKmh > 15 && now.timeIntervalSince(lastGoodAt) < Self.holdZero && now.timeIntervalSince(lastPushAt) < Self.holdUnpushed {
            result = lastGood
        } else {
            result = 0
        }
        if replacing || c > 0 {
            lastGood = result
            lastGoodAt = now
        }
        return result
    }

    private func checkCoast(w: Double, speedKmh: Double, targetW: Int?, now: Date) -> Bool {
        var lowW = max(Self.pushW, Self.lowShare * Double(targetW ?? 0))
        if coasting { lowW = max(lowW, coastEndW) }
        let low = w < lowW
        if !low || lowSince == nil || speedKmh > lowBottomKmh + Self.riseKmh {
            lowSince = low ? now : nil
            lowTopKmh = speedKmh
            lowBottomKmh = speedKmh
            return false
        }
        lowTopKmh = max(lowTopKmh, speedKmh)
        lowBottomKmh = min(lowBottomKmh, speedKmh)
        let isCoasting = now.timeIntervalSince(lowSince!) >= Self.coastFor &&
            (lowTopKmh - speedKmh) >= max(Self.coastDropKmh, Self.coastDropShare * lowTopKmh)
        if isCoasting && !coasting { coastEndW = lowW }
        return isCoasting
    }

    private func learn(c: Double, speedKmh: Double, w: Double, now: Date) {
        if c < 50 || c > 130 || w < 60 || speedKmh < 10 {
            steadySince = nil
            return
        }
        if steadySince == nil || abs(c - steadyRpmVal) > Self.steadyRpm || abs(speedKmh - steadyKmhVal) > max(1, 0.04 * steadyKmhVal) {
            steadySince = now
            steadyRpmVal = c
            steadyKmhVal = speedKmh
            return
        }
        let steady = now.timeIntervalSince(steadySince!)
        let newK = speedKmh / c
        let near = abs(newK - k) / k < Self.newGearShare
        if steady >= Self.steadyFor && (near || !learnt) {
            let a = learnt ? min(1, now.timeIntervalSince(lastLearn) / 10.0) : 1
            k += (newK - k) * a
            learnt = true
            lastLearn = now
        } else if steady >= Self.newGearFor {
            k = newK
            lastLearn = now
        }
    }
}
