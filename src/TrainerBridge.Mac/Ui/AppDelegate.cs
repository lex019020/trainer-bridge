using System.Diagnostics;
using AppKit;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;
using TrainerBridge.Mac.Ble;
using TrainerBridge.Mac.Platform;

namespace TrainerBridge.Mac.Ui;

/// <summary>
/// macOS menu bar application hosting <see cref="BridgeEngine"/> via <see cref="MacPlatform"/>.
/// All config edits go through <see cref="ConfigFile.Save"/> (single source of truth; missing keys keep defaults).
/// </summary>
sealed class AppDelegate : NSApplicationDelegate
{
    FileStream? _instanceLock;
    MacBleCentral? _ble;
    MacPlatform? _platform;
    BridgeConfig _cfg = new();
    BridgeEngine? _engine;

    NSStatusItem? _statusItem;
    OverlayPanel? _overlay;
    NSTimer? _uiTimer;
    NSTimer? _holdTimer;

    // Dynamic menu items
    NSMenuItem _gearInfoItem = null!;
    NSMenuItem _trainerItem = null!;
    NSMenuItem _rightClickItem = null!;
    NSMenuItem _leftClickItem = null!;
    NSMenuItem _appItem = null!;
    NSMenuItem _weightMenuItem = null!;
    NSMenuItem _presetMenuItem = null!;
    NSMenuItem _overlayToggleItem = null!;
    NSMenuItem _overlayLockItem = null!;
    NSMenuItem _scanItem = null!;

    readonly object _configSaveGate = new();
    bool _overlayUserVisible;
    bool _myWhooshRunning;
    DateTime _lastMyWhooshCheckUtc;
    bool _restarting;
    bool _restartPending;

    public override void DidFinishLaunching(NSNotification notification)
    {
        NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Accessory;

        Directory.CreateDirectory(BridgeConfig.DataDirectory);
        if (!AcquireSingleInstanceLock())
        {
            ShowAlert("Trainer Bridge is already running.", NSAlertStyle.Informational);
            NSApplication.SharedApplication.Terminate(this);
            return;
        }

        Log.Init(Path.Combine(BridgeConfig.DataDirectory, "logs"), "bridge", console: false);

        try
        {
            _cfg = BridgeConfig.Load();
        }
        catch (Exception ex)
        {
            Log.Error("config load failed", ex);
            ShowAlert($"Error in config.json:\n{ex.Message}\n\nFix {BridgeConfig.DefaultPath} and restart Trainer Bridge.", NSAlertStyle.Critical);
            NSApplication.SharedApplication.Terminate(this);
            return;
        }

        Log.Info($"TrainerBridge Mac starting; data {BridgeConfig.DataDirectory}; config {BridgeConfig.DefaultPath}");

        _ble = new MacBleCentral();
        _overlay = new OverlayPanel(_cfg.OverlayCorner);
        _overlayUserVisible = _cfg.ShowOverlay;

        SetupMenuBar();
        StartEngine();

        if (string.IsNullOrWhiteSpace(_cfg.TrainerAddress))
        {
            Log.Info("no TrainerAddress in config.json: starting initial BLE discovery scan");
            RunDeviceScan(TimeSpan.FromSeconds(20));
        }

        _uiTimer = NSTimer.CreateRepeatingScheduledTimer(0.25, _ => RefreshUi());
        RefreshUi();
    }

    public override void WillTerminate(NSNotification notification)
    {
        _uiTimer?.Invalidate();
        _uiTimer = null;
        _holdTimer?.Invalidate();
        _holdTimer = null;

        StopEngineSync();
        _ble?.Dispose();
        _ble = null;
        _instanceLock?.Dispose();
        _instanceLock = null;
    }

