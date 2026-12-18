import AppKit

public final class AppDelegate: NSObject, NSApplicationDelegate {
    private var engine: BridgeEngine!
    private var statusItem: NSStatusItem!
    private var overlay: OverlayPanel!

    // Dynamic menu items
    private var trainerItem: NSMenuItem!
    private var rightClickItem: NSMenuItem!
    private var leftClickItem: NSMenuItem!
    private var myWhooshItem: NSMenuItem!
    private var obcItem: NSMenuItem!
    private var gearInfoItem: NSMenuItem!
    private var modeMenuItem: NSMenuItem!
    private var menuModeToggleItem: NSMenuItem!
    private var overlayToggleItem: NSMenuItem!
    private var overlayLockItem: NSMenuItem!
    private var keepAwakeItem: NSMenuItem!
    private var obcShiftItem: NSMenuItem!

    public func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)

        let cfg = BridgeConfig.load()
        engine = BridgeEngine(config: cfg)

        let origin: CGPoint? = (cfg.overlayX != nil && cfg.overlayY != nil)
            ? CGPoint(x: cfg.overlayX!, y: cfg.overlayY!) : nil
        overlay = OverlayPanel(initial: engine.snapshot(), origin: origin)
        if cfg.showOverlay {
            overlay.orderFrontRegardless()
        }

        setupMenuBar()

        engine.onSnapshot = { [weak self] snap in
            self?.updateUI(snap)
        }
        engine.start()
        Logger.shared.info("TrainerBridge Mac UI ready. Log: \(BridgeConfig.logURL.path)")
    }

    public func applicationWillTerminate(_ notification: Notification) {
        let sem = DispatchSemaphore(value: 0)
        engine.stop { sem.signal() }
        _ = sem.wait(timeout: .now() + 2.0)
    }

    private func setupMenuBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.title = "TB 12"

        let menu = NSMenu()

        gearInfoItem = NSMenuItem(title: "Gear 12/24 · SIM", action: nil, keyEquivalent: "")
        gearInfoItem.isEnabled = false
        menu.addItem(gearInfoItem)
        menu.addItem(.separator())

        trainerItem = NSMenuItem(title: "Trainer: scanning...", action: nil, keyEquivalent: "")
        trainerItem.isEnabled = false
        rightClickItem = NSMenuItem(title: "Right Click: scanning...", action: nil, keyEquivalent: "")
        rightClickItem.isEnabled = false
        leftClickItem = NSMenuItem(title: "Left Click: scanning...", action: nil, keyEquivalent: "")
        leftClickItem.isEnabled = false
        myWhooshItem = NSMenuItem(title: "MyWhoosh DirCon: waiting", action: nil, keyEquivalent: "")
        myWhooshItem.isEnabled = false
        obcItem = NSMenuItem(title: "OpenBikeControl: waiting", action: nil, keyEquivalent: "")
        obcItem.isEnabled = false

        menu.addItem(trainerItem)
        menu.addItem(rightClickItem)
        menu.addItem(leftClickItem)
        menu.addItem(myWhooshItem)
        menu.addItem(obcItem)
        menu.addItem(.separator())

        let upItem = NSMenuItem(title: "Gear Up (+)", action: #selector(onGearUp), keyEquivalent: "+")
        upItem.target = self
        let downItem = NSMenuItem(title: "Gear Down (−)", action: #selector(onGearDown), keyEquivalent: "-")
        downItem.target = self
        menu.addItem(upItem)
        menu.addItem(downItem)

        // Ride mode submenu
        modeMenuItem = NSMenuItem(title: "Ride Mode", action: nil, keyEquivalent: "")
        let modeSub = NSMenu()
        for m in [RideMode.sim, .flat, .erg] {
            let mi = NSMenuItem(title: m.rawValue, action: #selector(onSelectMode(_:)), keyEquivalent: "")
            mi.representedObject = m
            mi.target = self
            modeSub.addItem(mi)
        }
        modeMenuItem.submenu = modeSub
        menu.addItem(modeMenuItem)

        // Gear preset submenu
        let presetItem = NSMenuItem(title: "Gear Table", action: nil, keyEquivalent: "")
        let presetSub = NSMenu()
        for p in GearPreset.allCases {
            let pi = NSMenuItem(title: p.rawValue, action: #selector(onSelectPreset(_:)), keyEquivalent: "")
            pi.representedObject = p
            pi.target = self
            if p == engine.config.gearPreset { pi.state = .on }
            presetSub.addItem(pi)
        }
        presetItem.submenu = presetSub
        menu.addItem(presetItem)

        // Rider weight submenu
        let weightItem = NSMenuItem(title: "Rider Weight (\(Int(engine.config.riderMassKg)) kg)", action: nil, keyEquivalent: "")
        let weightSub = NSMenu()
        for w in stride(from: 50, through: 115, by: 5) {
            let wi = NSMenuItem(title: "\(w) kg", action: #selector(onSelectWeight(_:)), keyEquivalent: "")
            wi.tag = w
            wi.target = self
            if Int(engine.config.riderMassKg) == w { wi.state = .on }
            weightSub.addItem(wi)
        }
        weightItem.submenu = weightSub
        menu.addItem(weightItem)

        menu.addItem(.separator())

        menuModeToggleItem = NSMenuItem(title: "Menu Control Mode (Hold Y)", action: #selector(onToggleMenuMode), keyEquivalent: "")
        menuModeToggleItem.target = self
        menu.addItem(menuModeToggleItem)

        keepAwakeItem = NSMenuItem(title: "Keep Clicks Awake Always (Test)", action: #selector(onToggleKeepAwake), keyEquivalent: "")
        keepAwakeItem.target = self
        menu.addItem(keepAwakeItem)

        obcShiftItem = NSMenuItem(title: "Also Send Shifts to OpenBikeControl", action: #selector(onToggleObcShift), keyEquivalent: "")
        obcShiftItem.target = self
        obcShiftItem.state = engine.config.forwardShiftsToObc ? .on : .off
        menu.addItem(obcShiftItem)

        menu.addItem(.separator())

        overlayToggleItem = NSMenuItem(title: "Show HUD Overlay", action: #selector(onToggleOverlay), keyEquivalent: "")
        overlayToggleItem.target = self
        overlayToggleItem.state = engine.config.showOverlay ? .on : .off
        menu.addItem(overlayToggleItem)

        overlayLockItem = NSMenuItem(title: "Unlock HUD Position (Drag)", action: #selector(onToggleOverlayLock), keyEquivalent: "")
        overlayLockItem.target = self
        menu.addItem(overlayLockItem)

        let rescanItem = NSMenuItem(title: "Rescan Bluetooth Devices", action: #selector(onRescan), keyEquivalent: "")
        rescanItem.target = self
        menu.addItem(rescanItem)

        let reconnectClicksItem = NSMenuItem(title: "Reset / Reconnect Clicks", action: #selector(onReconnectClicks), keyEquivalent: "")
        reconnectClicksItem.target = self
        menu.addItem(reconnectClicksItem)

        let openLogItem = NSMenuItem(title: "Open Log File", action: #selector(onOpenLog), keyEquivalent: "")
        openLogItem.target = self
        menu.addItem(openLogItem)

        let openCfgItem = NSMenuItem(title: "Open Config Folder", action: #selector(onOpenConfigFolder), keyEquivalent: "")
        openCfgItem.target = self
        menu.addItem(openCfgItem)

        menu.addItem(.separator())

        let quitItem = NSMenuItem(title: "Quit Trainer Bridge", action: #selector(onQuit), keyEquivalent: "q")
        quitItem.target = self
        menu.addItem(quitItem)

        statusItem.menu = menu
    }

    private func updateUI(_ s: BridgeSnapshot) {
        overlay.update(s)

        if s.mode == .erg {
            statusItem.button?.title = "⚡\(s.targetPowerW ?? 0)W"
        } else {
            statusItem.button?.title = "⚙︎ \(s.gear) \(s.mode.rawValue)"
        }

        gearInfoItem.title = s.mode == .erg
            ? "ERG \(s.targetPowerW ?? 0) W (\(s.ergIntensityPct)%) · \(s.powerW) W · \(s.cadenceRpm) rpm"
            : "Gear \(s.gear)/\(s.gearCount) (\(s.mode.rawValue)) · \(s.powerW) W · \(s.cadenceRpm) rpm"

        trainerItem.title = "\(icon(s.trainerState)) Trainer: \(s.trainerName.isEmpty ? s.trainerState.rawValue : "\(s.trainerName) (\(s.trainerState.rawValue))")"
        let rBat = s.rightBattery.map { " · \($0)%" } ?? ""
        rightClickItem.title = "\(icon(s.rightClickState)) Right Click: \(s.rightClickState.rawValue)\(rBat)"
        let lBat = s.leftBattery.map { " · \($0)%" } ?? ""
        let lUnlock = s.leftClickState == .connected ? " [\(s.leftUnlock.rawValue)]" : ""
        leftClickItem.title = "\(icon(s.leftClickState)) Left Click: \(s.leftClickState.rawValue)\(lBat)\(lUnlock)"
        myWhooshItem.title = "\(s.dirConClients > 0 ? "🟢" : "⚪️") MyWhoosh DirCon: \(s.dirConClients > 0 ? "connected (\(s.dirConClients))" : (s.mdnsRunning ? "advertising" : "mDNS off"))"
        obcItem.title = "\(s.obcClients > 0 ? "🟢" : "⚪️") OpenBikeControl: \(s.obcClients > 0 ? "connected" : "advertising")"

        menuModeToggleItem.state = s.menuControlMode ? .on : .off
        if let items = modeMenuItem.submenu?.items {
            for mi in items {
                if let m = mi.representedObject as? RideMode {
                    mi.state = (m == s.mode) ? .on : .off
                }
            }
        }
    }

    private func icon(_ st: LinkState) -> String {
        switch st {
        case .connected: return "🟢"
        case .reconnecting: return "🟡"
        case .disconnected: return "🔴"
        }
    }

    @objc private func onGearUp() { engine.stepUp(source: "Menu") }
    @objc private func onGearDown() { engine.stepDown(source: "Menu") }

    @objc private func onSelectMode(_ sender: NSMenuItem) {
        if let m = sender.representedObject as? RideMode {
            engine.setRideMode(m)
        }
    }

    @objc private func onSelectPreset(_ sender: NSMenuItem) {
        guard let p = sender.representedObject as? GearPreset else { return }
        engine.setGearPreset(p)
        sender.menu?.items.forEach { $0.state = ($0 == sender) ? .on : .off }
    }

    @objc private func onSelectWeight(_ sender: NSMenuItem) {
        engine.setRiderWeightKg(Double(sender.tag))
        sender.menu?.items.forEach { $0.state = ($0 == sender) ? .on : .off }
        sender.menu?.supermenu?.items.first(where: { $0.submenu == sender.menu })?.title = "Rider Weight (\(sender.tag) kg)"
    }

    @objc private func onToggleMenuMode() { engine.toggleMenuControlMode() }

    @objc private func onToggleKeepAwake() {
        engine.keepClicksAwakeAlways.toggle()
        keepAwakeItem.state = engine.keepClicksAwakeAlways ? .on : .off
    }

    @objc private func onToggleObcShift() {
        let next = !engine.config.forwardShiftsToObc
        engine.setForwardShiftsToObc(next)
        obcShiftItem.state = next ? .on : .off
    }

    @objc private func onToggleOverlay() {
        if overlay.isVisible {
            overlay.orderOut(nil)
            overlayToggleItem.state = .off
        } else {
            overlay.orderFrontRegardless()
            overlayToggleItem.state = .on
        }
    }

    @objc private func onToggleOverlayLock() {
        overlay.isLocked.toggle()
        overlayLockItem.state = overlay.isLocked ? .off : .on
        overlayLockItem.title = overlay.isLocked ? "Unlock HUD Position (Drag)" : "Lock HUD Position (Click-Through)"
        if overlay.isLocked {
            var cfg = engine.config
            cfg.overlayX = Double(overlay.frame.origin.x)
            cfg.overlayY = Double(overlay.frame.origin.y)
            cfg.save()
        }
    }

    @objc private func onRescan() { engine.ble.rescan() }
    @objc private func onReconnectClicks() { engine.ble.reconnectClicks() }

    @objc private func onOpenLog() {
        NSWorkspace.shared.open(BridgeConfig.logURL)
    }

    @objc private func onOpenConfigFolder() {
        NSWorkspace.shared.open(BridgeConfig.appSupportDir)
    }

    @objc private func onQuit() {
        NSApp.terminate(nil)
    }
}
