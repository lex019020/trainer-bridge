using System.Diagnostics;
using System.Reflection;
using System.Text;
using TrainerBridge.Core.DirCon;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Core;

/// <summary>
/// The bridge: MyWhoosh talks to a virtual FTMS trainer over DirCon; ERG targets go to the real trainer as they are,
/// in free ride the bridge turns MyWhoosh's grade, the rider's cadence and its own virtual gear into trainer commands.
/// Everything platform-specific (Bluetooth, mDNS, screen, mouse, keys) comes through <see cref="IPlatform"/>.
/// </summary>
public sealed class BridgeEngine : IAsyncDisposable
{
    readonly BridgeConfig _cfg;
    readonly IPlatform _platform;
    readonly ITrainerDevice _trainer;
    readonly IClickDevice _click;
    /// <summary>The left Click v2, only when LeftClickAddress is set: everything works with the right one alone.</summary>
    readonly IClickDevice? _left;
    readonly IPowerMeterDevice? _meter;
    /// <summary>Another power meter on the bike, for the ride CSV only (<see cref="BridgeConfig.SecondPowerMeterAddress"/>).</summary>
    readonly IPowerMeterDevice? _meter2;
    /// <summary>
    /// The cadence's own device (<see cref="BridgeConfig.CadenceAddress"/>): a power meter or a cadence sensor, the power
    /// meter above when it is the same one; else the power meter used for power, if any.
    /// </summary>
    readonly ICadenceDevice? _cadenceDevice;
    /// <summary>The cadence device is one of its own (not the power meter's connection): run and disposed here.</summary>
    readonly bool _cadenceOwn;
    readonly IMdnsAdvertiser _mdns;
    /// <summary>The ride's decisions: MyWhoosh's mode, the ride mode, gears, ERG (called under <see cref="_gate"/>).</summary>
    readonly RideController _ride;
    readonly CrankSynth _crank = new();
    readonly object _gate = new();
    readonly CancellationTokenSource _cts = new();
    readonly CancellationTokenSource _tickCts = new();
    readonly List<Task> _tasks = new();
    DirConServer? _dircon;
    ObcServer? _obc;

    /// <summary>The riders seen in MyWhoosh (weight, last gear) and the one riding now (null until read this session).</summary>
    readonly List<RiderState> _riders = [];
    /// <summary>The ride modes chosen while no rider is known (each rider has their own).</summary>
    readonly Dictionary<RideContext, RideMode> _modesNoRider = [];
    RiderState? _rider;
    string? _lastRider;
    /// <summary>"Name · 72 kg" in the gear window after a rider was read: shown once the ride shows, for a few seconds.</summary>
    (string Text, DateTime? Until)? _riderNotice;
    DateTime _noClientsSince = DateTime.UtcNow;
    int _clients;
    bool _everConnected;
    DateTime _clientsChangedUtc = DateTime.MinValue;
    /// <summary>The cadence sent to MyWhoosh (the meter's, else the trainer's, checked), taken each tick.</summary>
    double _cadence;
    byte[]? _lastCpWrite;
    DateTime _lastCpLog;
    /// <summary>The last Control Point reply, repeated each second as an indication.</summary>
    byte[]? _lastCpReply;
    /// <summary>B pressed in a ride: held long enough it is the switch (its gear or power step is taken back then).</summary>
    sealed class SwitchPress(RideController.Undo before)
    {
        /// <summary>The ride before the press (the gear by its ratio: the table may change within the hold).</summary>
        public readonly RideController.Undo Before = before;
        public readonly DateTime DownUtc = DateTime.UtcNow;
        /// <summary>Held past a press: its step was taken back, letting go now does nothing.</summary>
        public bool Released, Held;
    }
    /// <summary>B held this long is not a shift: its step is taken back, and the switch fires at the end of the hold.</summary>
    const int SwitchTakeBackMs = 400;
    SwitchPress? _switchPress;
    readonly DateTime _started = DateTime.UtcNow;
    /// <summary>When MyWhoosh was last seen running (looked at every 2 s when a device is held only with it, <see cref="MyWhooshAround"/>).</summary>
    DateTime _myWhooshSeenUtc = DateTime.MinValue, _myWhooshCheckedUtc;
    bool AsksForMyWhoosh => _left is not null || _meter is not null || _meter2 is not null || _cadenceDevice is not null;
    /// <summary>MyWhoosh is connected to the bridge, from any device, or ran on this computer within <paramref name="t"/>.</summary>
    bool MyWhooshAround(TimeSpan t) => AppConnected || DateTime.UtcNow - _myWhooshSeenUtc < t;
    /// <summary>When the bridge last had the Zwift app pair the left Click, and last saw the left Click not enabled.</summary>
    DateTime _leftZwiftUtc, _leftNotEnabledUtc;
    /// <summary>The left Click's unlock verdict last looked at (the tick notes when it turns NotEnabled).</summary>
    ClickUnlock _leftVerdict;

    /// <summary>A Click button is being held for an action, fired it, or was let go (for the hints' progress ring).</summary>
    public event Action<HoldProgress>? Hold;

    void RaiseHold(string letter, HoldStage stage, DateTime start, int ms, string what)
    {
        try { Hold?.Invoke(new HoldProgress(letter, stage, start, ms, what)); }
        catch (Exception ex) { Log.Warn($"hold: {ex.Message}"); }
    }

    static string Letter(ClickButtons b) => b == ClickButtons.Plus ? "+" : b.ToString();

