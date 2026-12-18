import Foundation
import CoreBluetooth

public enum LinkState: String {
    case disconnected
    case reconnecting
    case connected
}

public final class BleManager: NSObject, CBCentralManagerDelegate, CBPeripheralDelegate {
    private let queue = DispatchQueue(label: "bridge.ble")
    private var central: CBCentralManager!
    private var config: BridgeConfig

    // Peripherals
    private var trainerPeripheral: CBPeripheral?
    private var rightPeripheral: CBPeripheral?
    private var leftPeripheral: CBPeripheral?

    // Trainer state
    private var trainerCp: CBCharacteristic?
    private var trainerReady = false
    private var trainerHasControl = false
    private var desiredCommand: TrainerCommand?
    private var appliedCommand: TrainerCommand?
    private var pendingOp: UInt8?
    private var pendingCallback: ((FtmsResult?) -> Void)?
    private var pendingTimeout: DispatchWorkItem?
    private var commandBusy = false
    private var commandQueued = false
    private var lastPowerLogTime: Date = .distantPast
    private var lastLoggedPower = Int.min

    public private(set) var trainerName: String = ""
    public private(set) var lastBikeData: IndoorBikeData?
    public private(set) var lastBikeDataTime: Date = .distantPast
    public private(set) var trainerState: LinkState = .disconnected

    // Click state
    private final class ClickContext {
        let side: ClickSide
        var peripheral: CBPeripheral?
        var syncRx: CBCharacteristic?
        var syncTx: CBCharacteristic?
        var asyncChar: CBCharacteristic?
        var batteryChar: CBCharacteristic?
        var ready = false
        var connected = false
        var subscribedCount = 0
        var handshakeSent = false
        var connectedAt: Date = .distantPast
        var lastPressAt: Date = .distantPast
        var lastAnyFrameAt: Date = .distantPast
        var totalFrames = 0
        var plannedResetAt: Date = .distantPast
        var lastMap: UInt32? = nil
        var batteryPercent: Int? = nil
        var batteryFromNotif = false
        var resetsSent = 0
        var resetsRecovered = 0
        var unlockLogged: ClickUnlock = .unknown
        let edges = ClickEdgeDetector()
        let unlockCheck = LeftUnlockCheck()

        init(side: ClickSide) { self.side = side }

        var linkState: LinkState {
            if connected && ready { return .connected }
            if Date().timeIntervalSince(plannedResetAt) < 12 { return .reconnecting }
            return .disconnected
        }
    }

    private let rightCtx = ClickContext(side: .right)
    private let leftCtx = ClickContext(side: .left)
    private var keepAliveTimer: DispatchSourceTimer?
    private var scanStopWork: DispatchWorkItem?
    private var isScanning = false
    private var lastHealthLog = Date()

    // Callbacks (invoked on main or engine queue)
    public var shouldKeepClicksAwake: () -> Bool = { false }
    public var onConfigUpdated: ((BridgeConfig) -> Void)?
    public var onTrainerData: ((IndoorBikeData) -> Void)?
    public var onClickPressed: ((ClickSide, ClickButtons) -> Void)?
    public var onClickReleased: ((ClickSide, ClickButtons) -> Void)?
    public var onStateChanged: (() -> Void)?

    public var bluetoothState: CBManagerState { central?.state ?? .unknown }
    public var rightClickState: LinkState { rightCtx.linkState }
    public var leftClickState: LinkState { leftCtx.linkState }
    public var rightBattery: Int? { rightCtx.batteryPercent }
    public var leftBattery: Int? { leftCtx.batteryPercent }
    public var leftUnlockState: ClickUnlock { leftCtx.unlockCheck.verdict() }
    public var isLeftInUse: Bool { leftCtx.peripheral != nil && (leftCtx.connected || leftCtx.resetsSent > 0 || leftCtx.ready) }

    public init(config: BridgeConfig) {
        self.config = config
        super.init()
    }

    public func start() {
        queue.async {
            if self.central == nil {
                self.central = CBCentralManager(delegate: self, queue: self.queue)
            }
            let t = DispatchSource.makeTimerSource(queue: self.queue)
            t.schedule(deadline: .now() + 1, repeating: 0.5)
            t.setEventHandler { [weak self] in self?.keepAliveTick() }
            t.resume()
            self.keepAliveTimer = t
        }
    }

