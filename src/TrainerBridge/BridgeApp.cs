using TrainerBridge.Core;
using TrainerBridge.Core.Platform;
using TrainerBridge.Platform;
using TrainerBridge.Setup;
using TrainerBridge.Update;
using TrainerBridge.Ui;

namespace TrainerBridge;

/// <summary>The bridge as a tray app with the gear overlay.</summary>
static class BridgeApp
{
    const string MutexName = @"Local\TrainerBridge";

    /// <summary>The bridge runs (its mutex exists).</summary>
    public static bool IsRunning() { bool r = Mutex.TryOpenExisting(MutexName, out var m); m?.Dispose(); return r; }

    /// <summary>"run [--wait] [--updated]": --wait (a restart) waits up to 20 s for the bridge that is still closing; --updated: started by an update.</summary>
    public static int Run(string[] args)
    {
        Log.Init(Path.Combine(BridgeConfig.DataDirectory, "logs"), "bridge", console: false);
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(false, MutexName);
        bool first;
        try { first = mutex.WaitOne(args.Contains("--wait") ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            MessageBox.Show("Trainer Bridge is already running.", "Trainer Bridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }
        try { return RunOwned(args.Contains("--updated")); }
        finally { mutex.ReleaseMutex(); }
    }

    static int RunOwned(bool updated)
    {
        Updater.CleanUp();
        while (OtherApps.Running() is { } other)
        {
            var r = MessageBox.Show($"Close {other}: it holds the Click and the trainer.\nThen press Retry.", "Trainer Bridge",
                MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (r != DialogResult.Retry) return 1;
        }

        BridgeConfig cfg;
        try { cfg = BridgeConfig.Load(); }
        catch (Exception ex)
        {
            MessageBox.Show($"Error in config.json: {ex.Message}", "Trainer Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        Log.Info($"TrainerBridge {Program.Version} starting; config {BridgeConfig.DefaultPath}");
        if (string.IsNullOrWhiteSpace(cfg.TrainerAddress))
        {
            // the first start: the setup wizard, then the bridge with what it saved
            Log.Info("no TrainerAddress in config.json: setup");
            if (!SetupForm.Run(cfg, running: false)) return 1;
            cfg = BridgeConfig.Load();
            if (string.IsNullOrWhiteSpace(cfg.TrainerAddress)) return 1;
        }
        Log.Info($"gears {cfg.GearRatios.Length} ({cfg.GearRatios.First():0.00}..{cfg.GearRatios.Last():0.00}), start {cfg.FirstGear}, mass {cfg.RiderMassKg} kg, CdA {cfg.CdA}, mode {cfg.GearMode}, power source {cfg.PowerSource}" +
            (cfg.PowerSource == PowerSource.Trainer && cfg.LogPowerMeter && !string.IsNullOrWhiteSpace(cfg.PowerMeterAddress) ? " (the power meter for the ride CSV only)" : "") +
            (!string.IsNullOrWhiteSpace(cfg.SecondPowerMeterAddress) ? " (a second power meter for the ride CSV)" : ""));

        var platform = new WindowsPlatform(parkPointer: cfg.HidePointer, myWhooshLaunch: cfg.MyWhooshLaunch, zwiftLauncher: cfg.ZwiftLauncher);
        var engine = new BridgeEngine(cfg, platform);
        engine.Start();

        using var ctx = new TrayContext(engine, cfg, platform);
        if (updated) ctx.ShowUpdated();
        using var control = new ControlServer(cfg.ControlPort, line => ctx.HandleControl(line));
        try { control.Start(); } catch (Exception ex) { Log.Warn($"control port {cfg.ControlPort}: {ex.Message}"); }

        Application.Run(ctx);

        // Release the trainer before the process ends (off the UI thread: the engine's awaits must not need it).
        try { Task.Run(async () => await engine.DisposeAsync()).Wait(TimeSpan.FromSeconds(8)); }
        catch (Exception ex) { Log.Error("shutdown", ex); }
        return 0;
    }

    /// <summary>
    /// "setup" from a shortcut or a terminal: the wizard on its own; then the bridge is (re)started so the settings
    /// take effect.
    /// </summary>
    public static int Setup()
    {
        Log.Init(Path.Combine(BridgeConfig.DataDirectory, "logs"), "cli", console: false);
        ApplicationConfiguration.Initialize();
        BridgeConfig cfg;
        try { cfg = BridgeConfig.Load(); }
        catch (Exception ex)
        {
            MessageBox.Show($"Error in config.json: {ex.Message}", "Trainer Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        bool running = Mutex.TryOpenExisting(MutexName, out var other);
        other?.Dispose();
        if (!SetupForm.Run(cfg, running)) return 1;
        if (running)
        {
            if (MessageBox.Show("Restart Trainer Bridge now so the new settings take effect?", "Trainer Bridge",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
            ControlClient.Send("shutdown");
        }
        System.Diagnostics.Process.Start(Environment.ProcessPath!, "run --wait")?.Dispose();
        return 0;
    }
}

sealed class TrayContext : ApplicationContext
{
    readonly BridgeEngine _engine;
    readonly NotifyIcon _tray;
    readonly OverlayForm? _overlay;
    readonly SynchronizationContext _ui;
    readonly BridgeConfig _cfg;
    readonly IPlatform _platform;
    readonly System.Windows.Forms.Timer _visibility = new() { Interval = 2000 };

    // updates: looked for a minute after start and every 6 hours; installed by themselves while no ride is on
    readonly Updater _updater;
    readonly ToolStripMenuItem _updateItem;
    readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 60_000 };
    DateTime _nextCheckUtc = DateTime.UtcNow.AddMinutes(1);
    Version? _announced, _failed;
    bool _installing;

    public TrayContext(BridgeEngine engine, BridgeConfig cfg, IPlatform platform)
    {
        _engine = engine;
        _cfg = cfg;
        _platform = platform;
        _updater = new Updater(cfg);
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var menu = new ContextMenuStrip();
        menu.Items.Add("Gear +", null, (_, _) => _engine.Shift("up"));
        menu.Items.Add("Gear −", null, (_, _) => _engine.Shift("down"));
        menu.Items.Add("Gears…", null, (_, _) => OpenSettings(SetupPage.Gears));
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings(SetupPage.Devices));
        _updateItem = new ToolStripMenuItem("Update", null, (_, _) => InstallNow()) { Visible = false };
        menu.Items.Add(_updateItem);
        menu.Items.Add("Open log", null, (_, _) => OpenLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit (release the trainer)", null, (_, _) => ExitThread());
        _tray = new NotifyIcon
        {
            Icon = AppIcon.At(SystemInformation.SmallIconSize.Width),
            Text = "Trainer Bridge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        if (cfg.ShowOverlay)
        {
            var switchColor = cfg.ClickButtonColors.TryGetValue("B", out var b) ? ScreenHints.ParseColor(b) : Color.FromArgb(160, 164, 170);
            var upColor = cfg.ClickButtonColors.TryGetValue("+", out var plus) ? ScreenHints.ParseColor(plus) : Color.FromArgb(160, 164, 170);
            var minusColor = cfg.ClickButtonColors.TryGetValue("−", out var minus) ? ScreenHints.ParseColor(minus) : upColor;
            _overlay = new OverlayForm(_engine.Overlay, cfg.OverlayCorner, switchColor, upColor, minusColor);
            _badge = new CinemaBadge(_engine.Overlay);
            UpdateOverlayVisibility();
            _visibility.Tick += (_, _) => UpdateOverlayVisibility();
            _visibility.Start();
        }
        if ((cfg.JunctionClicks && cfg.JunctionHints) || cfg.MenuNavigation || cfg.LaunchOffer)
            _hints = new ScreenHints(cfg, platform.Screen)
            {
                LeftInUse = () => engine.LeftInUse, Notices = engine.ClickNotices, WorkoutStart = () => engine.WorkoutStart,
            };
        // the hints follow the pucks: drawn again when one starts or ends reconnecting, or the left Click comes into use
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        _cinemaTimer.Tick += (_, _) => CinemaTick();
        _cinemaTimer.Start();
        _updateTimer.Tick += async (_, _) => await UpdateTick();
        if (cfg.CheckUpdates) _updateTimer.Start();
        // the bridge pressed MyWhoosh's power button: everything goes at once (MyWhoosh takes a few seconds to go)
        engine.Menus.MyWhooshClosing += () => _ui.Post(_ => StartClosing(), null);
        // MyWhoosh is not running and the Click woke up: the offer to start it, in the middle of the screen
        if (engine.Launch is { } launch) launch.Changed += stage => _ui.Post(_ => _hints?.ShowLaunch(stage), null);
        if (engine.Zwift is { } zwift) zwift.Changed += stage => _ui.Post(_ => _hints?.ShowLaunch(stage), null);
        // B held before a workout switched the mode it starts in: the switch in the legend shows it
        engine.WorkoutStartChanged += () => _ui.Post(_ => _hints?.Refresh(), null);
        // a button held for an action: the ring around its badge fills (the ERG / SIM switch in the gear window)
        engine.Hold += h => _ui.Post(_ =>
        {
            _hints?.ShowHold(h);
            _overlay?.ShowHold(h);
            _badge?.ShowHold(h);
        }, null);
        // what is on the screen (menu, junction): hints, and the gear window hides in MyWhoosh menus
        engine.Watcher.Changed += st => _ui.Post(_ =>
        {
            _hints?.Show(st);
            // hide at once in a menu; show again only after 1.5 s without one (screens are not recognised mid-animation).
            // The pause menu is still the ride (MyWhoosh rides on behind it): the gear window stays there.
            if (cfg.MenuNavigation && st.InMenu && st.Menu?.Screen != Core.Menus.MenuScreens.Paused) _lastMenuUtc = DateTime.UtcNow;
            bool inMenu = DateTime.UtcNow - _lastMenuUtc < TimeSpan.FromSeconds(1.5);
            if (inMenu != _inMenu) { _inMenu = inMenu; UpdateOverlayVisibility(checkProcess: false); }
        }, null);
        SystemEvents_SessionEnding();
    }

    readonly ScreenHints? _hints;
    bool _inMenu, _myWhooshRunning;
    DateTime _lastMenuUtc = DateTime.MinValue;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 400 };
    string _pucks = "";
    /// <summary>Until when MyWhoosh is taken to be closing (the bridge pressed its power button): nothing of the bridge shows.</summary>
    DateTime _closingUntil;
    DateTime _closingChecked;

    bool Closing => DateTime.UtcNow < _closingUntil;

    // cinema mode: a film fills a screen in front of MyWhoosh (Core.Cinema)
    readonly Cinema _cinema = new();
    readonly CinemaBadge? _badge;
    readonly AppSound _sound = new("whoosh");
    readonly System.Windows.Forms.Timer _cinemaTimer = new() { Interval = 500 };
    Rectangle _cinemaScreen;
    DateTime _muteCheckedUtc;
    int _cinemaTicks;

    /// <summary>
    /// Cinema mode (<see cref="Cinema"/>): while MyWhoosh runs and another app fills a screen in front of it, the badge
    /// stands in for the gear window in that screen's corner, and MyWhoosh's sound is off (CinemaMode, CinemaMute).
    /// </summary>
    void CinemaTick()
    {
        var now = DateTime.UtcNow;
        // (without the gear window nothing else looks for MyWhoosh's process: every 2 s here)
        if (_overlay is null && _cinemaTicks++ % 4 == 0) _myWhooshRunning = OtherApps.MyWhooshRunning();
        bool may = _cfg.CinemaMode && (_myWhooshRunning || _engine.AppConnected) && !Closing;
        var front = may ? FullScreenApp.Front() : null;
        bool film = front is { } f && Cinema.Counts(f.ProcessName);
        bool changed = may ? _cinema.Update(film, now) : _cinema.Stop();
        if (film && front!.Value.Screen != _cinemaScreen)
        {
            // (the film went to another screen: the badge follows it)
            _cinemaScreen = front.Value.Screen;
            if (_cinema.On && !changed) _badge?.ShowOn(_cinemaScreen);
        }
        if (changed)
        {
            if (_cinema.On)
            {
                int muted = _cfg.CinemaMute ? _sound.Mute() : 0;
                _muteCheckedUtc = now;
                string sound = muted > 0 ? $"MyWhoosh muted ({muted})" : _cfg.CinemaMute ? "MyWhoosh plays no sound now" : "MyWhoosh not muted (CinemaMute off)";
                Log.Info($"cinema mode on ({front!.Value.ProcessName} fills the screen): {(_badge is null ? "" : "the badge instead of the gear window, ")}{sound}");
                _badge?.ShowOn(_cinemaScreen);
            }
            else
            {
                int back = _sound.Restore();
                Log.Info($"cinema mode off{(back > 0 ? $": MyWhoosh's sound on again ({back})" : "")}");
                _badge?.Hide();
            }
            UpdateOverlayVisibility(checkProcess: false);
        }
        else if (_cinema.On && _cfg.CinemaMute && now - _muteCheckedUtc > TimeSpan.FromSeconds(5))
        {
            // MyWhoosh may start another sound meanwhile (a new ride): muted too
            _muteCheckedUtc = now;
            if (_sound.Mute() is > 0 and var more) Log.Info($"cinema mode: MyWhoosh muted ({more} more)");
        }
        else if (!_cfg.CinemaMute && _sound.Muted && _sound.Restore() is > 0 and var back)
            Log.Info($"cinema mode: MyWhoosh's sound on again ({back}): CinemaMute off");
    }

    void StartClosing()
    {
        _closingUntil = DateTime.UtcNow.AddSeconds(20);
        Log.Info("MyWhoosh is closing: hints and gear window hidden");
        _hints?.Suppress(true);
        UpdateOverlayVisibility(checkProcess: false);
    }

    void Tick()
    {
        var key = $"{_engine.LeftInUse}|{string.Join("|", _engine.ClickNotices())}";
        if (key != _pucks) { _pucks = key; _hints?.Refresh(); }
        // closing: over once MyWhoosh is gone (or after 20 s, if it did not close)
        if (_closingUntil != default && DateTime.UtcNow - _closingChecked > TimeSpan.FromSeconds(1))
        {
            _closingChecked = DateTime.UtcNow;
            if (!Closing || !OtherApps.MyWhooshRunning())
            {
                _closingUntil = default;
                _hints?.Suppress(false);
                UpdateOverlayVisibility();
            }
        }
    }

    /// <summary>
    /// The overlay is only on screen while MyWhoosh runs (or is connected), unless configured otherwise,
    /// and not while a MyWhoosh menu is shown (it would cover menu items), nor in cinema mode (the badge shows then).
    /// </summary>
    void UpdateOverlayVisibility(bool checkProcess = true)
    {
        if (_overlay is null || _overlay.IsDisposed) return;
        if (checkProcess) _myWhooshRunning = OtherApps.MyWhooshRunning();
        bool app = !_cfg.OverlayOnlyWithMyWhoosh || _engine.AppConnected || _myWhooshRunning;
        bool show = app && !_inMenu && !Closing && !_cinema.On;
        string why = !app ? "MyWhoosh is not running" : Closing ? "MyWhoosh is closing" : _cinema.On ? "cinema mode" : _inMenu ? "MyWhoosh menu" : "MyWhoosh is running";
        if (show && !_overlay.Visible) { _overlay.Show(); Log.Info($"overlay shown ({why})"); }
        else if (!show && _overlay.Visible) { _overlay.Hide(); Log.Info($"overlay hidden ({why})"); }
    }

    void SystemEvents_SessionEnding()
    {
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => { Log.Info("Windows session ending"); ExitThread(); };
    }

    bool _setupOpen;

    /// <summary>
    /// The settings window from the tray at a page: the gears take effect at once (in the gear nearest the ratio ridden);
    /// anything else saved (devices, rider, helpers) needs a restart, which is offered.
    /// </summary>
    void OpenSettings(SetupPage page)
    {
        if (_setupOpen) return;
        _setupOpen = true;
        try
        {
            var result = SetupForm.RunSettings(_cfg, page);
            if (!result.Saved) return;
            _engine.ApplyGearTable();
            if (!result.RestartNeeded) return;
            if (MessageBox.Show("Restart Trainer Bridge now so the new settings take effect?", "Trainer Bridge",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Log.Info("restarting after setup");
            System.Diagnostics.Process.Start(Environment.ProcessPath!, "run --wait")?.Dispose();
            ExitThread();
        }
        finally { _setupOpen = false; }
    }

    /// <summary>No ride is on: MyWhoosh is not running and not connected (an update restarts the bridge, which lets go of the trainer).</summary>
    bool Quiet() => !_platform.MyWhoosh.IsRunning && !_engine.AppConnected;

    async Task UpdateTick()
    {
        if (_installing) return;
        if (DateTime.UtcNow >= _nextCheckUtc)
        {
            _nextCheckUtc = DateTime.UtcNow.AddHours(6);
            try { await _updater.CheckAsync(CancellationToken.None); }
            catch (Exception ex) { Log.Info($"update: no answer from GitHub ({ex.Message})"); }
            ShowAvailable();
        }
        if (_updater.Available is { } r && r.Version != _failed && _cfg.InstallUpdates && Updater.CanInstall && Quiet())
            await Install(r, asked: false);
    }

    /// <summary>The menu item for the new version, and a note once per version.</summary>
    void ShowAvailable()
    {
        if (_updater.Available is not { } r) { _updateItem.Visible = false; return; }
        string v = r.Version.ToString(3);
        _updateItem.Text = Updater.CanInstall ? $"Install update {v}" : $"Update {v} on GitHub…";
        _updateItem.Visible = true;
        if (_announced == r.Version) return;
        _announced = r.Version;
        _tray.ShowBalloonTip(8000, $"Trainer Bridge {v} is out",
            Updater.CanInstall && _cfg.InstallUpdates ? "It installs by itself when no ride is on." : "Right-click the icon to get it.", ToolTipIcon.Info);
    }

    async void InstallNow()
    {
        if (_updater.Available is not { } r || _installing) return;
        if (!Updater.CanInstall)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(r.Page) { UseShellExecute = true })?.Dispose();
            return;
        }
        if (!Quiet())
        {
            MessageBox.Show("Close MyWhoosh first: the update restarts Trainer Bridge, which lets go of the trainer for a moment.",
                "Trainer Bridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        await Install(r, asked: true);
    }

    async Task Install(Core.Updates.Release r, bool asked)
    {
        _installing = true;
        try
        {
            // asked again right before the restart: MyWhoosh may have started during the download
            var result = await _updater.InstallAsync(r, Quiet, CancellationToken.None);
            switch (result.Outcome)
            {
                case InstallOutcome.Restarting:
                    ExitThread();
                    return;
                case InstallOutcome.Later:
                    if (asked) MessageBox.Show("MyWhoosh started meanwhile: the update goes in once it is closed.", "Trainer Bridge",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                default:
                    _failed = r.Version;   // not again by itself (the menu item stays)
                    Log.Warn($"update: {r.Version} not installed: {result.Error}");
                    if (asked) MessageBox.Show($"The update could not be installed: {result.Error}", "Trainer Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
            }
        }
        finally { _installing = false; }
    }

    /// <summary>Started by an update: a note with the new version.</summary>
    public void ShowUpdated() =>
        _tray.ShowBalloonTip(6000, "Trainer Bridge updated", $"Now version {Program.Version}.", ToolTipIcon.Info);

    static void OpenLog()
    {
        if (Log.FilePath is { } f) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true });
    }

    /// <summary>Runs on the control port thread.</summary>
    public string HandleControl(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts.FirstOrDefault()?.ToLowerInvariant())
        {
            case "status": return _engine.Status();
            case "zwift":
                // the Zwift app pairs the left Click now (ClickUnlockBy Zwift), as it does before MyWhoosh when that is due
                return _engine.Zwift?.PairNow() ?? "ClickUnlockBy is not Zwift (or the Zwift app cannot be started here)";
            case "shutdown":
                _ui.Post(_ => ExitThread(), null);
                return "shutting down";
            case "gear": return _engine.Shift(parts.Length > 1 ? parts[1] : "");
            case "app": return _engine.Simulate(parts.Skip(1).ToArray());
            case "obc": return _engine.ObcTap(parts.Length > 1 ? parts[1] : "", parts.Length > 2 && int.TryParse(parts[2], out var ms) ? ms : 150);
            case "log": return string.Join("\n", Log.Tail(parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 40));
            case "junction":
                if (parts.Length < 2) return "tiles: " + _engine.Junctions.Describe();
                if (!Enum.TryParse<TurnDirection>(parts[1], ignoreCase: true, out var dir)) return "usage: junction [left|straight|right]";
                return _engine.Junctions.Choose(dir).Result;
            case "press":
                // act as a Click button (testing menus and junctions remotely): press +|b|a|y|z|up|down|left|right|minus [hold ms]
                if (parts.Length < 2) return "usage: press +|b|a|y|z|up|down|left|right|minus [ms]";
                return _engine.PressButton(parts[1], parts.Length > 2 && int.TryParse(parts[2], out var hold) ? hold : 120);
            case "menu":
                return _engine.Menus.Describe();
            case "click":
                // for mapping MyWhoosh menus remotely: a click in primary-screen pixels, only into MyWhoosh
                if (parts.Length < 3 || !int.TryParse(parts[1], out var cx) || !int.TryParse(parts[2], out var cy)) return "usage: click X Y";
                if (!_engine.Junctions.MyWhooshInFront) return $"not clicked: {_platform.Foreground.ProcessName} is in front";
                _platform.Pointer.Click(cx, cy);
                Log.Info($"control: click {cx},{cy}");
                return $"clicked {cx},{cy}";
            case "wheel":
                // wheel X Y NOTCHES [h]: mouse wheel into MyWhoosh (finding how its lists scroll)
                if (parts.Length < 4 || !int.TryParse(parts[1], out var wx) || !int.TryParse(parts[2], out var wy) || !int.TryParse(parts[3], out var wn))
                    return "usage: wheel X Y NOTCHES [h]";
                if (!_engine.Junctions.MyWhooshInFront) return $"not done: {_platform.Foreground.ProcessName} is in front";
                _platform.Pointer.Wheel(wx, wy, wn, parts.Length > 4 && parts[4] == "h");
                return $"wheel {wn} at {wx},{wy}{(parts.Length > 4 ? " horizontal" : "")}";
            case "drag":
                if (parts.Length < 5 || !int.TryParse(parts[1], out var x1) || !int.TryParse(parts[2], out var y1)
                    || !int.TryParse(parts[3], out var x2) || !int.TryParse(parts[4], out var y2)) return "usage: drag X1 Y1 X2 Y2";
                if (!_engine.Junctions.MyWhooshInFront) return $"not done: {_platform.Foreground.ProcessName} is in front";
                int dragMs = parts.Length > 5 && int.TryParse(parts[5], out var dm) ? dm : 300;
                _platform.Pointer.Drag(x1, y1, x2, y2, dragMs);
                return $"dragged {x1},{y1} -> {x2},{y2} in {dragMs} ms";
            case "probe":
                if (parts.Length < 3 || !int.TryParse(parts[1], out var px) || !int.TryParse(parts[2], out var py)) return "usage: probe X Y";
                var pixel = _platform.Screen.Capture(px, py, 1, 1, out _);
                return $"{px},{py}: #{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}, front {_platform.Foreground.ProcessName}";
            case "shot" when parts.Length > 1 && parts[1] == "hints":
                // shot hints [N] [ms]: the screen with the frame and the badges drawn in (N frames, ms apart: animations)
                return ShotHints(parts.Length > 2 && int.TryParse(parts[2], out var count) ? Math.Clamp(count, 1, 40) : 1,
                    parts.Length > 3 && int.TryParse(parts[3], out var every) ? Math.Clamp(every, 0, 1000) : 40);
            case "shot":
                try { return _platform.Screen.SaveJpeg(Path.Combine(BridgeConfig.DataDirectory, "logs", "shots"), "manual"); }
                catch (Exception ex) { return "screenshot failed: " + ex.Message; }
            default: return "commands: status | zwift | shutdown | gear up|down|N | app sim G|erg W|idle | obc 0xID [ms] | log [N] | shot | junction [left|straight|right] | click X Y | probe X Y | press +|b|a|y|z|up|down|left|right|minus [ms] | menu";
        }
    }

    /// <summary>The "shot hints" control command: captures with the hints drawn in, saved after the last one.</summary>
    string ShotHints(int count, int everyMs)
    {
        if (_hints is null) return "no hints";
        var frames = new List<(Bitmap Image, DateTime At)>();
        for (int i = 0; i < count; i++)
        {
            Bitmap? bmp = null;
            _ui.Send(_ => { try { bmp = _hints.Composite(); } catch (Exception ex) { Log.Warn($"shot hints: {ex.Message}"); } }, null);
            if (bmp is not null) frames.Add((bmp, DateTime.Now));
            if (i < count - 1 && everyMs > 0) Thread.Sleep(everyMs);
        }
        var dir = Path.Combine(BridgeConfig.DataDirectory, "logs", "shots");
        Directory.CreateDirectory(dir);
        var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ep = new System.Drawing.Imaging.EncoderParameters(1);
        ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        var paths = new List<string>();
        foreach (var (image, at) in frames)
        {
            var path = Path.Combine(dir, $"{at:yyyyMMdd-HHmmss.fff}-hints.jpg");
            image.Save(path, codec, ep);
            image.Dispose();
            paths.Add(path);
        }
        return string.Join("\n", paths);
    }

    protected override void ExitThreadCore()
    {
        Log.Info("exit requested");
        _visibility.Stop();
        _cinemaTimer.Stop();
        if (_sound.Restore() is > 0 and var back) Log.Info($"cinema mode: MyWhoosh's sound on again ({back})");
        _tray.Visible = false;
        _overlay?.Close();
        _badge?.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _visibility.Dispose(); _tick.Dispose(); _cinemaTimer.Dispose(); _updateTimer.Dispose(); _updater.Dispose(); _tray.Dispose();
            _overlay?.Dispose(); _badge?.Dispose(); _hints?.Dispose();
        }
        base.Dispose(disposing);
    }
}