    public BridgeEngine(BridgeConfig cfg, IPlatform platform)
    {
        _cfg = cfg;
        _platform = platform;
        _trainer = platform.CreateTrainer(cfg.TrainerAddress);
        _click = platform.CreateClick(cfg.ClickAddress, cfg.ClickKeepAlive, cfg.ClickKeepAliveSeconds);
        // the left puck stops sending presses about 50 s after connecting unless the Zwift app has enabled it: by default
        // (Auto) its frames tell whether it has, and only then does it go without its RESET
        if (!string.IsNullOrWhiteSpace(cfg.LeftClickAddress))
            _left = platform.CreateClick(cfg.LeftClickAddress, cfg.LeftClickKeepAlive, cfg.LeftClickKeepAliveSeconds, ClickSide.Left);
        // the official app's init GET after the handshake (off by default, its effect being measured live)
        foreach (var click in new[] { _click, _left })
            if (click is not null) click.SendInitGet = cfg.ClickSendInitGet;
        // the power meter for MyWhoosh's power, or only for the ride CSV (LogPowerMeter: the trainer's power still goes out)
        if (!string.IsNullOrWhiteSpace(cfg.PowerMeterAddress) && (cfg.PowerSource != PowerSource.Trainer || cfg.LogPowerMeter))
            _meter = platform.CreatePowerMeter(cfg.PowerMeterAddress);
        // one device is held once: the same address twice is a mistake in the config
        if (!string.IsNullOrWhiteSpace(cfg.SecondPowerMeterAddress))
        {
            if (_meter is not null && DeviceScan.SameAddress(cfg.SecondPowerMeterAddress, cfg.PowerMeterAddress))
                Log.Warn("SecondPowerMeterAddress is the power meter's own address: ignored");
            else _meter2 = platform.CreatePowerMeter(cfg.SecondPowerMeterAddress, "meter2");
        }
        // with no cadence device of its own the cadence is the power meter's only when its power is used too
        if (string.IsNullOrWhiteSpace(cfg.CadenceAddress)) _cadenceDevice = cfg.PowerSource != PowerSource.Trainer ? _meter : null;
        else if (_meter is not null && DeviceScan.SameAddress(cfg.CadenceAddress, cfg.PowerMeterAddress))
            _cadenceDevice = _meter;   // one connection to the meter for both
        else if (_meter2 is not null && DeviceScan.SameAddress(cfg.CadenceAddress, cfg.SecondPowerMeterAddress))
            _cadenceDevice = _meter2;
        else (_cadenceDevice, _cadenceOwn) = (platform.CreateCadenceSensor(cfg.CadenceAddress), true);
        // held only while MyWhoosh runs: most meters take one connection (the maker's app cannot calibrate a held one),
        // and a held one is slow to fall asleep; a few seconds more, for a restart of MyWhoosh
        foreach (var device in new[] { _meter, _meter2, _cadenceDevice })
            if (device is not null) device.ConnectWhen = () => MyWhooshAround(TimeSpan.FromSeconds(10));
        _mdns = platform.CreateMdns();
        Junctions = new JunctionChooser(platform.Screen, platform.Pointer, platform.Foreground);
        Menus = new MenuNavigator(platform.Screen, platform.Pointer, platform.Foreground, TapObc, () => _obc?.ClientCount > 0);
        // a press led somewhere the screen graph did not expect, or to an unknown screen: keep a screenshot of it
        Menus.Snapshot = tag => Log.Info($"screenshot {Path.GetFileName(platform.Screen.SaveJpeg(Path.Combine(BridgeConfig.DataDirectory, "logs", "shots"), tag))}");
        Watcher = new ScreenWatcher(Menus, Junctions);
        // called under _gate: its commands between ticks (a shift, the switch) go to the trainer at once
        _ride = new RideController(cfg, () => DateTime.UtcNow, () => new AppLink(_dircon?.ClientCount, _noClientsSince, _clientsChangedUtc),
            c => _trainer.SetDesired(c), SaveState);
        // A restart of the bridge keeps the gear (if within 2 h) and the ERG intensity of the workout (if within 30 min).
        if (BridgeState.Load() is { } saved)
        {
            _riders.AddRange(saved.Riders ?? []);
            _lastRider = saved.Rider;
            _leftZwiftUtc = saved.LeftZwiftUtc;
            _leftNotEnabledUtc = saved.LeftNotEnabledUtc;
            foreach (var (context, mode) in saved.Modes ?? []) _modesNoRider[context] = mode;
            _ride.Restore(saved);
        }
        // the ride modes chosen last: the rider who rode last (until MyWhoosh shows who rides now)
        _ride.Modes = (_lastRider is null ? null : RiderText.Find(_riders, _lastRider))?.Modes ?? _modesNoRider;
        // the rider's name and weight in MyWhoosh (home screen, pause menu): the physics' mass and the rider's own gear
        if (cfg.ReadRider && platform.Text is { } text)
        {
            var riders = new RiderWatch(text);
            riders.Seen += RiderSeen;
            Watcher.Changed += riders.OnScreen;
        }
        _click.KeepAwakeWhen = () => AppConnected;
        // how the left Click gets enabled: the external helper (when there is one), or the Zwift app before MyWhoosh
        string? helper = cfg.ClickUnlockBy == ClickUnlockMethod.Helper ? cfg.ClickUnlockHelper : null;
        _click.UnlockHelper = helper;
        IAppLauncher myWhoosh = platform.MyWhoosh;
        if (cfg.ClickUnlockBy == ClickUnlockMethod.Zwift && _left is not null)
        {
            if (platform.Zwift is { } zwift)
                myWhoosh = Zwift = new ZwiftFirst(platform.MyWhoosh, zwift, cfg.LeftClickAddress, TimeSpan.FromHours(cfg.ZwiftUnlockHours),
                    () => _leftZwiftUtc, () => _leftNotEnabledUtc, t => { lock (_gate) { _leftZwiftUtc = t; SaveState(); } });
            else Log.Warn("ClickUnlockBy Zwift: the Zwift app cannot be started on this computer");
            // the right one too, until the Zwift app has connected the left (it took 13 s instead of 1 with the bridge
            // connecting the right one in the same second)
            if (Zwift is not null) _click.ConnectWhen = () => Zwift is not { AwaitsLeft: true };
        }
        if (cfg.LaunchOffer)
        {
            Launch = new LaunchOffer(myWhoosh, cfg.MenuHoldMs);
            // the ring around the offer's Y badge fills while Y is held (2026-12-04: it did not move)
            Launch.Holding += (stage, down) => RaiseHold("Y", stage, down, cfg.MenuHoldMs, "start MyWhoosh");
        }
        _click.Pressed += OnClick;
        _click.Released += OnClickReleased;
        _trainer.ReadyChanged += r => Log.Info($"trainer {(r ? "connected" : "disconnected")}");
        _click.ReadyChanged += r => Log.Info($"click {(r ? "connected" : "asleep/disconnected")}");
        if (_left is not null)
        {
            // kept going (its RESET before the lock) while MyWhoosh runs, its menus before it connects to the bridge
            // included; let go 2 min after MyWhoosh is gone so that it can sleep (connected, it never does: two days of
            // that took its battery from about 80 % to 43 %)
            _left.KeepAwakeWhen = () => MyWhooshAround(TimeSpan.FromSeconds(5));
            // and left to the Zwift app while that pairs it (one app at a time)
            _left.ConnectWhen = () => Zwift is not { Busy: true } && MyWhooshAround(TimeSpan.FromMinutes(2));
            _left.UnlockHelper = helper;
            // the bridge's own Zwift step paired it lately (within ZwiftUnlockHours, as for the next step) and it was not
            // seen not enabled since: a connection with no challenge at all (a reconnect without a reboot, as right after
            // the Zwift app) is enabled and needs no RESET, nor does the right one then (2026-12-06: one RESET each, needless)
            if (Zwift is not null)
            {
                var trust = TimeSpan.FromHours(cfg.ZwiftUnlockHours);
                _left.VouchedWhen = () => _leftZwiftUtc > _leftNotEnabledUtc && DateTime.UtcNow - _leftZwiftUtc < trust;
            }
            // with the left puck connected and enabled (so not rebooted by its own keep-alive) the right one does not
            // sleep: it needs no RESET then (tried live: idle 136 s, 70 s past its usual sleep)
            if (cfg.LeftClickKeepAlive != ClickKeepAlive.Reset)
            {
                _click.RestWhen = () => _left is { IsConnected: true, Unlock: ClickUnlock.Enabled };
                _click.ResetWaitsWhen = up => _left is { } l && LeftUnlockCheck.RightWaits(up, l.IsConnected, l.Unlock);
            }
            _left.Pressed += OnLeftClick;
            _left.Released += OnLeftClickReleased;
            _left.ReadyChanged += r => Log.Info($"left click {(r ? "connected" : "asleep/disconnected")}");
        }
    }

    string? _portError;
    /// <summary>Why MyWhoosh cannot find the bridge: its port is taken, or mDNS is not registered (yet: that clears by itself).</summary>
    public string? StartError => _portError ?? _mdns.Problem;

    /// <summary>
    /// The left Click is set up (it connected at least once; it stays so through its RESETs and naps): its "−" steps
    /// down, the right B only switches ERG / SIM, and the hints show its arrows.
    /// </summary>
    public bool LeftInUse => _left is { IsReady: true };

    PuckLink RightLink => string.IsNullOrWhiteSpace(_cfg.ClickAddress) ? default : new(true, _click.IsConnected, _click.IsAvailable);
    PuckLink LeftLink => _left is null ? default : new(true, _left.IsConnected, _left.IsAvailable);

    /// <summary>"Left Click reconnecting…" and the like, while a puck comes back from its RESET (for the menu hints).</summary>
    public IReadOnlyList<string> ClickNotices() => Core.ClickNotices.Reconnecting(RightLink, LeftLink);
    /// <summary>The mode the next workout starts in, ERG or FLAT: the switch the hints show before a workout (B held flips it).</summary>
    public RideMode WorkoutStart { get { lock (_gate) return _ride.WorkoutStart; } }
    public bool AppConnected => _dircon?.ClientCount > 0;
    /// <summary>MyWhoosh junction tiles: find them, click one (also used by the badges and the control port).</summary>
    public JunctionChooser Junctions { get; }
    /// <summary>MyWhoosh menus with the Click buttons.</summary>
    public MenuNavigator Menus { get; }
    /// <summary>The offer to start MyWhoosh from a woken Click (null when turned off).</summary>
    public LaunchOffer? Launch { get; }
    /// <summary>The Zwift app started before MyWhoosh to enable the left Click (null unless ClickUnlockBy is Zwift).</summary>
    public ZwiftFirst? Zwift { get; }
    AutoConnect? _autoConnect;
    /// <summary>Looks at the screen while MyWhoosh is in front: menu screen, junction tiles (for the hints and the buttons).</summary>
    public ScreenWatcher Watcher { get; }

    /// <summary>A short press of an OpenBikeControl button (menu screens where MyWhoosh shows its own focus).</summary>
    void TapObc(byte id)
    {
        if (_obc is null) return;
        _obc.Button(id, true);
        Thread.Sleep(120);
        _obc.Button(id, false);
    }