    public func stop(completion: (() -> Void)? = nil) {
        queue.async {
            self.keepAliveTimer?.cancel()
            self.keepAliveTimer = nil
            self.central?.stopScan()
            if self.trainerReady && self.trainerHasControl {
                self.sendFtmsDirect(Ftms.reset()) { _ in
                    Logger.shared.info("trainer: FTMS Reset sent on exit")
                    self.disconnectAll()
                    completion?()
                }
            } else {
                self.disconnectAll()
                completion?()
            }
        }
    }

    public func rescan() {
        queue.async {
            guard self.central?.state == .poweredOn else { return }
            Logger.shared.info("ble: rescanning for trainer and Zwift Clicks (15s)...")
            self.startScan(duration: 15)
        }
    }

    public func setDesiredTrainerCommand(_ cmd: TrainerCommand?) {
        queue.async {
            if self.desiredCommand == cmd { return }
            self.desiredCommand = cmd
            self.pumpTrainerCommand()
        }
    }

    private func disconnectAll() {
        if let p = trainerPeripheral { central?.cancelPeripheralConnection(p) }
        if let p = rightPeripheral { central?.cancelPeripheralConnection(p) }
        if let p = leftPeripheral { central?.cancelPeripheralConnection(p) }
    }

    // MARK: - CBCentralManagerDelegate

    public func centralManagerDidUpdateState(_ central: CBCentralManager) {
        Logger.shared.info("ble: state = \(central.state.rawValue)")
        if central.state == .poweredOn {
            reconnectKnown()
            // Only scan if any of the 3 devices isn't known yet (continuous scanning starves macOS BLE!)
            if trainerPeripheral == nil || rightPeripheral == nil || leftPeripheral == nil {
                startScan(duration: 20)
            } else {
                Logger.shared.info("ble: all 3 saved devices queued for reconnect (no active scan needed)")
            }
        } else {
            trainerState = .disconnected
            rightCtx.connected = false
            leftCtx.connected = false
            notifyState()
        }
    }

    private func reconnectKnown() {
        if let u = UUID(uuidString: config.trainerUuid),
           let p = central.retrievePeripherals(withIdentifiers: [u]).first {
            attachTrainer(p)
        }
        if let u = UUID(uuidString: config.rightClickUuid),
           let p = central.retrievePeripherals(withIdentifiers: [u]).first {
            attachClick(p, ctx: rightCtx)
        }
        if let u = UUID(uuidString: config.leftClickUuid),
           let p = central.retrievePeripherals(withIdentifiers: [u]).first {
            attachClick(p, ctx: leftCtx)
        }
    }

    private func startScan(duration: TimeInterval = 20) {
        scanStopWork?.cancel()
        isScanning = true
        // Use allowDuplicates: false to avoid saturating the macOS Bluetooth controller
        central.scanForPeripherals(withServices: nil, options: [CBCentralManagerScanOptionAllowDuplicatesKey: false])
        let stop = DispatchWorkItem { [weak self] in
            self?.stopScan(reason: "timeout")
        }
        scanStopWork = stop
        queue.asyncAfter(deadline: .now() + duration, execute: stop)
    }

    private func stopScan(reason: String) {
        scanStopWork?.cancel()
        scanStopWork = nil
        if isScanning {
            isScanning = false
            central.stopScan()
            Logger.shared.info("ble: scan stopped (\(reason))")
        }
    }

    private func stopScanIfAllFound() {
        if trainerPeripheral != nil && rightPeripheral != nil && leftPeripheral != nil {
            stopScan(reason: "all 3 devices found")
        }
    }

