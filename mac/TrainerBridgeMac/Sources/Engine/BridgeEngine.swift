import Foundation
import AppKit

public struct BridgeSnapshot {
    public var gear: Int
    public var gearCount: Int
    public var mode: RideMode
    public var menuControlMode: Bool
    public var ergIntensityPct: Int
    public var targetPowerW: Int?
    public var powerW: Int
    public var cadenceRpm: Int
    public var speedKmh: Double
    public var gradePercent: Double
    public var trainerState: LinkState
    public var trainerName: String
    public var rightClickState: LinkState
    public var rightBattery: Int?
    public var leftClickState: LinkState
    public var leftBattery: Int?
    public var leftUnlock: ClickUnlock
    public var dirConClients: Int
    public var obcClients: Int
    public var obcAppInfo: String?
    public var mdnsRunning: Bool
    public var holdProgress: Double // 0..1 while holding B
    public var holdLabel: String
    public var lastAction: String
}

public final class BridgeEngine {
    private let lock = NSLock()
    public private(set) var config: BridgeConfig
    public let ble: BleManager
    public let mdns: MdnsAdvertiser
    public private(set) var dircon: DirConServer!
    public private(set) var obc: ObcServer?

    private let simGearBox: GearBox
    private let flatGearBox: GearBox
    private let trainerCadence: TrainerCadence
    private let crankSynth = CrankSynth()

    // Ride state
    private var appMode: RideMode = .sim // what MyWhoosh last commanded (.sim or .erg)
    private var rideMode: RideMode = .sim // active mode (.sim, .flat, .erg, .sprint)
    private var userOverrideMode: RideMode? = nil
    private var menuControlMode = false
    private var lastSimFromApp: SimParams = .flat
    private var lastErgFromAppW: Int = 150
    private var prevErgFromAppW: Int = 150
    private var ergIntensityPct: Int = 100
    private var ownErgW: Int = 150
    private var lastCpReply: [UInt8]? = nil
    private var lastCpWrite: [UInt8]? = nil
    private var lastCpLogTime: Date = .distantPast
    private var lastTrainerData: IndoorBikeData? = nil
    private var filteredCadence: Double = 0
    private var lastVirtualSpeedKmh: Double = 0
    private var noClientsSince: Date = Date()
    private var dirConClients: Int = 0
    private var obcClients: Int = 0
    private var lastActionText: String = ""
    private var lastActionTime: Date = .distantPast

    // Hold & repeat handling
    private var holdBWork: DispatchWorkItem?
    private var holdBStart: Date?
    private var holdBStepUndone = false
    private var holdBUndoGear: Int?
    private var holdBUndoErg: Int?
    private var holdYWork: DispatchWorkItem?
    private var repeatTimers: [ClickButtons: DispatchSourceTimer] = [:]
    private var tickTimer: DispatchSourceTimer?
    private var lastTickDate = Date()
    private var dataAcc: TimeInterval = 0
    private var replyAcc: TimeInterval = 0

    // Keep Clicks awake even before MyWhoosh connects? (Helpful while setting up)
    public var keepClicksAwakeAlways: Bool = false

    public var onSnapshot: ((BridgeSnapshot) -> Void)?

    public init(config: BridgeConfig = BridgeConfig.load()) {
        self.config = config
        self.ble = BleManager(config: config)
        self.mdns = MdnsAdvertiser()

        let simRatios = GearTable.ratios(for: config.gearPreset)
        let startG = config.startGear > 0 ? config.startGear : GearTable.nearest(simRatios, to: GearTable.startRatio)
        self.simGearBox = GearBox(ratios: simRatios, startGear: startG)
        self.flatGearBox = GearBox(ratios: GearTable.flatRoad, startGear: GearTable.nearest(GearTable.flatRoad, to: simGearBox.ratio))
        self.trainerCadence = TrainerCadence(gearRatio: config.trainerGearRatio, wheelCircumferenceM: config.wheelCircumferenceM)

        setupCallbacks()
    }