    /// <summary>Version of the running app (the entry assembly), for the status text.</summary>
    static string Version =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public bool Start()
    {
        try
        {
            _dircon = new DirConServer(BuildServices(), _cfg.DirConPort) { ReplyInWriteResponse = _cfg.ReplyInWriteResponse };
            _dircon.ClientsChanged += n =>
            {
                Log.Info($"MyWhoosh connections: {n}");
                bool fresh;
                lock (_gate)
                {
                    // a new MyWhoosh session: the first connection after none for a while (pairing a tile makes
                    // MyWhoosh reconnect at once: that is the same session)
                    fresh = n == 1 && _clients == 0 && (!_everConnected || DateTime.UtcNow - _noClientsSince > TimeSpan.FromSeconds(30));
                    if (n > 0) _everConnected = true;
                    if (n == 0 && _clients > 0) _noClientsSince = DateTime.UtcNow;
                    _clients = n;
                    _clientsChangedUtc = DateTime.UtcNow;
                }
                if (fresh) _autoConnect?.NewSession();
            };
            _dircon.Start();
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            _portError = $"Port {_cfg.DirConPort} is busy (BikeControl?)";
            Log.Error($"dircon: cannot listen on {_cfg.DirConPort}", ex);
            return false;
        }
        _mdns.Start(_cfg.DeviceName, _dircon.Port, _cfg.SerialNumber);   // not yet: it keeps trying, StartError says why
        if (_cfg.ObcEnabled)
        {
            try
            {
                _obc = new ObcServer(_cfg.ObcPort) { Battery = () => _click.BatteryPercent };
                _obc.Start();
                _mdns.StartService(_cfg.DeviceName, "_openbikecontrol._tcp", _obc.Port,
                    "version=1", "id=4242", $"name={_cfg.DeviceName}", $"service-uuids={ObcServer.ServiceUuid}",
                    "manufacturer=OpenBikeControl", "model=Trainer Bridge");
            }
            catch (System.Net.Sockets.SocketException ex) { Log.Error($"obc: cannot listen on {_cfg.ObcPort}", ex); _obc = null; }
        }
        var ct = _cts.Token;
        _tasks.Add(Task.Run(() => _trainer.RunAsync(ct)));
        _tasks.Add(Task.Run(() => _trainer.CommandLoopAsync(ct)));
        _tasks.Add(Task.Run(() => _click.RunAsync(ct)));
        if (_left is not null) _tasks.Add(Task.Run(() => _left.RunAsync(ct)));
        if (_meter is not null) _tasks.Add(Task.Run(() => _meter.RunAsync(ct)));
        if (_meter2 is not null) _tasks.Add(Task.Run(() => _meter2.RunAsync(ct)));
        if (_cadenceOwn) _tasks.Add(Task.Run(() => _cadenceDevice!.RunAsync(ct)));
        if (_cfg.MenuNavigation || _cfg.AutoConnect || (_cfg.JunctionClicks && _cfg.JunctionHints)) _tasks.Add(Task.Run(() => Watcher.RunAsync(ct)));
        if (_cfg.AutoConnect || _cfg.MenuNavigation)
        {
            // holding A on the device screen runs it; with AutoConnect it also runs by itself
            var auto = _autoConnect = new AutoConnect(Menus, Watcher, () => _obc is null || _obc.ClientCount > 0, _cfg.AutoConnectTiles,
                automatic: _cfg.AutoConnect, bridgeChanged: () => { lock (_gate) return _clientsChangedUtc; },
                bridgeInUse: () => _dircon?.ClientCount > 0, obcAutomatic: _cfg.AutoObc,
                dropBridge: () => _dircon?.CloseClients() ?? 0, bridgeTiles: _cfg.AutoBridgeTiles);
            Menus.CommandRequested += cmd => { if (cmd == MenuScreens.AutoSetup) auto.RunNow(); };
            // hold B (then A) at the end of a ride: End Ride, Upload, the rewards, on to the home screen
            var finisher = new RideFinisher(Menus, Watcher);
            Menus.CommandRequested += cmd => { if (cmd == MenuScreens.SaveAndExit) finisher.RunNow(); };
            _tasks.Add(Task.Run(() => finisher.RunAsync(ct)));
            // hold Z (then A) on the login and the device screen at the start: on to a power button
            var closer = new MyWhooshCloser(Menus, Watcher);
            Menus.CommandRequested += cmd => { if (cmd == MenuScreens.CloseMyWhoosh) closer.RunNow(); };
            _tasks.Add(Task.Run(() => closer.RunAsync(ct)));
            _tasks.Add(Task.Run(() => auto.RunAsync(ct)));
        }
        _tasks.Add(Task.Run(() => TickLoopAsync(_tickCts.Token)));
        return true;
    }

    // ------------------------------------------------------------------ virtual device

    IReadOnlyList<VirtualService> BuildServices()
    {
        // Machine: average speed, cadence, power measurement (MyWhoosh shows 0 W without bit 14).
        // Targets: resistance, power, indoor bike simulation.
        var feature = Ftms.Feature(0x00004003, 0x0000200C);
        var ftms = new VirtualService(Uuids.FtmsService,
            new VirtualCharacteristic(Uuids.FtmsFeature, DirConProps.Read) { OnRead = () => feature },
            new VirtualCharacteristic(Uuids.IndoorBikeData, DirConProps.Notify) { Quiet = true, OnSubscribed = BikeDataFrame },
            new VirtualCharacteristic(Uuids.TrainingStatus, DirConProps.Read) { OnRead = () => [0x00, 0x01] },
            new VirtualCharacteristic(Uuids.SupportedResistanceRange, DirConProps.Read) { OnRead = () => Ftms.Range(0, 100, 1) },
            new VirtualCharacteristic(Uuids.SupportedPowerRange, DirConProps.Read) { OnRead = () => Ftms.Range(0, (short)_cfg.MaxPowerW, 1) },
            // the reply also as an indication, to every client and again each second (MyWhoosh does not subscribe, yet
            // sends ERG targets only once it has seen control granted; qdomyos-zwift does the same)
            new VirtualCharacteristic(Uuids.FtmsControlPoint, DirConProps.Write | DirConProps.Indicate)
                { OnWrite = OnControlPoint, NotifyAlways = true, Quiet = true },
            new VirtualCharacteristic(Uuids.FitnessMachineStatus, DirConProps.Notify) { Quiet = true });
        var power = new VirtualService(Uuids.CyclingPowerService,
            new VirtualCharacteristic(Uuids.CyclingPowerMeasurement, DirConProps.Notify) { Quiet = true, OnSubscribed = PowerFrame },
            new VirtualCharacteristic(Uuids.CyclingPowerFeature, DirConProps.Read) { OnRead = () => [0x08, 0x00, 0x00, 0x00] }, // crank revolution data
            new VirtualCharacteristic(Uuids.SensorLocation, DirConProps.Read) { OnRead = () => [0x0D] });
        return [ftms, power];
    }

    WriteResult OnControlPoint(byte[] data)
    {
        if (data.Length == 0) return new WriteResult(DirConRc.WriteFailed);
        LogAppCommand(data);
        FtmsResult result;
        byte[]? status;
        lock (_gate) (result, status) = _ride.Command(data);
        if (status is { } st && _dircon is { } dc)
            _ = Task.Delay(50).ContinueWith(_ => dc.Notify(Uuids.FitnessMachineStatus, st), TaskScheduler.Default);
        var reply = Ftms.Response(data[0], result);
        _lastCpReply = reply;
        return new WriteResult(DirConRc.Success, reply);
    }

    void LogAppCommand(byte[] data)
    {
        // MyWhoosh repeats the simulation about once a second; log changes and a reminder every 30 s.
        bool same = _lastCpWrite is not null && data.AsSpan().SequenceEqual(_lastCpWrite);
        bool periodic = data[0] is (byte)FtmsOp.SetIndoorBikeSimulation or (byte)FtmsOp.SetTargetPower;
        if (same && periodic && DateTime.UtcNow - _lastCpLog < TimeSpan.FromSeconds(30)) return;
        _lastCpWrite = data;
        _lastCpLog = DateTime.UtcNow;
        Log.Info($"MyWhoosh -> {Ftms.Describe(data)}{(same ? " (repeated)" : "")}");
    }

    static readonly (ClickButtons Button, string Name)[] LetterButtons = [(ClickButtons.A, "A"), (ClickButtons.Y, "Y"), (ClickButtons.Z, "Z")];

    /// <summary>A letter press waiting for the junction check; Released/FallbackDown are guarded by _letterLock.</summary>
    sealed class LetterPress { public bool Released, FallbackDown, HoldShown; public readonly DateTime DownUtc = DateTime.UtcNow; }
    /// <summary>Letter buttons whose press went to the menu (their release must not reach the fallback).</summary>
    readonly HashSet<string> _menuLetters = [];
    readonly object _letterLock = new();
    readonly Dictionary<string, LetterPress> _letterPresses = [];

    /// <summary>
    /// Letter buttons: at a junction (MyWhoosh shows direction tiles) they click the tile for their direction;
    /// otherwise they go to MyWhoosh as OpenBikeControl buttons and/or keys, held as long as on the Click.
    /// </summary>
    void LetterButtonsChanged(ClickButtons buttons, bool down)
    {
        foreach (var (button, name) in LetterButtons)
        {
            if (!buttons.HasFlag(button)) continue;
            if (down) LetterDown(name); else LetterUp(name);
        }
    }

    /// <summary>
    /// The junction direction of a letter button or of the left puck's ←, ↑ and → (built in, config can override). With
    /// the left Click in use only its arrows pick a tile, as its arrows move the frame in menus (the hints show arrows):
    /// the letters keep their ride actions there (Z and A steer, Y held opens the pause menu).
    /// </summary>
    string? JunctionOf(string name) =>
        LeftInUse && !LeftClick.IsArrow(name) ? null
        : _cfg.ClickJunction.TryGetValue(name, out var d) ? d : LeftClick.DefaultJunction(name);
    string? ObcOf(string name) => _cfg.ClickObcButtons.TryGetValue(name, out var o) ? o : LeftClick.DefaultObc(name);

    void LetterDown(string name)
    {
        if (!(_cfg.JunctionClicks && JunctionOf(name) is { } dirText
              && Enum.TryParse<TurnDirection>(dirText, ignoreCase: true, out var dir)))
        {
            if (_cfg.ScreenshotOnLetterButtons) _ = Task.Run(() => Shot(name));
            // Y held opens the pause menu here too: it did only after a junction check, so not with JunctionClicks off
            // or no Y in ClickJunction (review 2026-12-04). Kept as a press so that its release ends the hold.
            if (name == "Y" && _cfg.MenuNavigation)
            {
                var held = new LetterPress { FallbackDown = true };
                lock (_letterLock)
                {
                    _letterPresses[name] = held;
                    LetterFallback(name, down: true);
                }
                _ = Task.Run(() => OpenMenuIfHeld(held));
                return;
            }
            LetterFallback(name, down: true);
            return;
        }
        // Screen capture and the click take a moment: off the Bluetooth thread.
        var press = new LetterPress();
        lock (_letterLock) _letterPresses[name] = press;
        _ = Task.Run(() =>
        {
            bool shown;
            try
            {
                if (_cfg.ScreenshotOnLetterButtons) Shot(name);
                (shown, var result) = Junctions.Choose(dir);
                if (shown)
                {
                    Log.Info($"click {name} down: junction {result}");
                    if (_cfg.ScreenshotOnLetterButtons) Shot(name + "-after");
                    return;
                }
            }
            catch (Exception ex) { Log.Warn($"click {name}: junction check failed: {ex.Message}"); }
            lock (_letterLock)
            {
                press.FallbackDown = true;
                LetterFallback(name, down: true);
                if (press.Released) { LetterFallback(name, down: false); press.FallbackDown = false; }
            }
            if (name == "Y" && _cfg.MenuNavigation) OpenMenuIfHeld(press);
        });
    }