    bool AcquireSingleInstanceLock()
    {
        try
        {
            var lockPath = Path.Combine(BridgeConfig.DataDirectory, "trainer-bridge.lock");
            _instanceLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    void StartEngine()
    {
        if (_ble is null) return;
        _platform = new MacPlatform(_ble);
        var engine = new BridgeEngine(_cfg, _platform);
        engine.Hold += hold => BeginInvokeOnMainThread(() => OnHold(hold));
        engine.Start();
        _engine = engine;
        UpdateOverlayVisibility(forceCheckProcess: true);
    }

    void StopEngineSync()
    {
        var engine = _engine;
        _engine = null;
        var platform = _platform;
        _platform = null;
        if (engine is null)
        {
            platform?.DisposeMdns();
            return;
        }
        try
        {
            // BridgeEngine.DisposeAsync allows up to 4 s for trainer ReleaseAsync + 3 s for task shutdown before mDNS dispose.
            Task.Run(async () => await engine.DisposeAsync()).Wait(TimeSpan.FromSeconds(9));
        }
        catch (Exception ex) { Log.Error("shutdown", ex); }
        finally { platform?.DisposeMdns(); }
    }

    void RestartEngineWithReloadedConfig()
    {
        if (_restarting)
        {
            _restartPending = true;
            return;
        }
        _restarting = true;
        _restartPending = false;
        Task.Run(async () =>
        {
            try
            {
                var old = _engine;
                _engine = null;
                if (old is not null) await old.DisposeAsync();
                BridgeConfig nextCfg;
                lock (_configSaveGate) nextCfg = BridgeConfig.Load();
                BeginInvokeOnMainThread(() =>
                {
                    _cfg = nextCfg;
                    SyncMenuSelections();
                    StartEngine();
                    RefreshUi();
                    _restarting = false;
                    if (_restartPending) RestartEngineWithReloadedConfig();
                });
            }
            catch (Exception ex)
            {
                Log.Error("engine restart", ex);
                BeginInvokeOnMainThread(() =>
                {
                    _restarting = false;
                    if (_restartPending) RestartEngineWithReloadedConfig();
                });
            }
        });
    }

    void RunDeviceScan(TimeSpan duration)
    {
        if (_ble is null) return;
        _scanItem.Title = "Scanning for Devices…";
        _scanItem.Enabled = false;

        var discovered = new Dictionary<string, object?>();
        var gate = new object();

        _ble.StartDiscoveryScan(duration, dev =>
        {
            string? key = dev.Kind switch
            {
                DeviceKind.Trainer when string.IsNullOrWhiteSpace(_cfg.TrainerAddress) => nameof(BridgeConfig.TrainerAddress),
                DeviceKind.ClickRight when string.IsNullOrWhiteSpace(_cfg.ClickAddress) => nameof(BridgeConfig.ClickAddress),
                DeviceKind.ClickLeft when string.IsNullOrWhiteSpace(_cfg.LeftClickAddress) => nameof(BridgeConfig.LeftClickAddress),
                _ => null,
            };
            if (key is null) return;

            bool changed;
            lock (gate)
            {
                changed = !discovered.ContainsKey(key);
                if (changed) discovered[key] = dev.UuidString;
            }
            if (!changed) return;

            try
            {
                lock (_configSaveGate)
                    ConfigFile.Save(BridgeConfig.DefaultPath, new Dictionary<string, object?> { [key] = dev.UuidString });
                Log.Info($"mac: saved {key} = {dev.UuidString} ({dev.Name}) to config.json");
                BeginInvokeOnMainThread(() =>
                {
                    RestartEngineWithReloadedConfig();
                    bool allKnown;
                    lock (gate)
                    {
                        allKnown = (!string.IsNullOrWhiteSpace(_cfg.TrainerAddress) || discovered.ContainsKey(nameof(BridgeConfig.TrainerAddress)))
                            && (!string.IsNullOrWhiteSpace(_cfg.ClickAddress) || discovered.ContainsKey(nameof(BridgeConfig.ClickAddress)))
                            && (!string.IsNullOrWhiteSpace(_cfg.LeftClickAddress) || discovered.ContainsKey(nameof(BridgeConfig.LeftClickAddress)));
                    }
                    if (allKnown) _ble?.StopDiscoveryScan("all devices saved");
                });
            }
            catch (Exception ex)
            {
                Log.Warn($"mac: save discovered {key}: {ex.Message}");
            }
        });

        _ = Task.Delay(duration + TimeSpan.FromSeconds(1)).ContinueWith(_ => BeginInvokeOnMainThread(() =>
        {
            _scanItem.Title = "Scan for Devices…";
            _scanItem.Enabled = true;
        }));
    }

    // ------------------------------------------------------------------ Menu bar UI

    void SetupMenuBar()
    {
        _statusItem = NSStatusBar.SystemStatusBar.CreateStatusItem(NSStatusItemLength.Variable);
        if (_statusItem.Button is not null) _statusItem.Button.Title = "TB";

        var menu = new NSMenu();

        _gearInfoItem = DisabledItem("Starting…");
        menu.AddItem(_gearInfoItem);
        menu.AddItem(NSMenuItem.SeparatorItem);

        _trainerItem = DisabledItem("Trainer: …");
        _rightClickItem = DisabledItem("Right Click: …");
        _leftClickItem = DisabledItem("Left Click: —");
        _appItem = DisabledItem("MyWhoosh: waiting");
        menu.AddItem(_trainerItem);
        menu.AddItem(_rightClickItem);
        menu.AddItem(_leftClickItem);
        menu.AddItem(_appItem);
        menu.AddItem(NSMenuItem.SeparatorItem);

        menu.AddItem(ActionItem("Gear Up (+)", "+", () => _engine?.Shift("up")));
        menu.AddItem(ActionItem("Gear Down (−)", "-", () => _engine?.Shift("down")));

        // Gear preset submenu (Core presets)
        _presetMenuItem = new NSMenuItem("Gear Table");
        var presetSub = new NSMenu();
        foreach (var preset in new[] { GearPreset.Zwift, GearPreset.Climbing, GearPreset.Fine })
        {
            var p = preset;
            var item = ActionItem(p.ToString(), "", () => OnSelectGearPreset(p));
            item.Tag = (int)p;
            presetSub.AddItem(item);
        }
        _presetMenuItem.Submenu = presetSub;
        menu.AddItem(_presetMenuItem);

        // Rider + bike mass submenu (Core's RiderMassKg includes bike)
        _weightMenuItem = new NSMenuItem($"Rider + Bike Mass ({_cfg.RiderMassKg:0} kg)");
        var weightSub = new NSMenu();
        for (int w = 50; w <= 115; w += 5)
        {
            int kg = w;
            var item = ActionItem($"{kg} kg", "", () => OnSelectMass(kg));
            item.Tag = kg;
            weightSub.AddItem(item);
        }
        _weightMenuItem.Submenu = weightSub;
        menu.AddItem(_weightMenuItem);

        menu.AddItem(NSMenuItem.SeparatorItem);

        _overlayToggleItem = ActionItem("Show HUD Overlay", "", OnToggleOverlay);
        _overlayLockItem = ActionItem("Unlock HUD Position (Drag)", "", OnToggleOverlayLock);
        menu.AddItem(_overlayToggleItem);
        menu.AddItem(_overlayLockItem);
        menu.AddItem(ActionItem("Reset HUD Position", "", () => _overlay?.ResetPosition(_cfg.OverlayCorner)));

        menu.AddItem(NSMenuItem.SeparatorItem);

        _scanItem = ActionItem("Scan for Devices…", "", () => RunDeviceScan(TimeSpan.FromSeconds(15)));
        menu.AddItem(_scanItem);
        menu.AddItem(ActionItem("Reset / Reconnect Clicks", "", () => _platform?.ReconnectClicks()));
        menu.AddItem(ActionItem("Copy Status", "", OnCopyStatus));
        menu.AddItem(ActionItem("Open Log Folder", "", () => OpenPath(Path.Combine(BridgeConfig.DataDirectory, "logs"))));
        menu.AddItem(ActionItem("Open Config Folder", "", () => OpenPath(BridgeConfig.DataDirectory)));

        menu.AddItem(NSMenuItem.SeparatorItem);
        menu.AddItem(ActionItem("Quit Trainer Bridge", "q", () => NSApplication.SharedApplication.Terminate(this)));

        _statusItem.Menu = menu;
        SyncMenuSelections();
    }

    void SyncMenuSelections()
    {
        if (_presetMenuItem?.Submenu is { } pSub)
            foreach (var item in pSub.Items)
                item.State = item.Tag == (int)_cfg.Gears ? NSCellStateValue.On : NSCellStateValue.Off;

        if (_weightMenuItem is not null)
        {
            _weightMenuItem.Title = $"Rider + Bike Mass ({_cfg.RiderMassKg:0} kg)";
            if (_weightMenuItem.Submenu is { } wSub)
                foreach (var item in wSub.Items)
                    item.State = item.Tag == (int)Math.Round(_cfg.RiderMassKg) ? NSCellStateValue.On : NSCellStateValue.Off;
        }

        if (_overlayToggleItem is not null)
            _overlayToggleItem.State = _overlayUserVisible ? NSCellStateValue.On : NSCellStateValue.Off;
    }

    void OnHold(HoldProgress hold)
    {
        _overlay?.ShowHold(hold);
        if (_holdTimer is null)
            _holdTimer = NSTimer.CreateRepeatingScheduledTimer(0.05, _ =>
            {
                if (_overlay is { IsAnimatingHold: true } ov && _engine is { } eng)
                    ov.Update(eng.Overlay());
                else
                {
                    _holdTimer?.Invalidate();
                    _holdTimer = null;
                }
            });
    }

    void RefreshUi()
    {
        var engine = _engine;
        if (engine is null) return;

        var st = engine.Overlay();
        _overlay?.Update(st);
        UpdateOverlayVisibility(forceCheckProcess: false);

        if (_statusItem?.Button is { } btn)
        {
            btn.Title = st.Mode.Equals("ERG", StringComparison.OrdinalIgnoreCase)
                ? $"⚡ {st.BigText}{st.UnitText}"
                : $"⚙ {st.BigText} {st.Mode}";
        }

        _gearInfoItem.Title = $"{st.Mode}: {st.BigText} {st.UnitText}" + (string.IsNullOrWhiteSpace(st.Detail) ? "" : $" · {st.Detail}");
        _trainerItem.Title = $"{DotIcon(st.Trainer)} Trainer: {DotText(st.Trainer, string.IsNullOrWhiteSpace(_cfg.TrainerAddress))}";
        _rightClickItem.Title = $"{DotIcon(st.Click)} Right Click: {DotText(st.Click, string.IsNullOrWhiteSpace(_cfg.ClickAddress))}";
        _leftClickItem.Title = st.LeftClick is { } ldot
            ? $"{DotIcon(ldot)} Left Click: {DotText(ldot, false)}"
            : "⚪ Left Click: not paired";
        _appItem.Title = $"{DotIcon(st.App)} MyWhoosh: {(st.App == LinkDot.On ? "connected" : engine.StartError ?? "waiting")}";
    }

    void UpdateOverlayVisibility(bool forceCheckProcess)
    {
        if (_overlay is null) return;
        if (!_overlayUserVisible)
        {
            if (_overlay.IsVisible) _overlay.OrderOut(null);
            return;
        }

        bool show = true;
        if (_cfg.OverlayOnlyWithMyWhoosh && _platform is not null)
        {
            var now = DateTime.UtcNow;
            if (forceCheckProcess || now - _lastMyWhooshCheckUtc >= TimeSpan.FromSeconds(2))
            {
                _lastMyWhooshCheckUtc = now;
                _myWhooshRunning = _platform.MyWhoosh.IsRunning;
            }
            show = _myWhooshRunning || (_engine?.AppConnected ?? false) || !_overlay.IsLocked;
        }

        if (show && !_overlay.IsVisible) _overlay.OrderFrontRegardless();
        else if (!show && _overlay.IsVisible) _overlay.OrderOut(null);
    }

    void OnSelectGearPreset(GearPreset preset)
    {
        _cfg.Gears = preset;
        _cfg.ApplyGears();
        _engine?.ApplyGearTable();
        SaveSetting(nameof(BridgeConfig.Gears), preset);
        SyncMenuSelections();
    }

    void OnSelectMass(int kg)
    {
        _cfg.RiderMassKg = kg;
        SaveSetting(nameof(BridgeConfig.RiderMassKg), (double)kg);
        SyncMenuSelections();
    }

    void OnToggleOverlay()
    {
        _overlayUserVisible = !_overlayUserVisible;
        _overlayToggleItem.State = _overlayUserVisible ? NSCellStateValue.On : NSCellStateValue.Off;
        if (_overlayUserVisible) _overlay?.OrderFrontRegardless();
        else _overlay?.OrderOut(null);
    }

    void OnToggleOverlayLock()
    {
        if (_overlay is null) return;
        _overlay.IsLocked = !_overlay.IsLocked;
        _overlayLockItem.State = _overlay.IsLocked ? NSCellStateValue.Off : NSCellStateValue.On;
        _overlayLockItem.Title = _overlay.IsLocked ? "Unlock HUD Position (Drag)" : "Lock HUD Position (Click-Through)";
        if (!_overlay.IsLocked) _overlay.OrderFrontRegardless();
    }

    void OnCopyStatus()
    {
        if (_engine is null) return;
        var pb = NSPasteboard.GeneralPasteboard;
        pb.ClearContents();
        pb.SetStringForType(_engine.Status(), NSPasteboardType.String.GetConstant()!);
    }

    void SaveSetting(string key, object? value)
    {
        try
        {
            lock (_configSaveGate)
                ConfigFile.Save(BridgeConfig.DefaultPath, new Dictionary<string, object?> { [key] = value });
        }
        catch (Exception ex) { Log.Warn($"config save {key}: {ex.Message}"); }
    }

    static void OpenPath(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            NSWorkspace.SharedWorkspace.OpenUrl(NSUrl.FromFilename(path));
        }
        catch (Exception ex) { Log.Warn($"open {path}: {ex.Message}"); }
    }

    static NSMenuItem DisabledItem(string title) => new(title) { Enabled = false };

    static NSMenuItem ActionItem(string title, string key, Action handler) =>
        new(title, key, (_, _) => handler());

    static string DotIcon(LinkDot dot) => dot switch
    {
        LinkDot.On => "🟢",
        LinkDot.Reconnecting => "🟡",
        _ => "🔴",
    };

    static string DotText(LinkDot dot, bool unpaired) => unpaired ? "not paired (Scan)" : dot switch
    {
        LinkDot.On => "connected",
        LinkDot.Reconnecting => "reconnecting",
        _ => "disconnected",
    };

    static void ShowAlert(string message, NSAlertStyle style)
    {
        using var alert = new NSAlert
        {
            AlertStyle = style,
            MessageText = "Trainer Bridge",
            InformativeText = message,
        };
        alert.RunModal();
    }
}