    public func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral, advertisementData: [String: Any], rssi RSSI: NSNumber) {
        let name = (advertisementData[CBAdvertisementDataLocalNameKey] as? String) ?? peripheral.name ?? ""
        let svcs = (advertisementData[CBAdvertisementDataServiceUUIDsKey] as? [CBUUID]) ?? []
        let svcSet = Set(svcs.map { $0.uuidString.uppercased() })
        let mfg = advertisementData[CBAdvertisementDataManufacturerDataKey] as? Data

        // 1. Check Zwift Click v2 by manufacturer data (0x094A: 0x0A right, 0x0B left)
        if let mfg, mfg.count >= 3 {
            let company = UInt16(mfg[0]) | (UInt16(mfg[1]) << 8)
            if company == ZwiftClickProtocol.zwiftCompanyId {
                if mfg[2] == 0x0A {
                    if rightPeripheral == nil || rightPeripheral?.identifier == peripheral.identifier {
                        if config.rightClickUuid != peripheral.identifier.uuidString {
                            config.rightClickUuid = peripheral.identifier.uuidString
                            saveConfig()
                            Logger.shared.info("ble: discovered Zwift Click v2 RIGHT (\(peripheral.identifier))")
                        }
                        attachClick(peripheral, ctx: rightCtx)
                        stopScanIfAllFound()
                    }
                    return
                } else if mfg[2] == 0x0B {
                    if leftPeripheral == nil || leftPeripheral?.identifier == peripheral.identifier {
                        if config.leftClickUuid != peripheral.identifier.uuidString {
                            config.leftClickUuid = peripheral.identifier.uuidString
                            saveConfig()
                            Logger.shared.info("ble: discovered Zwift Click v2 LEFT (\(peripheral.identifier))")
                        }
                        attachClick(peripheral, ctx: leftCtx)
                        stopScanIfAllFound()
                    }
                    return
                }
            }
        }

        // 2. Check FTMS Trainer (0x1826)
        if svcSet.contains("1826") {
            let wantId = UUID(uuidString: config.trainerUuid)
            if trainerPeripheral == nil && (wantId == nil || wantId == peripheral.identifier) {
                if config.trainerUuid != peripheral.identifier.uuidString {
                    config.trainerUuid = peripheral.identifier.uuidString
                    saveConfig()
                }
                if !name.isEmpty { trainerName = name }
                Logger.shared.info("ble: discovered FTMS trainer \"\(name)\" (\(peripheral.identifier))")
                attachTrainer(peripheral)
                stopScanIfAllFound()
            }
        }
    }

    private func attachTrainer(_ p: CBPeripheral) {
        if trainerPeripheral?.identifier != p.identifier {
            trainerPeripheral = p
            p.delegate = self
            if let n = p.name, !n.isEmpty { trainerName = n }
        }
        if p.state == .disconnected {
            trainerState = .reconnecting
            notifyState()
            central.connect(p, options: nil)
        }
    }

    private func attachClick(_ p: CBPeripheral, ctx: ClickContext) {
        if ctx.side == .right { rightPeripheral = p } else { leftPeripheral = p }
        if ctx.peripheral?.identifier != p.identifier {
            ctx.peripheral = p
            p.delegate = self
        }
        if p.state == .disconnected {
            central.connect(p, options: nil)
        }
    }

    public func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        if peripheral.identifier == trainerPeripheral?.identifier {
            Logger.shared.info("trainer: connected (\(peripheral.name ?? trainerName))")
            trainerReady = false
            trainerHasControl = false
            appliedCommand = nil
            peripheral.delegate = self
            peripheral.discoverServices([CBUUID(nsuuid: BleUuids.ftmsService)])
            notifyState()
        } else if peripheral.identifier == rightPeripheral?.identifier {
            onClickConnected(peripheral, ctx: rightCtx)
        } else if peripheral.identifier == leftPeripheral?.identifier {
            onClickConnected(peripheral, ctx: leftCtx)
        }
    }

    private func onClickConnected(_ p: CBPeripheral, ctx: ClickContext) {
        let now = Date()
        ctx.connected = true
        ctx.ready = false
        ctx.subscribedCount = 0
        ctx.handshakeSent = false
        ctx.connectedAt = now
        ctx.lastAnyFrameAt = now
        ctx.totalFrames = 0
        ctx.lastMap = nil
        ctx.unlockLogged = .unknown
        ctx.unlockCheck.reset(now: now)
        if now.timeIntervalSince(ctx.plannedResetAt) < 20 {
            ctx.resetsRecovered += 1
            let dt = now.timeIntervalSince(ctx.plannedResetAt)
            Logger.shared.info("\(ctx.side.rawValue): back after RESET in \(String(format: "%.1f", dt))s (\(ctx.resetsRecovered)/\(ctx.resetsSent))")
            ctx.plannedResetAt = .distantPast
        } else {
            Logger.shared.info("\(ctx.side.rawValue): connected")
        }
        p.delegate = self
        p.discoverServices([
            CBUUID(nsuuid: BleUuids.clickService),
            CBUUID(nsuuid: BleUuids.clickServiceAlt),
            CBUUID(nsuuid: BleUuids.batteryService)
        ])
        notifyState()
    }

    public func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        if peripheral.identifier == trainerPeripheral?.identifier {
            Logger.shared.warn("trainer: disconnected (\(error?.localizedDescription ?? "clean")) — reconnecting")
            trainerReady = false
            trainerHasControl = false
            trainerCp = nil
            appliedCommand = nil
            trainerState = .reconnecting
            notifyState()
            // Auto-reconnect (handles D500 V2's ~2s initial drop quirk!)
            central.connect(peripheral, options: nil)
        } else if peripheral.identifier == rightPeripheral?.identifier {
            onClickDisconnected(peripheral, ctx: rightCtx, error: error)
        } else if peripheral.identifier == leftPeripheral?.identifier {
            onClickDisconnected(peripheral, ctx: leftCtx, error: error)
        }
    }

    public func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        Logger.shared.warn("ble: failed to connect \(peripheral.name ?? peripheral.identifier.uuidString): \(error?.localizedDescription ?? "?") — retrying")
        queue.asyncAfter(deadline: .now() + 1.0) { [weak self] in
            self?.central.connect(peripheral, options: nil)
        }
    }

    private func onClickDisconnected(_ p: CBPeripheral, ctx: ClickContext, error: Error?) {
        ctx.connected = false
        ctx.ready = false
        ctx.syncRx = nil
        ctx.syncTx = nil
        ctx.asyncChar = nil
        let released = ctx.edges.reset()
        if !released.isEmpty {
            DispatchQueue.main.async { self.onClickReleased?(ctx.side, released) }
        }
        let isReset = Date().timeIntervalSince(ctx.plannedResetAt) < 12
        if !isReset {
            Logger.shared.info("\(ctx.side.rawValue): asleep/disconnected (keeping connect pending)")
        }
        notifyState()
        // CoreBluetooth persistent connect: fires immediately when Click wakes up or reboots!
        central.connect(p, options: nil)
    }

    // MARK: - CBPeripheralDelegate

    public func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard error == nil, let services = peripheral.services else { return }
        if peripheral.identifier == trainerPeripheral?.identifier {
            for s in services where s.uuid == CBUUID(nsuuid: BleUuids.ftmsService) {
                peripheral.discoverCharacteristics([
                    CBUUID(nsuuid: BleUuids.indoorBikeData),
                    CBUUID(nsuuid: BleUuids.ftmsControlPoint),
                    CBUUID(nsuuid: BleUuids.fitnessMachineStatus)
                ], for: s)
            }
        } else {
            for s in services {
                if s.uuid == CBUUID(nsuuid: BleUuids.clickService) || s.uuid == CBUUID(nsuuid: BleUuids.clickServiceAlt) {
                    peripheral.discoverCharacteristics([
                        CBUUID(nsuuid: BleUuids.clickAsync),
                        CBUUID(nsuuid: BleUuids.clickSyncRx),
                        CBUUID(nsuuid: BleUuids.clickSyncTx)
                    ], for: s)
                } else if s.uuid == CBUUID(nsuuid: BleUuids.batteryService) {
                    peripheral.discoverCharacteristics([CBUUID(nsuuid: BleUuids.batteryLevel)], for: s)
                }
            }
        }
    }

    public func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        guard error == nil, let chars = service.characteristics else { return }
        if peripheral.identifier == trainerPeripheral?.identifier {
            for c in chars {
                if c.uuid == CBUUID(nsuuid: BleUuids.indoorBikeData) {
                    peripheral.setNotifyValue(true, for: c)
                } else if c.uuid == CBUUID(nsuuid: BleUuids.ftmsControlPoint) {
                    trainerCp = c
                    peripheral.setNotifyValue(true, for: c)
                } else if c.uuid == CBUUID(nsuuid: BleUuids.fitnessMachineStatus) {
                    peripheral.setNotifyValue(true, for: c)
                }
            }
            if trainerCp != nil {
                trainerReady = true
                trainerState = .connected
                Logger.shared.info("trainer: FTMS ready")
                notifyState()
                pumpTrainerCommand()
            }
            return
        }

        let ctx = peripheral.identifier == rightPeripheral?.identifier ? rightCtx : leftCtx
        for c in chars {
            if c.uuid == CBUUID(nsuuid: BleUuids.clickAsync) {
                ctx.asyncChar = c
                peripheral.setNotifyValue(true, for: c)
            } else if c.uuid == CBUUID(nsuuid: BleUuids.clickSyncTx) {
                ctx.syncTx = c
                peripheral.setNotifyValue(true, for: c)
            } else if c.uuid == CBUUID(nsuuid: BleUuids.clickSyncRx) {
                ctx.syncRx = c
            } else if c.uuid == CBUUID(nsuuid: BleUuids.batteryLevel) {
                ctx.batteryChar = c
                peripheral.readValue(for: c)
            }
        }
    }

    public func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        if let error {
            Logger.shared.warn("ble: notify error on \(characteristic.uuid): \(error.localizedDescription)")
            return
        }
        guard peripheral.identifier != trainerPeripheral?.identifier else { return }
        let ctx = peripheral.identifier == rightPeripheral?.identifier ? rightCtx : leftCtx
        if characteristic.uuid == CBUUID(nsuuid: BleUuids.clickAsync) || characteristic.uuid == CBUUID(nsuuid: BleUuids.clickSyncTx) {
            ctx.subscribedCount += 1
            if ctx.subscribedCount >= 2 && !ctx.handshakeSent, let rx = ctx.syncRx {
                ctx.handshakeSent = true
                let writeType: CBCharacteristicWriteType = rx.properties.contains(.writeWithoutResponse) ? .withoutResponse : .withResponse
                peripheral.writeValue(Data(ZwiftClickProtocol.handshake), for: rx, type: writeType)
                ctx.ready = true
                Logger.shared.info("\(ctx.side.rawValue): handshake sent (RideOn 02 04)")
                notifyState()
            }
        }
    }

    public func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        if let error {
            Logger.shared.warn("ble: didUpdateValue error on \(characteristic.uuid): \(error.localizedDescription)")
            return
        }
        guard let data = characteristic.value else { return }
        let bytes = [UInt8](data)

        if peripheral.identifier == trainerPeripheral?.identifier {
            handleTrainerValue(uuid: characteristic.uuid, bytes: bytes)
        } else if peripheral.identifier == rightPeripheral?.identifier {
            handleClickValue(ctx: rightCtx, uuid: characteristic.uuid, bytes: bytes)
        } else if peripheral.identifier == leftPeripheral?.identifier {
            handleClickValue(ctx: leftCtx, uuid: characteristic.uuid, bytes: bytes)
        }
    }

    // MARK: - Trainer FTMS Handling

    private func handleTrainerValue(uuid: CBUUID, bytes: [UInt8]) {
        if uuid == CBUUID(nsuuid: BleUuids.indoorBikeData) {
            if let d = IndoorBikeData.parse(bytes) {
                lastBikeData = d
                lastBikeDataTime = Date()
                onTrainerData?(d)
            }
        } else if uuid == CBUUID(nsuuid: BleUuids.ftmsControlPoint) {
            if bytes.count >= 3 && bytes[0] == FtmsOp.responseCode.rawValue,
               let op = pendingOp, bytes[1] == op {
                let res = FtmsResult(rawValue: bytes[2])
                completePendingFtms(res)
            }
        } else if uuid == CBUUID(nsuuid: BleUuids.fitnessMachineStatus) {
            if bytes.first == 0xFF {
                Logger.shared.warn("trainer: CONTROL PERMISSION LOST")
                trainerHasControl = false
                appliedCommand = nil
            }
        }
    }

    private func pumpTrainerCommand() {
        guard trainerReady else { return }
        if commandBusy {
            commandQueued = true
            return
        }
        let desired = desiredCommand
        if desired == nil {
            if trainerHasControl {
                commandBusy = true
                sendFtmsDirect(Ftms.reset()) { [weak self] res in
                    guard let self else { return }
                    Logger.shared.info("trainer: release (FTMS Reset) -> \(res?.description ?? "timeout")")
                    self.trainerHasControl = false
                    self.appliedCommand = nil
                    self.finishCommandStep()
                }
            }
            return
        }
        if desired == appliedCommand && trainerHasControl { return }

        commandBusy = true
        if !trainerHasControl {
            sendFtmsDirect(Ftms.requestControl()) { [weak self] r1 in
                guard let self else { return }
                Logger.shared.info("trainer: RequestControl -> \(r1?.description ?? "timeout")")
                guard r1 == .success else {
                    self.finishCommandStep(retryDelay: 1.5)
                    return
                }
                self.sendFtmsDirect(Ftms.start()) { [weak self] r2 in
                    guard let self else { return }
                    Logger.shared.info("trainer: Start -> \(r2?.description ?? "timeout")")
                    self.trainerHasControl = true
                    self.appliedCommand = nil
                    self.commandBusy = false
                    self.pumpTrainerCommand()
                }
            }
            return
        }

        guard let cmd = desired else { finishCommandStep(); return }
        sendFtmsDirect(cmd.encode()) { [weak self] res in
            guard let self else { return }
            if res == .controlNotPermitted {
                Logger.shared.warn("trainer: ControlNotPermitted — re-requesting control")
                self.trainerHasControl = false
                self.appliedCommand = nil
                self.finishCommandStep(retryDelay: 0.2)
                return
            }
            self.logTrainerCommand(cmd, res: res)
            if res == .success || res == .opCodeNotSupported || res == .invalidParameter {
                self.appliedCommand = cmd
            }
            self.finishCommandStep()
        }
    }

    private func finishCommandStep(retryDelay: TimeInterval? = nil) {
        commandBusy = false
        let again = commandQueued
        commandQueued = false
        if let d = retryDelay {
            queue.asyncAfter(deadline: .now() + d) { [weak self] in self?.pumpTrainerCommand() }
        } else if again || desiredCommand != appliedCommand {
            pumpTrainerCommand()
        }
    }

    private func logTrainerCommand(_ cmd: TrainerCommand, res: FtmsResult?) {
        if case .power(let w) = cmd, res == .success {
            if abs(w - lastLoggedPower) < 10 && Date().timeIntervalSince(lastPowerLogTime) < 10 { return }
            lastLoggedPower = w
            lastPowerLogTime = Date()
        } else {
            lastLoggedPower = Int.min
        }
        Logger.shared.info("trainer <- \(cmd) : \(res?.description ?? "timeout")")
    }

    private func sendFtmsDirect(_ bytes: [UInt8], completion: @escaping (FtmsResult?) -> Void) {
        guard let p = trainerPeripheral, let cp = trainerCp, trainerReady, let op = bytes.first else {
            completion(nil)
            return
        }
        pendingOp = op
        pendingCallback = completion
        let timeout = DispatchWorkItem { [weak self] in
            self?.completePendingFtms(nil)
        }
        pendingTimeout = timeout
        queue.asyncAfter(deadline: .now() + 2.5, execute: timeout)
        let writeType: CBCharacteristicWriteType = cp.properties.contains(.write) ? .withResponse : .withoutResponse
        p.writeValue(Data(bytes), for: cp, type: writeType)
    }

    private func completePendingFtms(_ res: FtmsResult?) {
        pendingTimeout?.cancel()
        pendingTimeout = nil
        pendingOp = nil
        let cb = pendingCallback
        pendingCallback = nil
        cb?(res)
    }

    // MARK: - Zwift Click v2 Handling

    private func handleClickValue(ctx: ClickContext, uuid: CBUUID, bytes: [UInt8]) {
        if uuid == CBUUID(nsuuid: BleUuids.batteryLevel), let b = bytes.first {
            if !ctx.batteryFromNotif {
                ctx.batteryPercent = Int(b)
                notifyState()
            }
            return
        }

        let now = Date()
        ctx.lastAnyFrameAt = now
        ctx.totalFrames += 1
        if let map = ZwiftClickProtocol.buttonMap(bytes) {
            ctx.unlockCheck.noteButtonFrame(now: now)
            if map != 0xFFFF_FFFF { ctx.lastPressAt = now }
            ctx.lastMap = map
            let pressedNow = ZwiftClickProtocol.pressed(map, side: ctx.side)
            let rising = ctx.edges.feed(pressedNow)
            let released = ctx.edges.released
            if !released.isEmpty {
                Logger.shared.info("\(ctx.side.rawValue): released [\(released)]")
                DispatchQueue.main.async { self.onClickReleased?(ctx.side, released) }
            }
            if !rising.isEmpty {
                Logger.shared.info("\(ctx.side.rawValue): pressed [\(rising)]")
                DispatchQueue.main.async { self.onClickPressed?(ctx.side, rising) }
            }
            return
        }

        if let pct = ZwiftClickProtocol.battery(bytes) {
            ctx.batteryFromNotif = true
            if ctx.batteryPercent != pct {
                ctx.batteryPercent = pct
                Logger.shared.info("\(ctx.side.rawValue): battery \(pct)% (0x19)")
                notifyState()
            }
            return
        }

        if ZwiftClickProtocol.isHandshakeReply(bytes) {
            Logger.shared.info("\(ctx.side.rawValue): handshake reply [\(bytes.hexString)]")
            return
        }

        if ZwiftClickProtocol.isLock(bytes) {
            ctx.unlockCheck.noteLock()
            Logger.shared.warn("\(ctx.side.rawValue): LOCKED — sending RESET")
            if shouldKeepClicksAwake() { sendReset(ctx: ctx, why: "locked") }
            return
        }

        if ZwiftClickProtocol.isChallenge(bytes) {
            ctx.unlockCheck.noteChallenge(now: now)
            let up = ctx.unlockCheck.upSeconds(now: now)
            Logger.shared.info("\(ctx.side.rawValue): unlock challenge at +\(String(format: "%.1f", up))s")
            return
        }

        if let st = ZwiftClickProtocol.status(bytes) {
            Logger.shared.info("\(ctx.side.rawValue): status field=\(st.field) mode=\(st.mode) [\(bytes.hexString)]")
            return
        }

        if let first = bytes.first, first != ZwiftClickProtocol.opEmpty && first != ZwiftClickProtocol.opDeviceInfo {
            Logger.shared.info("\(ctx.side.rawValue): frame \(uuid) [\(bytes.hexString)]")
        }
    }

    public func reconnectClicks() {
        queue.async {
            Logger.shared.info("ble: manual reconnect of Clicks requested")
            for ctx in [self.rightCtx, self.leftCtx] {
                if let p = ctx.peripheral {
                    if ctx.connected && ctx.ready && ctx.syncRx != nil {
                        self.sendReset(ctx: ctx, why: "manual reset")
                    } else {
                        self.central.cancelPeripheralConnection(p)
                        self.central.connect(p, options: nil)
                    }
                }
            }
        }
    }

    private func keepAliveTick() {
        let now = Date()
        let keepAwake = shouldKeepClicksAwake()

        // Periodic health log & silent-link watchdog (catches stalled macOS BLE links!)
        if now.timeIntervalSince(lastHealthLog) >= 15 {
            lastHealthLog = now
            let rAgo = rightCtx.connected ? String(format: "%.0fs", now.timeIntervalSince(rightCtx.lastAnyFrameAt)) : "-"
            let lAgo = leftCtx.connected ? String(format: "%.0fs", now.timeIntervalSince(leftCtx.lastAnyFrameAt)) : "-"
            Logger.shared.info("ble health: trainer=\(trainerState.rawValue) right=\(rightCtx.linkState.rawValue)(frames=\(rightCtx.totalFrames),last=\(rAgo)) left=\(leftCtx.linkState.rawValue)(frames=\(leftCtx.totalFrames),last=\(lAgo)) keepAwake=\(keepAwake)")
        }

        // Silent-stall recovery: ONLY for left puck (it sends 0x2A battery voltage every ~5s; right puck is legitimately silent when idle)
        if leftCtx.connected && leftCtx.ready && leftCtx.totalFrames >= 5 && now.timeIntervalSince(leftCtx.lastAnyFrameAt) > 30 {
            if let p = leftCtx.peripheral {
                Logger.shared.warn("\(leftCtx.side.rawValue): silent for >30s (stalled BLE link) — forcing reconnect")
                leftCtx.lastAnyFrameAt = now
                central.cancelPeripheralConnection(p)
                central.connect(p, options: nil)
            }
        }

        // Evaluate left puck unlock status
        if leftCtx.connected && leftCtx.ready {
            let verdict = leftCtx.unlockCheck.verdict(now: now)
            if verdict != leftCtx.unlockLogged {
                leftCtx.unlockLogged = verdict
                Logger.shared.info("click-left: unlock verdict = \(verdict.rawValue)")
                notifyState()
            }
        }

        let leftEnabledAndConnected = leftCtx.connected && leftCtx.ready && leftCtx.unlockCheck.verdict(now: now) == .enabled

        // Keep-alive RESET for right puck (50s, skipped when left puck is unlocked & connected)
        tickPuckReset(
            ctx: rightCtx,
            now: now,
            keepAwake: keepAwake,
            rest: leftEnabledAndConnected,
            interval: TimeInterval(max(10, config.rightKeepAliveSeconds)),
            grace: 8
        )

        // Keep-alive RESET for left puck (40s, skipped when unlocked)
        let leftUnlocked = leftCtx.unlockCheck.verdict(now: now) == .enabled
        let leftWaitingVerdict = leftCtx.unlockCheck.verdict(now: now) == .unknown && leftCtx.unlockCheck.upSeconds(now: now) < LeftUnlockCheck.decideAt
        tickPuckReset(
            ctx: leftCtx,
            now: now,
            keepAwake: keepAwake,
            rest: leftUnlocked || leftWaitingVerdict,
            interval: TimeInterval(max(10, config.leftKeepAliveSeconds)),
            grace: 5
        )
    }

    private func tickPuckReset(ctx: ClickContext, now: Date, keepAwake: Bool, rest: Bool, interval: TimeInterval, grace: TimeInterval) {
        guard ctx.connected && ctx.ready else { return }
        if !keepAwake {
            if ctx.side == .right { ctx.connectedAt = now }
            return
        }
        if rest { return }

        let up = now.timeIntervalSince(ctx.connectedAt)
        guard up >= interval else { return }
        // Don't interrupt a burst of clicks or a held button
        let latest = interval + grace
        if now.timeIntervalSince(ctx.lastPressAt) < 2.0 && up < latest { return }
        if let m = ctx.lastMap, m != 0xFFFF_FFFF, up < latest + 3 { return }

        sendReset(ctx: ctx, why: "up \(Int(up))s")
    }

    private func sendReset(ctx: ClickContext, why: String) {
        guard let p = ctx.peripheral, let rx = ctx.syncRx else { return }
        let now = Date()
        ctx.connectedAt = now
        ctx.plannedResetAt = now
        ctx.resetsSent += 1
        let writeType: CBCharacteristicWriteType = rx.properties.contains(.writeWithoutResponse) ? .withoutResponse : .withResponse
        p.writeValue(Data([ZwiftClickProtocol.opReset]), for: rx, type: writeType)
        Logger.shared.info("\(ctx.side.rawValue): \(why), RESET #\(ctx.resetsSent) sent")
        notifyState()
    }

    private func saveConfig() {
        let copy = config
        copy.save()
        DispatchQueue.main.async { self.onConfigUpdated?(copy) }
    }

    private func notifyState() {
        DispatchQueue.main.async { self.onStateChanged?() }
    }
}