    /// <summary>Y held in a ride (no junction): opens MyWhoosh's pause menu.</summary>
    void OpenMenuIfHeld(LetterPress press)
    {
        lock (_letterLock)
        {
            if (press.Released) return;
            press.HoldShown = true;
        }
        RaiseHold("Y", HoldStage.Started, press.DownUtc, _cfg.MenuLongPressMs, "pause menu");
        var wait = press.DownUtc + TimeSpan.FromMilliseconds(_cfg.MenuLongPressMs) - DateTime.UtcNow;
        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        lock (_letterLock)
        {
            if (press.Released) return;
            press.HoldShown = false;
        }
        bool opened = Menus.OpenRideMenu();
        RaiseHold("Y", opened ? HoldStage.Fired : HoldStage.Released, press.DownUtc, _cfg.MenuLongPressMs, "pause menu");
        Log.Info(opened ? "click Y held: MyWhoosh menu opened" : "click Y held: not riding, nothing to open");
    }

    /// <summary>
    /// A menu button that may be held: the short action (if any) runs on release, the hold action once held long enough.
    /// </summary>
    /// <param name="startSwitch">The hold switches the mode the next workout starts in (B before a workout), not a menu action.</param>
    sealed class MenuPress(MenuKey? shortKey, MenuKey holdKey, bool startSwitch = false)
    {
        public readonly MenuKey? Short = shortKey;
        public readonly MenuKey Hold = holdKey;
        public readonly bool StartSwitch = startSwitch;
        public readonly DateTime DownUtc = DateTime.UtcNow;
        public bool Released, HoldFired;
        /// <summary>What the hold does, for the hints' ring.</summary>
        public string What => StartSwitch ? "workout start mode" : Hold.ToString();
    }
    readonly Dictionary<ClickButtons, MenuPress> _menuPresses = [];
    /// <summary>Menu actions run one after another, in the order of the presses.</summary>
    readonly SemaphoreSlim _menuQueue = new(1, 1);