    private func activeGearBox() -> GearBox {
        (rideMode == .flat || rideMode == .sprint) ? flatGearBox : simGearBox
    }

    private func setupCallbacks() {
        ble.shouldKeepClicksAwake = { [weak self] in
            guard let self else { return false }
            let myWhooshRunning = !NSRunningApplication.runningApplications(withBundleIdentifier: "com.whoosh.whooshgame").isEmpty
            return self.keepClicksAwakeAlways || self.dirConClients > 0 || self.obcClients > 0 || myWhooshRunning
        }
        ble.onConfigUpdated = { [weak self] cfg in
            self?.lock.lock()
            self?.config = cfg
            self?.lock.unlock()
            self?.emitSnapshot()
        }
        ble.onTrainerData = { [weak self] d in
            guard let self else { return }
            self.lock.lock()
            self.lastTrainerData = d
            self.lock.unlock()
        }
        ble.onClickPressed = { [weak self] side, buttons in
            self?.handleClickPressed(side: side, buttons: buttons)
        }
        ble.onClickReleased = { [weak self] side, buttons in
            self?.handleClickReleased(side: side, buttons: buttons)
        }
        ble.onStateChanged = { [weak self] in
            self?.emitSnapshot()
        }
    }

    public func start() {
        dircon = DirConServer(services: buildServices(), port: config.dirConPort)
        dircon.replyInWriteResponse = true
        dircon.onClientsChanged = { [weak self] count in
            guard let self else { return }
            self.lock.lock()
            let was = self.dirConClients
            self.dirConClients = count
            if count == 0 && was > 0 { self.noClientsSince = Date() }
            if count > 0 && was == 0 {
                // Fresh MyWhoosh connection: reset override to SIM
                self.userOverrideMode = nil
                self.ergIntensityPct = 100
            }
            self.lock.unlock()
            Logger.shared.info("MyWhoosh DirCon connections: \(count)")
            self.emitSnapshot()
        }
        do {
            try dircon.start()
        } catch {
            Logger.shared.error("dircon: failed to start on port \(config.dirConPort): \(error)")
        }

        var activeObcPort: Int? = nil
        if config.obcEnabled {
            let server = ObcServer(port: config.obcPort)
            server.batteryProvider = { [weak self] in self?.ble.rightBattery ?? self?.ble.leftBattery }
            server.onClientsChanged = { [weak self] count in
                self?.lock.lock()
                self?.obcClients = count
                self?.lock.unlock()
                Logger.shared.info("MyWhoosh OpenBikeControl connections: \(count)")
                self?.emitSnapshot()
            }
            server.onAppInfo = { [weak self] _ in self?.emitSnapshot() }
            do {
                try server.start()
                self.obc = server
                activeObcPort = config.obcPort
            } catch {
                Logger.shared.error("obc: failed to start on port \(config.obcPort): \(error)")
            }
        }

        mdns.start(deviceName: config.deviceName, dirConPort: config.dirConPort, serial: config.serialNumber, obcPort: activeObcPort)
        ble.start()

        let t = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .userInteractive))
        t.schedule(deadline: .now() + 0.25, repeating: 0.25)
        t.setEventHandler { [weak self] in self?.tick() }
        t.resume()
        tickTimer = t
        emitSnapshot()
    }

    public func stop(completion: (() -> Void)? = nil) {
        tickTimer?.cancel()
        tickTimer = nil
        for t in repeatTimers.values { t.cancel() }
        repeatTimers.removeAll()
        mdns.stop()
        dircon?.stop()
        obc?.stop()
        ble.stop(completion: completion)
    }

    // MARK: - Virtual FTMS & Cycling Power Services

    private func buildServices() -> [VirtualService] {
        // Machine: avg speed, cadence, power measurement (bit 14 required for MyWhoosh watts).
        // Targets: resistance, power target, indoor bike simulation.
        let feature = Ftms.feature(machine: 0x0000_4003, target: 0x0000_200C)
        let ftms = VirtualService(uuid: BleUuids.ftmsService, characteristics: [
            VirtualCharacteristic(uuid: BleUuids.ftmsFeature, props: .read, onRead: { feature }),
            VirtualCharacteristic(uuid: BleUuids.indoorBikeData, props: .notify, quiet: true, onSubscribed: { [weak self] in self?.buildIndoorBikeDataFrame() }),
            VirtualCharacteristic(uuid: BleUuids.trainingStatus, props: .read, onRead: { [0x00, 0x01] }),
            VirtualCharacteristic(uuid: BleUuids.supportedResistanceRange, props: .read, onRead: { Ftms.range(min: 0, max: 100, step: 1) }),
            VirtualCharacteristic(uuid: BleUuids.supportedPowerRange, props: .read, onRead: { [weak self] in
                Ftms.range(min: 0, max: Int16(self?.config.maxPowerW ?? 1000), step: 1)
            }),
            VirtualCharacteristic(uuid: BleUuids.ftmsControlPoint, props: [.write, .indicate], quiet: true, notifyAlways: true, onWrite: { [weak self] data in
                self?.handleControlPointWrite(data) ?? WriteResult(.unexpectedError)
            }),
            VirtualCharacteristic(uuid: BleUuids.fitnessMachineStatus, props: .notify, quiet: true)
        ])

        let power = VirtualService(uuid: BleUuids.cyclingPowerService, characteristics: [
            VirtualCharacteristic(uuid: BleUuids.cyclingPowerMeasurement, props: .notify, quiet: true, onSubscribed: { [weak self] in self?.buildCyclingPowerFrame() }),
            VirtualCharacteristic(uuid: BleUuids.cyclingPowerFeature, props: .read, onRead: { [0x08, 0x00, 0x00, 0x00] }),
            VirtualCharacteristic(uuid: BleUuids.sensorLocation, props: .read, onRead: { [0x0D] })
        ])
        return [ftms, power]
    }

    private func handleControlPointWrite(_ data: [UInt8]) -> WriteResult {
        guard !data.isEmpty else { return WriteResult(.writeFailed) }

        lock.lock()
        let same = lastCpWrite == data
        let op = FtmsOp(rawValue: data[0])
        let periodic = (op == .setIndoorBikeSimulation || op == .setTargetPower)
        if !same || !periodic || Date().timeIntervalSince(lastCpLogTime) >= 30 {
            lastCpWrite = data
            lastCpLogTime = Date()
            Logger.shared.info("MyWhoosh -> \(Ftms.describe(data))\(same ? " (repeated)" : "")")
        }

        let payload = Array(data.dropFirst())
        var result: FtmsResult = .success
        var statusMsg: [UInt8]? = nil

        switch op {
        case .requestControl:
            result = .success
        case .reset:
            appMode = .sim
            userOverrideMode = nil
            lastSimFromApp = .flat
            statusMsg = Ftms.statusReset()
        case .startOrResume:
            statusMsg = Ftms.statusStarted()
        case .stopOrPause:
            statusMsg = Ftms.statusStopped()
        case .setTargetPower where payload.count >= 2:
            let w = max(0, min(config.maxPowerW, Int(payload.readInt16LE(0))))
            let prev = lastErgFromAppW
            if appMode != .erg {
                // Entering a workout
                appMode = .erg
                if userOverrideMode == .sim { userOverrideMode = nil }
                rideMode = userOverrideMode ?? .erg
            }
            // Sprint auto-detection in ERG workouts
            if config.sprintsInGears && rideMode == .erg && prev > 0 &&
                Double(w) >= Double(prev) * config.sprintJump && w >= config.sprintMinW {
                rideMode = .sprint
                let cad = max(60, filteredCadence)
                let needed = findFlatRatio(watts: Double(w), rpm: cad)
                flatGearBox.setRatio(needed)
                Logger.shared.info("sprint detected (\(prev)W -> \(w)W): switched to SPRINT gear \(flatGearBox.gear)")
            } else if rideMode == .sprint && w < config.sprintMinW {
                rideMode = .erg
                Logger.shared.info("sprint ended (\(w)W): back to ERG")
            }
            prevErgFromAppW = prev
            lastErgFromAppW = w
            statusMsg = Ftms.statusTargetPower(w)
        case .setIndoorBikeSimulation:
            let sim = SimParams.parse(payload)
            if appMode == .erg {
                appMode = .sim
                if rideMode == .erg || rideMode == .sprint {
                    rideMode = userOverrideMode ?? .sim
                }
            }
            lastSimFromApp = sim
            statusMsg = Ftms.statusSimulation(sim)
        case .setTargetResistance where payload.count >= 1:
            statusMsg = Ftms.statusTargetResistance(payload[0])
        case .setWheelCircumference:
            result = .success
        case .spinDownControl:
            result = .opCodeNotSupported
        default:
            result = .opCodeNotSupported
        }

        let reply = Ftms.response(data[0], result)
        lastCpReply = reply
        let cmd = computeTrainerCommandLocked()
        lock.unlock()

        if let st = statusMsg {
            DispatchQueue.global().asyncAfter(deadline: .now() + 0.05) { [weak self] in
                self?.dircon?.notify(uuid: BleUuids.fitnessMachineStatus, value: st)
            }
        }
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        emitSnapshot()
        return WriteResult(.success, indication: reply)
    }

    // MARK: - Periodic Tick

    private func tick() {
        let now = Date()
        lock.lock()
        let dt = max(0.05, min(2.0, now.timeIntervalSince(lastTickDate)))
        lastTickDate = now

        let data = lastTrainerData
        let trainerSpeedKmh = data?.speedKmh ?? 0
        let targetW: Int? = (rideMode == .erg) ? effectiveErgWattsLocked() : nil
        filteredCadence = trainerCadence.next(
            trainerRpm: data?.cadenceRpm,
            speedKmh: trainerSpeedKmh,
            powerW: data?.powerW,
            now: now,
            targetW: targetW
        )
        crankSynth.advance(cadenceRpm: filteredCadence, dtSeconds: dt)

        let ratio = activeGearBox().ratio
        lastVirtualSpeedKmh = Physics.speedMps(cadenceRpm: filteredCadence, gearRatio: ratio, wheelCircumferenceM: config.wheelCircumferenceM) * 3.6

        // Update trainer command (or release trainer 5s after MyWhoosh disconnects)
        let desiredCmd = computeTrainerCommandLocked()

        dataAcc += dt
        let pushData = dataAcc >= 0.5 // 2 Hz
        if pushData { dataAcc = 0 }

        replyAcc += dt
        let pushReply = replyAcc >= 1.0
        if pushReply { replyAcc = 0 }
        let cpReply = lastCpReply

        lock.unlock()

        ble.setDesiredTrainerCommand(desiredCmd)

        if pushReply, let cpReply {
            dircon?.notify(uuid: BleUuids.ftmsControlPoint, value: cpReply)
        }
        if pushData {
            dircon?.notify(uuid: BleUuids.indoorBikeData, value: buildIndoorBikeDataFrame())
            dircon?.notify(uuid: BleUuids.cyclingPowerMeasurement, value: buildCyclingPowerFrame())
            emitSnapshot()
        }
    }

    private func effectiveErgWattsLocked() -> Int {
        if appMode == .erg {
            let scaled = Double(lastErgFromAppW) * Double(ergIntensityPct) / 100.0
            return max(0, min(config.maxPowerW, Int(scaled.rounded())))
        } else {
            return max(30, min(config.maxPowerW, ownErgW))
        }
    }

    private func shouldControlTrainerLocked(now: Date = Date()) -> Bool {
        dirConClients > 0 || (now.timeIntervalSince(noClientsSince) < 5.0 && lastCpReply != nil)
    }

    private func computeTrainerCommandLocked() -> TrainerCommand? {
        guard shouldControlTrainerLocked() else { return nil }
        switch rideMode {
        case .erg:
            return .power(effectiveErgWattsLocked())
        case .sim:
            let speedMps = (lastTrainerData?.speedKmh ?? 0) / 3.6
            let sim = TrainerSimGears.forTrainer(app: lastSimFromApp, virtualRatio: simGearBox.ratio, trainerSpeedMps: speedMps, cfg: config)
            return .simulation(sim)
        case .flat, .sprint:
            let speedMps = (lastTrainerData?.speedKmh ?? 0) / 3.6
            let sim = TrainerSimGears.forTrainer(app: .flat, virtualRatio: flatGearBox.ratio, trainerSpeedMps: speedMps, cfg: config)
            return .simulation(sim)
        }
    }

    private func buildIndoorBikeDataFrame() -> [UInt8] {
        lock.lock()
        let speed = lastVirtualSpeedKmh
        let cad = filteredCadence
        let pw = lastTrainerData?.powerW ?? 0
        let hr = lastTrainerData?.heartRate
        lock.unlock()
        return IndoorBikeData(speedKmh: speed, cadenceRpm: cad, powerW: pw, heartRate: hr).encode()
    }

    private func buildCyclingPowerFrame() -> [UInt8] {
        lock.lock()
        let pw = lastTrainerData?.powerW ?? 0
        let revs = crankSynth.crankRevs
        let time = crankSynth.eventTime1024
        lock.unlock()
        return CyclingPower.encode(powerW: pw, crankRevs: revs, crankEventTime1024: time)
    }

    private func findFlatRatio(watts: Double, rpm: Double) -> Double {
        var lo = 0.5, hi = 8.0
        for _ in 0..<40 {
            let mid = (lo + hi) / 2
            let v = Physics.speedMps(cadenceRpm: rpm, gearRatio: mid, wheelCircumferenceM: config.wheelCircumferenceM)
            if Physics.powerW(speedMps: v, gradePercent: 0, massKg: config.totalMassKg, crr: config.crr, cda: config.cda) > watts {
                hi = mid
            } else {
                lo = mid
            }
        }
        return (lo + hi) / 2
    }

    // MARK: - Click Button Handling (Maximum Utilization!)

    private func handleClickPressed(side: ClickSide, buttons: ClickButtons) {
        // Menu control mode routes buttons to OpenBikeControl navigation
        lock.lock()
        let inMenu = menuControlMode
        lock.unlock()

        if inMenu {
            handleMenuPress(side: side, buttons: buttons)
            return
        }

        if side == .right {
            if buttons.contains(.plus) {
                stepUp(source: "Right +")
                startRepeat(button: .plus, up: true)
            }
            if buttons.contains(.b) {
                startBHoldOrStepDown()
            }
            if buttons.contains(.z) {
                obc?.sendButton(ObcServer.ButtonId.steerLeft.rawValue, pressed: true)
                noteAction("Steer Left (Z)")
            }
            if buttons.contains(.a) {
                obc?.sendButton(ObcServer.ButtonId.steerRight.rawValue, pressed: true)
                noteAction("Steer Right (A)")
            }
            if buttons.contains(.y) {
                startYHoldOrCamera()
            }
        } else {
            // Left puck
            if buttons.contains(.minus) {
                stepDown(source: "Left −")
                startRepeat(button: .minus, up: false)
            }
            if buttons.contains(.left) {
                obc?.sendButton(ObcServer.ButtonId.steerLeft.rawValue, pressed: true)
                noteAction("Steer Left (←)")
            }
            if buttons.contains(.right) {
                obc?.sendButton(ObcServer.ButtonId.steerRight.rawValue, pressed: true)
                noteAction("Steer Right (→)")
            }
            if buttons.contains(.up) {
                obc?.tapButton(ObcServer.ButtonId.menu.rawValue)
                noteAction("Menu (↑)")
            }
            if buttons.contains(.down) {
                obc?.tapButton(ObcServer.ButtonId.back.rawValue)
                noteAction("Back (↓)")
            }
        }
    }

    private func handleClickReleased(side: ClickSide, buttons: ClickButtons) {
        if buttons.contains(.plus) { stopRepeat(.plus) }
        if buttons.contains(.minus) { stopRepeat(.minus) }

        if side == .right {
            if buttons.contains(.b) {
                cancelBHold()
            }
            if buttons.contains(.y) {
                finishYRelease()
            }
            if buttons.contains(.z) {
                obc?.sendButton(ObcServer.ButtonId.steerLeft.rawValue, pressed: false)
            }
            if buttons.contains(.a) {
                obc?.sendButton(ObcServer.ButtonId.steerRight.rawValue, pressed: false)
            }
        } else {
            if buttons.contains(.left) {
                obc?.sendButton(ObcServer.ButtonId.steerLeft.rawValue, pressed: false)
            }
            if buttons.contains(.right) {
                obc?.sendButton(ObcServer.ButtonId.steerRight.rawValue, pressed: false)
            }
        }
    }

    private func handleMenuPress(side: ClickSide, buttons: ClickButtons) {
        if buttons.contains(.up) || buttons.contains(.y) {
            if side == .right && buttons.contains(.y) {
                // Exit menu mode
                toggleMenuControlMode()
                return
            }
            obc?.tapButton(ObcServer.ButtonId.navUp.rawValue)
            noteAction("Menu Up")
        }
        if buttons.contains(.down) {
            obc?.tapButton(ObcServer.ButtonId.navDown.rawValue)
            noteAction("Menu Down")
        }
        if buttons.contains(.left) || buttons.contains(.z) {
            obc?.tapButton(ObcServer.ButtonId.navLeft.rawValue)
            noteAction("Menu Left")
        }
        if buttons.contains(.right) {
            obc?.tapButton(ObcServer.ButtonId.navRight.rawValue)
            noteAction("Menu Right")
        }
        if buttons.contains(.plus) || buttons.contains(.a) {
            obc?.tapButton(ObcServer.ButtonId.select.rawValue)
            noteAction("Menu Select")
        }
        if buttons.contains(.minus) || buttons.contains(.b) {
            obc?.tapButton(ObcServer.ButtonId.back.rawValue)
            noteAction("Menu Back")
        }
    }

    private func startYHoldOrCamera() {
        holdYWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            self?.toggleMenuControlMode()
            self?.holdYWork = nil
        }
        holdYWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8, execute: work)
    }

    private func finishYRelease() {
        if let work = holdYWork {
            work.cancel()
            holdYWork = nil
            // Short press -> Camera view in MyWhoosh!
            obc?.tapButton(ObcServer.ButtonId.camera.rawValue)
            noteAction("Camera (Y)")
        }
    }

    public func toggleMenuControlMode() {
        lock.lock()
        menuControlMode.toggle()
        let on = menuControlMode
        lock.unlock()
        Logger.shared.info("click: menu control mode \(on ? "ON" : "OFF")")
        noteAction(on ? "MENU Mode ON (Y to exit)" : "RIDE Mode")
        emitSnapshot()
    }

    private func startBHoldOrStepDown() {
        lock.lock()
        let gb = activeGearBox()
        holdBUndoGear = gb.gear
        holdBUndoErg = (appMode == .erg) ? ergIntensityPct : ownErgW
        holdBStepUndone = false
        holdBStart = Date()
        let leftConnected = ble.leftClickState == .connected
        lock.unlock()

        // If left puck is not connected, B also steps down immediately on tap
        if !leftConnected {
            stepDown(source: "Right B")
        }

        let holdSec = Double(config.rideSwitchHoldMs) / 1000.0
        holdBWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            self?.cycleRideMode()
        }
        holdBWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + holdSec, execute: work)

        // Undo the accidental step-down if held past 400ms
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [weak self] in
            guard let self else { return }
            self.lock.lock()
            if self.holdBStart != nil && !self.holdBStepUndone && !leftConnected {
                self.holdBStepUndone = true
                if self.rideMode == .erg {
                    if let prev = self.holdBUndoErg {
                        if self.appMode == .erg { self.ergIntensityPct = prev } else { self.ownErgW = prev }
                    }
                } else if let prevG = self.holdBUndoGear {
                    self.activeGearBox().set(prevG)
                }
                let cmd = self.computeTrainerCommandLocked()
                self.lock.unlock()
                if let cmd { self.ble.setDesiredTrainerCommand(cmd) }
                self.emitSnapshot()
            } else {
                self.lock.unlock()
            }
        }
        emitSnapshot()
    }

    private func cancelBHold() {
        holdBWork?.cancel()
        holdBWork = nil
        lock.lock()
        holdBStart = nil
        lock.unlock()
        emitSnapshot()
    }

    public func cycleRideMode() {
        lock.lock()
        holdBWork?.cancel()
        holdBWork = nil
        holdBStart = nil

        let currentRatio = activeGearBox().ratio
        switch rideMode {
        case .sim:
            rideMode = .flat
            flatGearBox.setRatio(currentRatio)
        case .flat, .sprint:
            rideMode = .erg
            if appMode != .erg {
                ownErgW = max(50, min(config.maxPowerW, (lastTrainerData?.powerW ?? 150) / 10 * 10))
            }
        case .erg:
            rideMode = (appMode == .erg) ? .flat : .sim
            activeGearBox().setRatio(currentRatio)
        }
        userOverrideMode = rideMode
        let newMode = rideMode
        let cmd = computeTrainerCommandLocked()
        lock.unlock()

        Logger.shared.info("mode switched -> \(newMode.rawValue)")
        noteAction("Mode: \(newMode.rawValue)")
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        emitSnapshot()
    }

    public func setRideMode(_ mode: RideMode) {
        lock.lock()
        let currentRatio = activeGearBox().ratio
        rideMode = mode
        userOverrideMode = mode
        if mode == .flat { flatGearBox.setRatio(currentRatio) }
        if mode == .sim { simGearBox.setRatio(currentRatio) }
        let cmd = computeTrainerCommandLocked()
        lock.unlock()
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        noteAction("Mode: \(mode.rawValue)")
        emitSnapshot()
    }

    public func stepUp(source: String = "UI") {
        lock.lock()
        var msg = ""
        if rideMode == .erg {
            if appMode == .erg {
                ergIntensityPct = min(150, ergIntensityPct + config.ergIntensityStep)
                msg = "ERG \(ergIntensityPct)%"
                obc?.tapButton(ObcServer.ButtonId.ergUp.rawValue)
            } else {
                ownErgW = min(config.maxPowerW, ownErgW + config.ownErgStepW)
                msg = "ERG \(ownErgW) W"
            }
        } else {
            let gb = activeGearBox()
            gb.up()
            msg = "Gear \(gb.gear)/\(gb.count)"
            if config.forwardShiftsToObc { obc?.tapButton(ObcServer.ButtonId.shiftUp.rawValue) }
        }
        let cmd = computeTrainerCommandLocked()
        lock.unlock()

        Logger.shared.info("\(source): \(msg)")
        noteAction(msg)
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        emitSnapshot()
    }

    public func stepDown(source: String = "UI") {
        lock.lock()
        var msg = ""
        if rideMode == .erg {
            if appMode == .erg {
                ergIntensityPct = max(50, ergIntensityPct - config.ergIntensityStep)
                msg = "ERG \(ergIntensityPct)%"
                obc?.tapButton(ObcServer.ButtonId.ergDown.rawValue)
            } else {
                ownErgW = max(30, ownErgW - config.ownErgStepW)
                msg = "ERG \(ownErgW) W"
            }
        } else {
            let gb = activeGearBox()
            gb.down()
            msg = "Gear \(gb.gear)/\(gb.count)"
            if config.forwardShiftsToObc { obc?.tapButton(ObcServer.ButtonId.shiftDown.rawValue) }
        }
        let cmd = computeTrainerCommandLocked()
        lock.unlock()

        Logger.shared.info("\(source): \(msg)")
        noteAction(msg)
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        emitSnapshot()
    }

    public func setGearPreset(_ preset: GearPreset) {
        lock.lock()
        config.gearPreset = preset
        simGearBox.replace(ratios: GearTable.ratios(for: preset))
        let cfgCopy = config
        let cmd = computeTrainerCommandLocked()
        lock.unlock()
        cfgCopy.save()
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        noteAction("Gears: \(preset.rawValue)")
        emitSnapshot()
    }

    public func setRiderWeightKg(_ kg: Double) {
        lock.lock()
        config.riderMassKg = max(35, min(180, kg))
        let cfgCopy = config
        let cmd = computeTrainerCommandLocked()
        lock.unlock()
        cfgCopy.save()
        if let cmd { ble.setDesiredTrainerCommand(cmd) }
        noteAction("Weight: \(Int(cfgCopy.riderMassKg)) kg")
        emitSnapshot()
    }

    public func setForwardShiftsToObc(_ on: Bool) {
        lock.lock()
        config.forwardShiftsToObc = on
        let cfgCopy = config
        lock.unlock()
        cfgCopy.save()
        emitSnapshot()
    }

    private func startRepeat(button: ClickButtons, up: Bool) {
        stopRepeat(button)
        let t = DispatchSource.makeTimerSource(queue: .main)
        let delay = TimeInterval(config.gearRepeatDelayMs) / 1000.0
        let interval = TimeInterval(config.gearRepeatMs) / 1000.0
        t.schedule(deadline: .now() + delay, repeating: interval)
        t.setEventHandler { [weak self] in
            if up { self?.stepUp(source: "Hold +") }
            else { self?.stepDown(source: "Hold −") }
        }
        t.resume()
        repeatTimers[button] = t
    }

    private func stopRepeat(_ button: ClickButtons) {
        repeatTimers[button]?.cancel()
        repeatTimers.removeValue(forKey: button)
    }

    private func noteAction(_ text: String) {
        lock.lock()
        lastActionText = text
        lastActionTime = Date()
        lock.unlock()
    }

    public func snapshot() -> BridgeSnapshot {
        lock.lock()
        defer { lock.unlock() }
        let gb = activeGearBox()
        let holdProg: Double
        if let s = holdBStart {
            holdProg = min(1.0, max(0.0, Date().timeIntervalSince(s) / (Double(config.rideSwitchHoldMs) / 1000.0)))
        } else {
            holdProg = 0
        }
        let action = Date().timeIntervalSince(lastActionTime) < 4.0 ? lastActionText : ""
        return BridgeSnapshot(
            gear: gb.gear,
            gearCount: gb.count,
            mode: rideMode,
            menuControlMode: menuControlMode,
            ergIntensityPct: ergIntensityPct,
            targetPowerW: rideMode == .erg ? effectiveErgWattsLocked() : nil,
            powerW: lastTrainerData?.powerW ?? 0,
            cadenceRpm: Int(filteredCadence.rounded()),
            speedKmh: lastVirtualSpeedKmh,
            gradePercent: rideMode == .sim ? lastSimFromApp.gradePercent : 0,
            trainerState: ble.trainerState,
            trainerName: ble.trainerName,
            rightClickState: ble.rightClickState,
            rightBattery: ble.rightBattery,
            leftClickState: ble.leftClickState,
            leftBattery: ble.leftBattery,
            leftUnlock: ble.leftUnlockState,
            dirConClients: dirConClients,
            obcClients: obcClients,
            obcAppInfo: obc?.appInfo,
            mdnsRunning: mdns.isRunning,
            holdProgress: holdProg,
            holdLabel: holdProg > 0.15 ? "Hold B -> Switch Mode" : "",
            lastAction: action
        )
    }

    private func emitSnapshot() {
        let snap = snapshot()
        DispatchQueue.main.async { [weak self] in
            self?.onSnapshot?(snap)
        }
    }
}