    /// <param name="heldOn">For a hold: the screen it was offered on (not done if another one shows when it fires).</param>
    void RunMenu(ClickButtons b, MenuKey key, string how = "", string who = "click", MenuScreen? heldOn = null)
    {
        _ = Task.Run(async () =>
        {
            await _menuQueue.WaitAsync();
            try
            {
                var sw = Stopwatch.StartNew();
                string result = Menus.Handle(key, heldOn);
                Log.Info($"{who} {b}{how}: menu {Watcher.State.Menu?.Screen.Name}: {result} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex) { Log.Warn($"click {b}: menu: {ex.Message}"); }
            finally { _menuQueue.Release(); }
        });
    }

    /// <summary>
    /// In a MyWhoosh menu: Y/Z/A/B move the frame up/left/right/down, "+" presses the selected item (on release),
    /// holding "+" goes back, holding Y presses the screen's main button (then Y moves up on release). With the left
    /// Click in use its arrows move the frame: the letters then only do their holds ("+" stays as it is). Before a
    /// workout (<see cref="ScreenState.WorkoutAhead"/>) holding B switches the mode it starts in, ERG or FLAT.
    /// Runs off the Bluetooth thread. False when no menu is on the screen.
    /// </summary>
    bool MenuButtons(ClickButtons pressed)
    {
        if (!_cfg.MenuNavigation || Watcher.State is not { InMenu: true, Fresh: true } st) return false;
        var screen = st.Menu!.Screen;
        bool leftInUse = LeftInUse;
        // a held letter asked first (Z held: close MyWhoosh?): the letters answer it, the left Click or not
        bool confirming = Menus.AwaitsConfirm;
        bool any = false;
        foreach (var b in new[] { ClickButtons.Y, ClickButtons.Z, ClickButtons.A, ClickButtons.B, ClickButtons.Plus })
        {
            if (!pressed.HasFlag(b)) continue;
            any = true;
            if (b is ClickButtons.A or ClickButtons.Z or ClickButtons.Y) lock (_letterLock) _menuLetters.Add(b.ToString());
            var holdKey = b switch { ClickButtons.Y => MenuKey.Main, ClickButtons.Z => MenuKey.HoldZ, ClickButtons.A => MenuKey.HoldA, _ => MenuKey.HoldB };
            var move = LeftClick.RightLetterMove(b, leftInUse, confirming);
            // before a workout B held switches the mode it starts in (where the screen has no hold of its own for B)
            bool startSwitch = b == ClickButtons.B && _cfg.RideSwitch && st.WorkoutAhead && screen.Hold(MenuKey.HoldB) is null;
            // a letter that also has a hold action on this screen moves the frame on release instead of on press
            MenuPress? hold = b == ClickButtons.Plus ? new MenuPress(MenuKey.Activate, MenuKey.Back)
                : screen.Hold(holdKey) is not null || startSwitch ? new MenuPress(move, holdKey, startSwitch) : null;
            if (hold is null)
            {
                if (move is { } m) RunMenu(b, m);
                else Log.Info($"click {b}: menu {screen.Name}: nothing (the left Click's arrows move the frame)");
                continue;
            }
            lock (_letterLock) _menuPresses[b] = hold;
            RaiseHold(Letter(b), HoldStage.Started, hold.DownUtc, _cfg.MenuHoldMs, hold.What);
            _ = Task.Run(async () =>
            {
                await Task.Delay(_cfg.MenuHoldMs);
                lock (_letterLock)
                {
                    if (hold.Released) return;
                    hold.HoldFired = true;
                }
                RaiseHold(Letter(b), HoldStage.Fired, hold.DownUtc, _cfg.MenuHoldMs, hold.What);
                if (hold.StartSwitch) SwitchWorkoutStart(screen);
                else RunMenu(b, hold.Hold, " held", heldOn: screen);
            });
        }
        return any;
    }

    /// <summary>
    /// B held before a workout: the other mode for the next workout to start in (the hints show it on their switch).
    /// Not when another screen shows by now than the one it was held on, or no workout is ahead any more.
    /// </summary>
    void SwitchWorkoutStart(MenuScreen heldOn)
    {
        var st = Watcher.State;
        if (st.Menu?.Screen.Name != heldOn.Name || !st.WorkoutAhead)
        {
            Log.Info($"click B held: menu {heldOn.Name}: no workout ahead any more, the start mode stays");
            return;
        }
        lock (_gate) _ride.NextWorkoutStart($"click B held on {heldOn.Name}");
        WorkoutStartChanged?.Invoke();
    }

    /// <summary>The mode the next workout starts in was switched (the hints draw their switch again).</summary>
    public event Action? WorkoutStartChanged;

    /// <summary>Release of a menu button that may be held: a short press does its short action now.</summary>
    ClickButtons MenuReleased(ClickButtons released)
    {
        foreach (var b in new[] { ClickButtons.Plus, ClickButtons.Y, ClickButtons.Z, ClickButtons.A, ClickButtons.B })
        {
            MenuPress? p;
            lock (_letterLock)
            {
                if (!released.HasFlag(b) || !_menuPresses.Remove(b, out p)) continue;
                p.Released = true;
            }
            if (!p.HoldFired)
            {
                RaiseHold(Letter(b), HoldStage.Released, p.DownUtc, _cfg.MenuHoldMs, p.What);
                if (p.Short is { } k) RunMenu(b, k);
            }
            released &= ~b;
        }
        return released;
    }

    void LetterUp(string name)
    {
        lock (_letterLock)
        {
            if (_letterPresses.Remove(name, out var press))
            {
                press.Released = true;
                if (press.FallbackDown) LetterFallback(name, down: false);
                if (press.HoldShown) RaiseHold(name, HoldStage.Released, press.DownUtc, _cfg.MenuLongPressMs, "pause menu");
                return;
            }
        }
        LetterFallback(name, down: false);
    }

    /// <summary>The letter button as an OpenBikeControl button and/or key (when it is not choosing a junction).</summary>
    void LetterFallback(string name, bool down)
    {
        var done = new List<string>();
        if (ObcOf(name) is { } obc && TryParseByte(obc, out byte id))
        {
            _obc?.Button(id, down);
            done.Add($"obc 0x{id:X2} {(down ? "pressed" : "released")} -> {_obc?.ClientCount ?? 0} app(s)");
        }
        if (_cfg.ClickKeys.TryGetValue(name, out var key) && !string.IsNullOrWhiteSpace(key))
            done.Add(down ? _platform.Keyboard.Down(key) : _platform.Keyboard.Up(key));
        Log.Info($"click {name} {(down ? "down" : "up")}: {(done.Count > 0 ? string.Join("; ", done) : "nothing assigned")}");
    }

    void Shot(string tag)
    {
        try { Log.Info($"screenshot {Path.GetFileName(_platform.Screen.SaveJpeg(Path.Combine(BridgeConfig.DataDirectory, "logs", "shots"), tag))}"); }
        catch (Exception ex) { Log.Warn($"screenshot: {ex.Message}"); }
    }

    static bool TryParseByte(string s, out byte b) =>
        s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out b)
            : byte.TryParse(s, out b);

    /// <summary>Left puck buttons whose press went to a menu (their release does nothing more).</summary>
    ClickButtons _leftInMenu;

    /// <summary>
    /// A press on the left Click v2: in a MyWhoosh menu the arrows move the frame and "−" goes back; in a ride ← and →
    /// steer, at a junction ←, ↑ and → pick the tile that way, "−" is a step down like B. See <see cref="LeftClick"/>.
    /// </summary>
    void OnLeftClick(ClickButtons pressed)
    {
        bool inMenu = _cfg.MenuNavigation && Watcher.State is { InMenu: true, Fresh: true };
        foreach (var b in LeftClick.Buttons)
        {
            if (!pressed.HasFlag(b)) continue;
            var action = LeftClick.For(b, inMenu);
            switch (action)
            {
                case LeftAction.MenuUp or LeftAction.MenuDown or LeftAction.MenuLeft or LeftAction.MenuRight or LeftAction.MenuBack:
                    lock (_letterLock) _leftInMenu |= b;
                    // a held letter asks first (close MyWhoosh?): the left's buttons cancel, only the right's A confirms
                    RunMenu(b, LeftClick.MenuKeyOf(action, Menus.AwaitsConfirm)!.Value, who: "left click");
                    break;
                case LeftAction.SteerLeft or LeftAction.SteerRight or LeftAction.Straight:
                    LetterDown(LeftClick.SteerName(action)!);
                    break;
                case LeftAction.GearDown:
                    Log.Info("left click −: a step down");
                    OnClick(ClickButtons.B, canHold: false, bSteps: true);
                    StartRepeat(ClickButtons.B, "left click −");   // held: keeps stepping down
                    break;
                default:
                    Log.Info($"left click {b}: nothing assigned");
                    break;
            }
        }
    }

    void OnLeftClickReleased(ClickButtons released)
    {
        if (released.HasFlag(ClickButtons.Minus)) StopRepeat(ClickButtons.B);
        foreach (var b in LeftClick.Buttons)
        {
            if (!released.HasFlag(b)) continue;
            bool wasMenu;
            lock (_letterLock)
            {
                wasMenu = _leftInMenu.HasFlag(b);
                _leftInMenu &= ~b;
            }
            if (wasMenu) continue;
            if (LeftClick.SteerName(LeftClick.For(b, inMenu: false)) is { } name) LetterUp(name);
        }
    }

    void OnClickReleased(ClickButtons released)
    {
        if (released.HasFlag(ClickButtons.Plus)) StopRepeat(ClickButtons.Plus);
        if (Launch is not null) released &= ~Launch.Released(released);
        if (released == ClickButtons.None) return;
        released = MenuReleased(released);
        if (released.HasFlag(ClickButtons.B))
            lock (_gate)
                if (_switchPress is { } held)
                {
                    held.Released = true;
                    _switchPress = null;
                    RaiseHold("B", HoldStage.Released, held.DownUtc, _cfg.RideSwitchHoldMs, "ERG / SIM");
                    if (held.Held)
                        Log.Info($"click B: let go after {(DateTime.UtcNow - held.DownUtc).TotalSeconds:0.0} s of {_cfg.RideSwitchHoldMs / 1000.0:0.#}: no switch");
                }
        lock (_letterLock)
            foreach (var (button, name) in LetterButtons)
                if (released.HasFlag(button) && _menuLetters.Remove(name)) released &= ~button;
        LetterButtonsChanged(released, down: false);
    }

    /// <summary>
    /// A Click press. In a ride "+" / B shift (or change the ERG intensity, or the own ERG power) at once; B held is
    /// the ERG/SIM switch (<paramref name="canHold"/>: false for presses from the control port, which never release).
    /// </summary>
    void OnClick(ClickButtons pressed) => OnClick(pressed, canHold: true);

    /// <param name="bSteps">B is a step down: the left Click's "−" and the control port; null: unless the left Click is in use.</param>
    void OnClick(ClickButtons pressed, bool canHold, bool? bSteps = null)
    {
        // MyWhoosh is not running: the offer to start it takes the right Click's buttons. Not presses that are never let
        // go of here (the tray's and the control port's shifts, the left Click's "−", whose release goes elsewhere):
        // the offer kept them as its own, and ate the next real release of that button, so a B tapped later in a ride
        // became a hold that switched SIM to FLAT (review 2026-12-04)
        if (canHold && Launch?.Pressed(pressed) == true) return;
        if (MenuButtons(pressed)) return;
        LetterButtonsChanged(pressed, down: true);
        pressed &= ClickButtons.Plus | ClickButtons.B;
        if (pressed == ClickButtons.None) return;
        lock (_gate)
        {
            var before = _ride.Press();
            if (canHold && _cfg.RideSwitch && pressed.HasFlag(ClickButtons.B))
            {
                var press = new SwitchPress(before);
                _switchPress = press;
                int holdMs = _cfg.RideSwitchHoldMs;
                RaiseHold("B", HoldStage.Started, press.DownUtc, holdMs, "ERG / SIM");
                _ = Task.Run(async () =>
                {
                    // held longer than a press: it is the switch, not a shift, so its step is taken back at once
                    await Task.Delay(SwitchTakeBackMs);
                    lock (_gate)
                    {
                        if (press.Released || _switchPress != press) return;
                        _ride.TakeBack(press.Before);   // unless something was pressed since
                        press.Held = true;
                    }
                    await Task.Delay(Math.Max(0, holdMs - SwitchTakeBackMs));
                    lock (_gate)
                    {
                        if (press.Released || _switchPress != press) return;
                        _switchPress = null;
                        if (_dircon?.ClientCount is null or 0)
                        {
                            RaiseHold("B", HoldStage.Released, press.DownUtc, holdMs, "ERG / SIM");
                            Log.Info("click B held: MyWhoosh is not connected, nothing to switch");
                            return;
                        }
                        RaiseHold("B", HoldStage.Fired, press.DownUtc, holdMs, "ERG / SIM");
                        _ride.Toggle(LeftInUse ? "−" : "B");
                    }
                });
            }
            // with the left Click in use its "−" steps down: B on the right only switches ERG / SIM (held)
            if (!(bSteps ?? !LeftInUse) && pressed.HasFlag(ClickButtons.B))
            {
                pressed &= ~ClickButtons.B;
                if (pressed == ClickButtons.None) { Log.Info("click B: no step (the left Click's − steps down)"); return; }
            }
            _ride.Step(pressed, $"click {pressed}");
            // "+" held keeps stepping (B held is the switch)
            if (canHold && pressed == ClickButtons.Plus) StartRepeat(ClickButtons.Plus, "click +");
        }
    }

    // the button held now that keeps stepping ("+" of the right Click, "−" of the left one), and how to stop it
    readonly Dictionary<ClickButtons, CancellationTokenSource> _repeats = [];
    const int MaxRepeats = 40;

    /// <summary>
    /// "+" / "−" held in a ride: after <see cref="BridgeConfig.GearRepeatDelayMs"/> a step every
    /// <see cref="BridgeConfig.GearRepeatMs"/> until it is let go, a menu shows, the puck drops or nothing changes any more.
    /// <paramref name="button"/> is the step (Plus up, B down) and names the hold.
    /// </summary>
    void StartRepeat(ClickButtons button, string who)
    {
        if (!_cfg.GearRepeat) return;
        var cts = new CancellationTokenSource();
        lock (_repeats)
        {
            if (_repeats.Remove(button, out var old)) old.Cancel();
            _repeats[button] = cts;
        }
        var token = cts.Token;
        var puck = button == ClickButtons.Plus ? _click : _left;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_cfg.GearRepeatDelayMs, token);
                for (int i = 0; i < MaxRepeats && !token.IsCancellationRequested; i++)
                {
                    if (Watcher.State.InMenu || puck is not { IsConnected: true }) return;
                    lock (_gate)
                    {
                        if (token.IsCancellationRequested || !_ride.RepeatStep(button, $"{who} held")) return;
                    }
                    await Task.Delay(_cfg.GearRepeatMs, token);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    void StopRepeat(ClickButtons button)
    {
        lock (_repeats)
            if (_repeats.Remove(button, out var cts)) cts.Cancel();
    }

    /// <summary>Control port: "up" / "down" act like the Click buttons (gear, or ERG intensity), a number sets the gear.</summary>
    public string Shift(string arg)
    {
        if (arg is "up" or "down")
        {
            OnClick(arg == "up" ? ClickButtons.Plus : ClickButtons.B, canHold: false, bSteps: true);
            lock (_gate) return $"gear {_ride.Gear}, ERG intensity {_ride.ErgIntensity} %, own ERG {_ride.OwnW} W";
        }
        lock (_gate)
        {
            _ride.SetGear(int.TryParse(arg, out var g) ? g : null);
            return $"gear {_ride.Gear}";
        }
    }

    /// <summary>Test hook: act as if a Click button was pressed and held for <paramref name="holdMs"/> ("+", B, A, Y, Z).</summary>
    public string PressButton(string name, int holdMs)
    {
        ClickButtons b = name.ToUpperInvariant() switch
        {
            "+" or "PLUS" => ClickButtons.Plus, "B" => ClickButtons.B, "A" => ClickButtons.A,
            "Y" => ClickButtons.Y, "Z" => ClickButtons.Z,
            // the left puck
            "UP" => ClickButtons.Up, "DOWN" => ClickButtons.Down, "LEFT" => ClickButtons.Left, "RIGHT" => ClickButtons.Right,
            "-" or "MINUS" => ClickButtons.Minus,
            _ => ClickButtons.None,
        };
        if (b == ClickButtons.None) return "usage: press +|b|a|y|z|up|down|left|right|minus [ms]";
        bool left = Array.IndexOf(LeftClick.Buttons, b) >= 0;
        Log.Info($"control: press {(left ? "left " : "")}{b} for {holdMs} ms");
        if (left) OnLeftClick(b); else OnClick(b);
        Thread.Sleep(Math.Clamp(holdMs, 20, 5000));
        if (left) OnLeftClickReleased(b); else OnClickReleased(b);
        return $"pressed {b} for {holdMs} ms";
    }

    /// <summary>Test hook: press an OpenBikeControl button for <paramref name="holdMs"/> (menu exploration).</summary>
    public string ObcTap(string idText, int holdMs)
    {
        if (_obc is null) return "OpenBikeControl is off";
        if (!TryParseByte(idText, out byte id)) return "usage: obc 0x10 [ms]";
        _obc.Button(id, true);
        Thread.Sleep(Math.Clamp(holdMs, 20, 5000));
        _obc.Button(id, false);
        Log.Info($"obc: tapped 0x{id:X2} for {holdMs} ms -> {_obc.ClientCount} app(s)");
        return $"tapped 0x{id:X2} for {holdMs} ms, {_obc.ClientCount} app(s)";
    }

    /// <summary>Test hook: pretend MyWhoosh sent a command (sim GRADE | erg WATTS | idle).</summary>
    public string Simulate(string[] a)
    {
        byte[]? cp = a.FirstOrDefault() switch
        {
            "sim" when a.Length > 1 && double.TryParse(a[1], System.Globalization.CultureInfo.InvariantCulture, out var g) => (SimParams.Flat with { GradePercent = g }).Encode(),
            "erg" when a.Length > 1 && int.TryParse(a[1], out var w) => Ftms.SetTargetPower(w),
            "idle" => Ftms.Reset(),
            _ => null,
        };
        if (cp is null) return "usage: app sim GRADE | app erg WATTS | app idle";
        OnControlPoint(cp);
        return "ok: " + Ftms.Describe(cp);
    }

    // ------------------------------------------------------------------ periodic work

    async Task TickLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        var sw = Stopwatch.StartNew();
        double last = 0, dataAcc = 0, rideAcc = 0, replyAcc = 0;
        while (await SafeWait(timer, ct))
        {
            double now = sw.Elapsed.TotalSeconds, dt = now - last;
            last = now;
            try
            {
                Launch?.Tick(_click.IsConnected, AppConnected);
                if (AsksForMyWhoosh && DateTime.UtcNow - _myWhooshCheckedUtc > TimeSpan.FromSeconds(2))
                {
                    _myWhooshCheckedUtc = DateTime.UtcNow;
                    if (_platform.MyWhoosh.IsRunning) _myWhooshSeenUtc = DateTime.UtcNow;
                }
                NoteLeftUnlock();
                Tick(dt);
                rideAcc += dt;
                if (rideAcc >= 1) { rideAcc = 0; WriteRideLine(); }
                replyAcc += dt;
                if (replyAcc >= 1) { replyAcc = 0; if (_lastCpReply is { } reply) _dircon?.Notify(Uuids.FtmsControlPoint, reply); }
                dataAcc += dt;
                if (dataAcc >= 1.0 / Math.Clamp(_cfg.DataRateHz, 0.5, 4)) { dataAcc = 0; SendData(); }
            }
            catch (Exception ex) { Log.Error("tick", ex); }
        }
    }

    static async Task<bool> SafeWait(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }

    TrainerCadence? _trainerCadence;
    DateTime _cadenceNotedUtc = DateTime.MinValue;
    bool _cadenceNoted, _coastNoted;

    /// <summary>
    /// The cadence from a device on the bike (<see cref="BridgeConfig.CadenceAddress"/>, or the power meter used for
    /// power): null while it is not connected or has sent no crank turns since it connected (then the trainer's is
    /// used), 0 while it is connected but quiet (cadence sensors, and many power meters, stop sending when the cranks
    /// stop).
    /// </summary>
    internal static double? DeviceCadence(ICadenceDevice? device) =>
        device is not { IsReady: true, LastCadence: { } rpm } ? null : device.IsFresh ? rpm : 0;

    /// <summary>
    /// Cadence from the device on the bike (<see cref="DeviceCadence"/>) when it delivers it, otherwise from the trainer, checked against its
    /// speed (<see cref="TrainerCadence"/>: the D500 gets it wrong for seconds when an ERG interval ends, and repeats
    /// its last figure while the rider coasts under its brake; in a sprint its own figure goes on).
    /// </summary>
    double CurrentCadence()
    {
        if (DeviceCadence(_cadenceDevice) is { } bike) return bike;
        var d = _trainer.LastData;
        if (d is null || (DateTime.UtcNow - _trainer.LastDataUtc).TotalSeconds >= 3) return 0;
        var tc = _trainerCadence ??= new TrainerCadence(_cfg.TrainerGearRatio, _cfg.WheelCircumferenceM);
        int? targetW = _trainer.Desired is TrainerCommand.Power p ? p.Watts : null;
        double c = tc.Next(d.CadenceRpm, d.SpeedKmh ?? 0, d.PowerW, DateTime.UtcNow, targetW, _ride.Sprinting);
        // once per stretch, at most every 10 s: enough to see it at work in the log
        if (tc.Replacing && !_cadenceNoted && DateTime.UtcNow - _cadenceNotedUtc > TimeSpan.FromSeconds(10))
        {
            _cadenceNoted = true;
            _cadenceNotedUtc = DateTime.UtcNow;
            Log.Info($"cadence: the trainer says {d.CadenceRpm ?? 0:0} rpm at {d.SpeedKmh ?? 0:0.0} km/h and {d.PowerW ?? 0} W: {c:0} rpm from the speed (bike gear {tc.GearRatio(_cfg.WheelCircumferenceM):0.00})");
        }
        else if (!tc.Replacing && _cadenceNoted)
        {
            _cadenceNoted = false;
            Log.Info($"cadence: the trainer's own again ({c:0} rpm)");
        }
        if (tc.Coasting != _coastNoted)
        {
            _coastNoted = tc.Coasting;
            if (tc.Coasting)
                Log.Info($"cadence: coasting (the trainer says {d.CadenceRpm ?? 0:0} rpm at {d.SpeedKmh ?? 0:0.0} km/h and {d.PowerW ?? 0} W{(targetW is { } t ? $" of {t} W" : "")}): 0 rpm");
        }
        return c;
    }

    void Tick(double dt)
    {
        lock (_gate)
        {
            if (_ride.Stopped) return;   // closing: the trainer was let go
            _cadence = CurrentCadence();
            _crank.Advance(_cadence, dt);
            // sent under the lock (SetDesired only keeps it and wakes the trainer's command loop): sent after it, a shift
            // on the Bluetooth thread in between was overwritten by this older command (review 2026-12-04)
            _trainer.SetDesired(_ride.Tick(dt, new RideSample(_cadence, ReportedPower(), TrainerSpeedKmh())));
        }
    }

    StreamWriter? _rideCsv;
    /// <summary>The day of the file open now, and its last row: the bridge can run for days, each day's rides in its own file.</summary>
    DateTime _rideCsvDay, _rideRowUtc;
    DateTime _rideLineUtc;

    /// <summary>
    /// One line per second while MyWhoosh controls the ride: what the trainer was told and what it did, to calibrate
    /// the gear model against the real trainer (logs/ride-*.csv next to the bridge log), and the power meter's power
    /// and cadence when the bridge holds one (<see cref="RideCsv.Header"/>), to compare the two.
    /// </summary>
    void WriteRideLine()
    {
        try
        {
            string line;
            var now = DateTime.UtcNow;
            // the meter's mean since the row before (a row is about a second, some a little more): no reading is left out
            double since = _rideLineUtc == default ? 1 : Math.Clamp((now - _rideLineUtc).TotalSeconds, 0.5, PowerAverage.MaxSeconds);
            _rideLineUtc = now;
            lock (_gate)
            {
                var ride = _ride.Snapshot();
                if (ride.Free) return;
                var d = _trainer.LastData;
                var sent = _trainer.Desired switch
                {
                    TrainerCommand.Simulation sim => $"sim,{sim.Sim.GradePercent:0.00},{sim.Sim.Crr:0.0000},{sim.Sim.CwKgPerM:0.00},",
                    TrainerCommand.Power p => $"power,,,,{p.Watts}",
                    TrainerCommand.Resistance r => $"res,,,,{r.Level:0.0}",
                    _ => "none,,,,",
                };
                line = string.Join(",", DateTime.Now.ToString("HH:mm:ss"), ride.ModeName, ride.Gear, ride.Ratio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                    ride.AppGrade.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), sent,
                    (d?.SpeedKmh ?? 0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), (d?.CadenceRpm ?? 0).ToString("0", System.Globalization.CultureInfo.InvariantCulture), d?.PowerW ?? 0,
                    MeterColumns(_meter, since), MeterColumns(_meter2, since));
                line = line.Replace(';', ',');
            }
            // a new day's first ride begins its own file; a ride that goes on past midnight stays in one
            if (_rideCsv is not null && _rideCsvDay != DateTime.Today && (now - _rideRowUtc).TotalSeconds > PowerReport.PauseS)
            {
                _rideCsv.Dispose();
                _rideCsv = null;
            }
            _rideRowUtc = now;
            if (_rideCsv is null)
            {
                _rideCsvDay = DateTime.Today;
                var path = RideCsv.PathFor(Path.Combine(BridgeConfig.DataDirectory, "logs"), DateTime.Now);
                bool fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
                _rideCsv = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                if (fresh) _rideCsv.WriteLine(RideCsv.Header);
            }
            _rideCsv.WriteLine(line);
        }
        catch (IOException) { }
    }

    /// <summary>A power meter's columns in the ride CSV: power, cadence, the left pedal's own watts; empty while it sends nothing.</summary>
    static string MeterColumns(IPowerMeterDevice? meter, double since)
    {
        if (meter is not { IsFresh: true }) return ",,";
        var cadence = DeviceCadence(meter)?.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return $"{meter.AveragePowerW(since)},{cadence},{meter.AverageLeftW(since)}";
    }

    void KeepGear(RiderState rider)
    {
        rider.Gear = _ride.Gear;
        rider.GearRatio = _ride.Chosen;   // the gear chosen, in whichever table it was
    }

    /// <summary>
    /// The gear settings changed (the Gears window): the new tables from <see cref="BridgeConfig.GearRatios"/> and
    /// <see cref="BridgeConfig.FlatGearRatios"/>, in the gear nearest the ratio ridden now.
    /// </summary>
    public string ApplyGearTable()
    {
        lock (_gate) return _ride.ApplyGearTable();
    }

    /// <summary>Remembers the gear, the intensity and the riders for the next start (called under the lock, tiny file).</summary>
    void SaveState()
    {
        if (_rider is not null) KeepGear(_rider);
        new BridgeState { Gear = _ride.Gear, GearRatio = _ride.Chosen, ErgIntensity = _ride.ErgIntensity, OwnErgW = _ride.OwnW, Rider = _rider?.Name ?? _lastRider, Riders = _riders, Modes = _modesNoRider,
            LeftZwiftUtc = _leftZwiftUtc, LeftNotEnabledUtc = _leftNotEnabledUtc, RideStartUtc = _ride.Clock.StartUtc }.Save();
    }

    /// <summary>
    /// The left Click turned out not enabled on this connection: kept (saved at most every 10 min), so that with
    /// ClickUnlockBy Zwift the Zwift app pairs it before MyWhoosh next time.
    /// </summary>
    void NoteLeftUnlock()
    {
        if (_left is null) return;
        var v = _left.IsConnected ? _left.Unlock : ClickUnlock.Unknown;
        if (v == _leftVerdict) return;
        _leftVerdict = v;
        if (v != ClickUnlock.NotEnabled) return;
        lock (_gate)
        {
            bool save = DateTime.UtcNow - _leftNotEnabledUtc > TimeSpan.FromMinutes(10);
            _leftNotEnabledUtc = DateTime.UtcNow;
            if (save) SaveState();   // under the lock: it walks the riders, which a rider read in the menus changes
        }
    }

    /// <summary>
    /// MyWhoosh showed who rides: their weight + the bike is the physics' mass from now on; another rider than before
    /// gets their own last gear (a new one the start gear). The first rider read after a restart of the bridge keeps the
    /// restored gear when they rode last.
    /// </summary>
    void RiderSeen(RiderInfo seen)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var rider = RiderText.Find(_riders, seen.Name);
            bool weightChanged = _cfg.AppRiderWeightKg != seen.WeightKg;
            _cfg.AppRiderWeightKg = seen.WeightKg;
            if (rider is not null && rider == _rider)
            {
                rider.WeightKg = seen.WeightKg;
                rider.SeenUtc = now;
                if (weightChanged) Log.Info($"rider: {rider.Name}, {seen.WeightKg:0.#} kg now: mass {_cfg.MassKg:0.#} kg");
                SaveState();
                return;
            }
            string gearNote = "";
            // the rider before: this session's, else the one riding last before a restart of the bridge
            var before = _rider ?? (_lastRider is null ? null : RiderText.Find(_riders, _lastRider));
            if (before is not null ? rider != before : rider is not null)
            {
                // another rider than the one before: their own gear
                if (_rider is not null) KeepGear(_rider);
                if (_ride.RiderGear(rider is { Gear: > 0 } ? _ride.SavedRatio(rider.Gear, rider.GearRatio) : _ride.FirstRatio))
                    gearNote = $", gear {_ride.Gear} ({(rider is { Gear: > 0 } ? "theirs" : "start")})";
            }
            if (rider is null)
            {
                rider = new RiderState { Name = seen.Name };
                _riders.Add(rider);
            }
            rider.WeightKg = seen.WeightKg;
            rider.SeenUtc = now;
            _rider = rider;
            // their own ride modes from now on (chosen last time in each of MyWhoosh's modes)
            if (_ride.UseModes(rider.Modes)) gearNote += $", ride mode {_ride.RideModeNow} (theirs)";
            _riderNotice = ($"{rider.Name.Split(' ')[0]} · {seen.WeightKg:0.#} kg", null);
            Log.Info($"rider: {rider.Name}, {seen.WeightKg:0.#} kg in MyWhoosh + bike {_cfg.BikeMassKg:0.#} kg = mass {_cfg.MassKg:0.#} kg{gearNote}");
            SaveState();
        }
    }

    int ReportedPower()
    {
        bool meter = _meter is { IsFresh: true } && _cfg.PowerSource != PowerSource.Trainer;
        if (meter) return _meter!.AveragePowerW(_cfg.MeterSmoothingS) ?? 0;
        if (_cfg.PowerSource == PowerSource.Meter) return 0;
        return (DateTime.UtcNow - _trainer.LastDataUtc).TotalSeconds < 3 ? _trainer.LastData?.PowerW ?? 0 : 0;
    }

    double TrainerSpeedKmh() => (DateTime.UtcNow - _trainer.LastDataUtc).TotalSeconds < 3 ? _trainer.LastData?.SpeedKmh ?? 0 : 0;

    /// <summary>The speed MyWhoosh is told: the virtual bike's while it rides the gears, else the trainer's.</summary>
    double ReportedSpeedKmh() => _ride.ReportedSpeedKmh(TrainerSpeedKmh());

    byte[] BikeDataFrame()
    {
        lock (_gate) return new IndoorBikeData(ReportedSpeedKmh(), _cadence, ReportedPower(), null).Encode();
    }

    byte[] PowerFrame()
    {
        lock (_gate) return CyclingPowerMeasurement.Encode(ReportedPower(), _crank.Revs, _crank.EventTime1024);
    }

    void SendData()
    {
        if (_dircon is not { ClientCount: > 0 } dc) return;
        dc.Notify(Uuids.IndoorBikeData, BikeDataFrame());
        dc.Notify(Uuids.CyclingPowerMeasurement, PowerFrame());
    }

    // ------------------------------------------------------------------ status

    public OverlayState Overlay()
    {
        lock (_gate)
        {
            // the big number is what "+" / B change now: the gear, the workout's intensity, or the own ERG's power
            var r = _ride.Snapshot();
            string? warn = StartError
                ?? (!_trainer.IsReady ? "no trainer link"
                : _dircon?.ClientCount == 0 ? "waiting for MyWhoosh"
                : _click.BatteryPercent is { } pct && pct <= _cfg.ClickBatteryLowPercent ? $"Click battery {pct} %"
                : _left?.BatteryPercent is { } lpct && lpct <= _cfg.ClickBatteryLowPercent ? $"left Click battery {lpct} %" : null);
            warn ??= r.Notice;
            if (_riderNotice is { } note)
            {
                // read on the home screen or in the pause menu, where the gear window hides: shown once the ride shows,
                // or once it is ridden with MyWhoosh behind another window (a film in cinema mode: the badge shows it; the
                // screen is not seen then, and the notice stayed until MyWhoosh came to the front again)
                bool rideShows = Watcher.State.InRide || (!Watcher.State.MyWhooshInFront && !r.Free && r.ModeName != "Idle" && TrainerSpeedKmh() > 0);
                if (note.Until is null && rideShows) _riderNotice = note with { Until = DateTime.UtcNow.AddSeconds(8) };
                else if (note.Until is { } until && DateTime.UtcNow > until) _riderNotice = null;
                warn ??= _riderNotice?.Text;
            }
            var click = _click.IsConnected ? LinkDot.On : _click.IsAvailable ? LinkDot.Reconnecting : LinkDot.Off;
            var trainer = _trainer.IsReady ? LinkDot.On : LinkDot.Off;
            var app = _dircon?.ClientCount > 0 ? LinkDot.On : LinkDot.Off;
            return new OverlayState(r.Gear, r.GearCount, r.WindowMode, r.WindowDetail, trainer, click, app, warn,
                CanSwitch: _cfg.RideSwitch && _dircon?.ClientCount > 0, Value: r.WindowValue, Unit: r.WindowUnit,
                LeftClick: _left is null ? null : LeftLink.Dot, DownLetter: LeftInUse ? "−" : "B",
                SimAvailable: r.SimAvailable, NextMode: r.NextMode.ToString().ToUpperInvariant(),
                RideTime: r.Free || _ride.RideTime is not { } time ? null : RideClock.Format(time));
        }
    }

    /// <summary>The left Click's Zwift unlock and what the keep-alive does about it, for the status.</summary>
    string LeftUnlockText()
    {
        var u = _left!.Unlock;
        string what = (_cfg.LeftClickKeepAlive, u) switch
        {
            (ClickKeepAlive.Auto, ClickUnlock.Enabled) => " (no RESET needed)",
            (ClickKeepAlive.Auto, _) => $" (RESET {_cfg.LeftClickKeepAliveSeconds} s after each connection; enabling it, ClickUnlockBy: the Zwift app or an unlock helper, stops that)",
            (ClickKeepAlive.Reset, _) => " (RESET always: LeftClickKeepAlive Reset)",
            _ => " (no RESET: LeftClickKeepAlive None)",
        };
        return LeftUnlockCheck.Describe(u) + what;
    }

    public string Status()
    {
        lock (_gate)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"TrainerBridge {Version}, up {(DateTime.UtcNow - _started):hh\\:mm\\:ss}");
            var r = _ride.Snapshot();
            sb.AppendLine($"mode {r.ModeName}, gear {r.Gear}/{r.GearCount} (ratio {r.Ratio:0.00}), target {r.TargetW} W, sim {r.Sim}{(r.FlatAfterWorkout ? $" (flat after the workout; MyWhoosh: {r.AppSim})" : "")}, erg {r.ErgTarget} W x {r.ErgIntensity} %, own erg {r.OwnW} W, ride mode {r.RideMode} for {r.Context}{r.RideModeWhy}");
            var d = _trainer.LastData;
            sb.AppendLine($"trainer: ready {_trainer.IsReady}, control {_trainer.HasControl}, desired {_trainer.Desired?.ToString() ?? "none (released)"}, data {d?.PowerW} W {d?.CadenceRpm:0} rpm {d?.SpeedKmh:0.0} km/h, age {(DateTime.UtcNow - _trainer.LastDataUtc).TotalSeconds:0.0} s");
            sb.AppendLine($"click: set up {_click.IsReady}, connected {_click.IsConnected}, keep-alive resets {_click.ResetsRecovered}/{_click.ResetsSent}, battery {_click.BatteryPercent?.ToString() ?? "?"} %{(_click.BatteryPercent is null ? "" : $" from {_click.BatterySource}, {(DateTime.UtcNow - _click.BatteryUtc).TotalMinutes:0} min ago")}" +
                (_click.RestWhen() ? ", no RESET while the left Click is connected and enabled" : "") +
                (_click.ConnectWhen() ? "" : ", let go until the Zwift app has the left Click"));
            if (_left is not null)
                sb.AppendLine($"left click: set up {_left.IsReady}, connected {_left.IsConnected}, RESETs {_left.ResetsRecovered}/{_left.ResetsSent}, battery {_left.BatteryPercent?.ToString() ?? "?"} %" +
                    (_left.IsConnected ? $", {LeftUnlockText()}" : "") +
                    (_left.ConnectWhen() ? "" : Zwift is { Busy: true } ? ", left to the Zwift app" : ", let go (MyWhoosh is not running): a press wakes it once MyWhoosh runs"));
            if (_left is not null)
                sb.AppendLine("left click unlock: " + _cfg.ClickUnlockBy switch
                {
                    ClickUnlockMethod.Zwift => Zwift?.Describe(DateTime.UtcNow) ?? "Zwift (not possible on this computer)",
                    ClickUnlockMethod.Helper => "the external helper, when there is one",
                    _ => "none",
                });
            if (_meter is not null) sb.AppendLine($"meter{(_cfg.PowerSource == PowerSource.Trainer ? " (for the ride CSV only)" : "")}: ready {_meter.IsReady}, fresh {_meter.IsFresh}, {_meter.LastPowerW} W ({_cfg.MeterSmoothingS:0.#} s: {_meter.AveragePowerW(_cfg.MeterSmoothingS)} W) {_meter.LastCadence:0} rpm");
            if (_meter2 is not null) sb.AppendLine($"meter2 (for the ride CSV only): ready {_meter2.IsReady}, fresh {_meter2.IsFresh}, {_meter2.LastPowerW} W (3 s: {_meter2.AveragePowerW(3)} W, left {_meter2.AverageLeftW(3)?.ToString() ?? "?"} W) {_meter2.LastCadence:0} rpm");
            if (_cadenceOwn) sb.AppendLine($"cadence device: ready {_cadenceDevice!.IsReady}, fresh {_cadenceDevice.IsFresh}, {_cadenceDevice.LastCadence:0} rpm");
            if (_cadenceDevice is not null) sb.AppendLine($"cadence from {(DeviceCadence(_cadenceDevice) is null ? "the trainer (the bike's device sends none now)" : _cadenceOwn ? "the cadence device" : "the power meter")}");
            sb.AppendLine($"MyWhoosh: {_dircon?.ClientCount ?? 0} connection(s); mdns {(_mdns.IsRunning ? $"{_mdns.HostName}.local {_mdns.Address}" : $"not registered: {_mdns.Problem ?? "?"}")}");
            sb.AppendLine($"OpenBikeControl: {(_obc is null ? "off" : $"{_obc.ClientCount} app(s) on port {_obc.Port}, app info {_obc.AppInfo ?? "-"}, last ping {(_obc.LastPingUtc == default ? "-" : $"{(DateTime.UtcNow - _obc.LastPingUtc).TotalSeconds:0} s ago")}")}");
            sb.AppendLine($"reported: {ReportedPower()} W, {_cadence:0} rpm, {ReportedSpeedKmh():0.0} km/h");
            sb.AppendLine($"rider: {_rider?.Name ?? "not read yet"}, mass {_cfg.MassKg:0.#} kg " +
                (_cfg.AppRiderWeightKg > 0 ? $"({_cfg.AppRiderWeightKg:0.#} kg in MyWhoosh + bike {_cfg.BikeMassKg:0.#} kg)" : "(config RiderMassKg)") +
                $", riders known: {_riders.Count}");
            if (d is { SpeedKmh: > 10, CadenceRpm: > 40 })
                sb.AppendLine($"trainer gear ratio now {d.SpeedKmh.Value / 3.6 / (d.CadenceRpm.Value / 60 * _cfg.WheelCircumferenceM):0.00} (config {_cfg.TrainerGearRatio})");
            // (the trainer's cadence notes only while the cadence is the trainer's)
            bool trainerCadence = _cadenceDevice is null || DeviceCadence(_cadenceDevice) is null;
            if (_trainerCadence is { } tc)
                sb.AppendLine($"cadence sent {_cadence:0} rpm{(!trainerCadence ? "" : tc.Replacing ? " (from the speed)" : tc.Coasting ? " (coasting)" : "")}; bike gear {tc.GearRatio(_cfg.WheelCircumferenceM):0.00} ({(tc.Learnt ? "learnt" : "from the settings")})");
            if (_cfg.GearMode == GearMode.TrainerSim) sb.AppendLine($"trainer sim for gear {r.Gear}: {TrainerSimGears.For(r.Sim, r.Ratio, TrainerSpeedKmh() / 3.6, _cfg)}");
            if (StartError is not null) sb.AppendLine($"error: {StartError}");
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ shutdown

    public async ValueTask DisposeAsync()
    {
        Log.Info("stopping");
        // no press, "+" repeat, B hold or tick takes the trainer again once it is let go: the Click handlers and the
        // timers stayed live, and a press during exit left the trainer loaded after the app quit (review 2026-12-04)
        _click.Pressed -= OnClick;
        _click.Released -= OnClickReleased;
        if (_left is not null)
        {
            _left.Pressed -= OnLeftClick;
            _left.Released -= OnLeftClickReleased;
        }
        lock (_repeats)
        {
            foreach (var repeat in _repeats.Values) repeat.Cancel();
            _repeats.Clear();
        }
        _tickCts.Cancel();
        lock (_gate)
        {
            _ride.Stop();
            _trainer.SetDesired(null);
            SaveState();   // (the ride's start for the next start: a restart keeps the ride's time)
        }
        await _trainer.ReleaseAsync();
        _cts.Cancel();
        try { await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        if (_dircon is not null) await _dircon.DisposeAsync();
        if (_obc is not null) await _obc.DisposeAsync();
        _mdns.Dispose();
        await _click.DisposeAsync();
        if (_left is not null) await _left.DisposeAsync();
        if (_meter is not null) await _meter.DisposeAsync();
        if (_meter2 is not null) await _meter2.DisposeAsync();
        if (_cadenceOwn) await _cadenceDevice!.DisposeAsync();
        await _trainer.DisposeAsync();
        Log.Info("stopped");
    }
}
