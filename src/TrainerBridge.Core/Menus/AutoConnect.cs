namespace TrainerBridge.Core.Menus;

/// <summary>
/// On MyWhoosh's Device Connection screen: turns on OpenBikeControl (icon → Yes) when MyWhoosh is not connected to it,
/// and pairs sensors whose tiles are still unconnected (blue): tap the tile, then the first "Pair" in the list.
/// Runs when asked (<see cref="RunNow"/>: holding A on that screen), each thing once per request; when
/// <paramref name="automatic"/>, also by itself (once per session). Tiles are only tapped once MyWhoosh has had time to
/// reconnect its saved devices itself (<paramref name="settle"/> after the screen opened, and a few seconds after the last
/// change of MyWhoosh's connection to the bridge, <paramref name="bridgeChanged"/>): while it connects a tile is blue,
/// and a tap then cancels the connection. The trainer / Power Source tile is left alone while MyWhoosh is connected to
/// the bridge (<paramref name="bridgeInUse"/>) unless it stays blue for long. Sensors that are not found (heart rate,
/// the power meter) are skipped: the list is closed and the setup goes on. When it is done on the start screen and the
/// trainer is connected, it presses Ride. OpenBikeControl alone is turned on by itself on every visit of the device screen
/// (<paramref name="obcAutomatic"/>, no request needed): steering, the world and route lists and the menus depend on it.
/// So are the <paramref name="bridgeTiles"/> (cadence, controls) paired with the bridge once MyWhoosh is connected to it:
/// MyWhoosh finds its power source again by itself, but not these.
/// When MyWhoosh shows no power source while it has long been connected to the bridge, it forgot the bridge but kept the
/// connection, and lists the bridge again only once that is closed (<paramref name="dropBridge"/>).
/// </summary>
public sealed class AutoConnect(MenuNavigator menus, ScreenWatcher watcher, Func<bool> obcConnected, IReadOnlyCollection<string> tiles,
    TimeSpan? settle = null, bool automatic = true, Func<DateTime>? bridgeChanged = null, Func<bool>? bridgeInUse = null,
    TimeSpan? bridgeTileWait = null, bool obcAutomatic = true, Func<int>? dropBridge = null, MenuClock? clock = null,
    IReadOnlyCollection<string>? bridgeTiles = null)
{
    readonly MenuClock _clock = clock ?? MenuClock.System;
    DateTime Now => _clock.UtcNow;
    // one look (and at most one thing done) per StepPeriod
    static readonly TimeSpan StepPeriod = TimeSpan.FromSeconds(1);
    // the device screen left this long (pairing and the OpenBikeControl question visit other screens for a while): the
    // request ends; a new session within NewSessionQuiet of the last action does not try everything again
    static readonly TimeSpan OffDevicesFor = TimeSpan.FromSeconds(20), NewSessionQuiet = TimeSpan.FromSeconds(60);
    // a blue tile is tapped only if still blue StillBlue later; the list of found devices is looked at every ListPoll
    // and taken ListSettle after its first device showed (LanSettle for the bridge alone: the network's devices show at
    // once); the OpenBikeControl question is waited for QuestionWait
    static readonly TimeSpan StillBlue = TimeSpan.FromMilliseconds(1500), ListPoll = TimeSpan.FromMilliseconds(700),
        ListSettle = TimeSpan.FromSeconds(3), LanSettle = TimeSpan.FromSeconds(1), QuestionWait = TimeSpan.FromSeconds(4), QuestionPoll = TimeSpan.FromMilliseconds(400);
    // a connection at least this old while the screen shows no power source: MyWhoosh forgot the bridge (a newer one may
    // still be on its way to the green tile)
    static readonly TimeSpan ForgottenAfter = TimeSpan.FromSeconds(20), NoSourceFor = TimeSpan.FromSeconds(1.5);
    DateTime _noSourceSince = DateTime.MaxValue;
    // OpenBikeControl by itself: a moment after the device screen opened, once per visit
    static readonly TimeSpan ObcDelay = TimeSpan.FromSeconds(2);
    bool _obcAutoTried;
    // the bridge's tiles by themselves: BridgeTileDelay after MyWhoosh connected to the bridge (paired by hand 1.6 s after
    // it, they stayed), the next one AfterBridgeTile later (by hand 2.5 s: MyWhoosh keeps its connection, nothing reconnects)
    static readonly TimeSpan BridgeTileDelay = TimeSpan.FromSeconds(3), AfterBridgeTile = TimeSpan.FromSeconds(3);
    readonly HashSet<string> _bridgeTilesDone = new(StringComparer.OrdinalIgnoreCase);
    volatile bool _newSession;   // told by the bridge's connection; the loop clears the set
    bool _bridgeTilesTold;       // what they showed when there was nothing to pair: said once per session
    readonly TimeSpan _bridgeTileWait = bridgeTileWait ?? TimeSpan.FromSeconds(30);
    bool _bridgeWaitLogged;
    readonly TimeSpan _settle = settle ?? TimeSpan.FromSeconds(15);
    // the device screen opened from the pause menu: MyWhoosh is not reconnecting anything there
    readonly TimeSpan _settleInRide = TimeSpan.FromTicks(Math.Min((settle ?? TimeSpan.FromSeconds(15)).Ticks, TimeSpan.FromSeconds(3).Ticks));
    static readonly TimeSpan BridgeQuiet = TimeSpan.FromSeconds(6);
    bool _waitLogged;
    readonly HashSet<string> _tried = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();
    bool _obcTried;
    DateTime _devicesSince = DateTime.MaxValue, _offDevicesSince = DateTime.MaxValue;
    // asked for by a held button; set without the lock (the request comes from the navigator, which this class calls)
    volatile bool _requested, _restart;
    // asked for in the pause menu: the setup opens the device screen (once: _opened) and goes back there when done
    volatile bool _fromPause, _opened;
    // a device screen showed for this request: a screen out of the device flow after it means the rider left
    volatile bool _sawDevices;
    /// <summary>The screens a setup visits (the lists, the questions); any other known screen after a device screen ends the request.</summary>
    static readonly HashSet<string> DeviceFlow =
        [ScreenName.Devices, ScreenName.DevicesInRide, ScreenName.AvailableDevices, ScreenName.NoDeviceFound, ScreenName.Question];
    // after a pairing MyWhoosh reconnects and the tiles show passing states for a few seconds: nothing is tapped then
    DateTime _quietUntil = DateTime.MinValue, _lastAction = DateTime.MinValue;
    static readonly TimeSpan AfterPairing = TimeSpan.FromSeconds(8), AfterObc = TimeSpan.FromSeconds(3),
        AfterNothing = TimeSpan.FromSeconds(1.5), ListWait = TimeSpan.FromSeconds(7);

    /// <summary>Names of the same tile in the two layouts: trying one tries both.</summary>
    static readonly string[][] SameTile = [[TileName.Trainer, TileName.PowerSource]];

    /// <summary>Tiles whose device is the bridge itself (on the network): only a "LAN" device is paired there.</summary>
    static readonly HashSet<string> BridgeTiles = new(StringComparer.OrdinalIgnoreCase) { TileName.Trainer, TileName.PowerSource };
    /// <summary>Tiles only the bridge can serve: it holds the trainer, so no other device in their list is the right one.</summary>
    static readonly HashSet<string> LanOnlyTiles = new(BridgeTiles, StringComparer.OrdinalIgnoreCase) { TileName.SpeedControl };
    /// <summary>Tiles for a separate sensor (the bike's power meter): never the bridge.</summary>
    static readonly HashSet<string> SensorOnlyTiles = new(StringComparer.OrdinalIgnoreCase) { TileName.SecondaryPower };

    /// <summary>
    /// Holding A on the device screen or in the pause menu: try everything (again) now, without waiting. Asked again
    /// while a request runs, it keeps where that one came from (from the pause menu: it still goes back there).
    /// </summary>
    public void RunNow()
    {
        if (!_requested)
        {
            // (the navigator's last look is the screen the hold was pressed on)
            _fromPause = menus.Last?.Screen == MenuScreens.Paused;
            _opened = false;
            _sawDevices = false;
        }
        _restart = true;
        _requested = true;
        Log.Info($"auto setup: asked for{(_fromPause ? " in the pause menu" : "")}");
    }

    void EndRequest(string why)
    {
        _requested = false;
        _fromPause = false;
        _opened = false;
        _sawDevices = false;
        Log.Info($"auto setup: {why}");
    }

    /// <summary>
    /// A new MyWhoosh session: everything may be tried again. Not while a setup is running or just after one (pairing
    /// makes MyWhoosh reconnect, and tapping a connected tile again would disconnect it).
    /// </summary>
    public void NewSession()
    {
        // the bridge's tiles always: MyWhoosh connects to the bridge seconds after OpenBikeControl was turned on by itself,
        // so the check below would leave them out in every session but the first
        _newSession = true;
        if (_requested || Now - _lastAction < NewSessionQuiet) return;
        lock (_gate) { _tried.Clear(); _obcTried = false; _obcAutoTried = false; }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _clock.Delay(StepPeriod, ct); } catch (OperationCanceledException) { return; }
            try { Step(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"auto connect: {ex.Message}"); }
        }
    }

    /// <summary>One look at the watcher's last state and at most one thing done (also called by tests).</summary>
    public void Step(CancellationToken ct = default)
    {
        var st = watcher.State;
        // asked for in the pause menu: open the device screen first (once: the rider may leave it again)
        if (_requested && _fromPause && !_opened && st.InMenu && st.Menu?.Screen == MenuScreens.Paused)
        {
            _opened = true;
            menus.ClickAt(MenuScreens.PausedDevices);
            _offDevicesSince = Now;
            return;
        }
        if (!st.InMenu || !MenuScreens.IsDevices(st.Menu?.Screen))
        {
            // the rider left the device screen (Next to the pause menu, the ride): the request ends now, not after
            // OffDevicesFor (asked in the pause menu, it would open the device screen again; nobody would press Next)
            if (_requested && _sawDevices && st.MyWhooshInFront && st.Menu is { } other && !DeviceFlow.Contains(other.Screen.Name))
                EndRequest($"ended: the device screen was left for {other.Screen.Name}");
            // the device screen left for good (pairing and the OpenBikeControl question visit other screens for a while):
            // the request ends and the screen's timer starts again next time
            if (_offDevicesSince == DateTime.MaxValue) _offDevicesSince = Now;
            else if (Now - _offDevicesSince > OffDevicesFor)
            {
                _devicesSince = DateTime.MaxValue;
                _obcAutoTried = false;
                if (_requested) EndRequest("ended: the device screen did not show again");
            }
            return;
        }
        _offDevicesSince = DateTime.MaxValue;
        if (_requested) _sawDevices = true;
        if (_devicesSince == DateTime.MaxValue) _devicesSince = Now;
        if (ForgotBridge()) return;
        // OpenBikeControl does not wait for a request (the devices set up by hand left it off: no steering, no world list)
        if (!_requested && obcAutomatic && !_obcAutoTried && Now - _devicesSince >= ObcDelay
            && Now >= _quietUntil && !obcConnected())
        {
            lock (_gate)
            {
                _obcAutoTried = true;
                Log.Info($"auto connect: OpenBikeControl is off, icon by itself: {TurnOnObc(st.Menu!.Screen, ct)}");
                _lastAction = Now;
                _quietUntil = _lastAction + AfterObc;
            }
            return;
        }
        if (!_requested && PairBridgeTile(ct)) return;
        if (!_requested && (!automatic || Now - _devicesSince < _settle)) return;
        if (Now < _quietUntil) return;

        lock (_gate)
        {
            if (_restart) { _restart = false; _tried.Clear(); _obcTried = false; }
            if (!_obcTried && !obcConnected())
            {
                _obcTried = true;
                Log.Info($"auto connect: OpenBikeControl icon: {TurnOnObc(st.Menu!.Screen, ct)}");
                _lastAction = Now;
                _quietUntil = _lastAction + AfterObc;
                return;
            }
            // tiles only once MyWhoosh is done reconnecting its saved devices (a tap on a connecting tile cancels it)
            var now = Now;
            var settleHere = MenuScreens.IsDevicesInRide(st.Menu!.Screen) ? _settleInRide : _settle;
            var quietFor = bridgeChanged is null ? TimeSpan.MaxValue : now - bridgeChanged();
            if (now - _devicesSince < settleHere || quietFor < BridgeQuiet)
            {
                if (!_waitLogged) Log.Info("auto setup: waiting for MyWhoosh to reconnect its saved devices");
                _waitLogged = true;
                return;
            }
            _waitLogged = false;
            // MyWhoosh is connected to the bridge: its tile is green or about to be; tapping it would disconnect it
            bool bridgeBusy = bridgeInUse?.Invoke() == true && quietFor < _bridgeTileWait;
            // the tiles as they are now (the layout depends on what is connected)
            var tile = NextTile(allowBridge: !bridgeBusy);
            if (tile is not null)
            {
                // still unconnected a moment later (a tile that is connecting shows blue for a second or two)
                _clock.Sleep(StillBlue, ct);
                if (NextTile(allowBridge: !bridgeBusy)?.Name != tile.Name) return;
                foreach (var group in SameTile.Where(g => g.Contains(tile.Name, StringComparer.OrdinalIgnoreCase)).DefaultIfEmpty([tile.Name]))
                    foreach (var name in group) _tried.Add(name);
                string result = PairTile(tile, LanOnlyTiles.Contains(tile.Name), ct);
                Log.Info($"auto connect: {tile.Name}: {result}");
                _lastAction = Now;
                // a pairing makes MyWhoosh reconnect (passing states for a few seconds); nothing found changes nothing
                _quietUntil = _lastAction + (result.StartsWith("paired") ? AfterPairing : AfterNothing);
                return; // one thing per pass: the screen changed
            }
            if (bridgeBusy && NextTile(allowBridge: true) is { } blue)
            {
                if (!_bridgeWaitLogged) Log.Info($"auto setup: {blue.Name} is blue while MyWhoosh is connected to the bridge: waiting");
                _bridgeWaitLogged = true;
                return;
            }
            _bridgeWaitLogged = false;
            if (_requested)
            {
                bool fromPause = _fromPause;
                EndRequest("done");
                if (fromPause && MenuScreens.IsDevicesInRide(st.Menu!.Screen))
                    menus.ClickAt(st.Menu!.Screen.Main!); // Next: back to the pause menu
                else if (st.Menu!.Screen == MenuScreens.Devices && TrainerConnected())
                    menus.ClickAt(MenuScreens.Devices.Main!);      // Next (Ride): on to the home screen
            }
        }
    }

    /// <summary>
    /// Pairs the next of <paramref name="bridgeTiles"/> that is unconnected with the bridge, without a request. Each once per
    /// session, and never one that was connected in it: a tile the rider forgot by hand is theirs to pair.
    /// </summary>
    /// <returns>True when a tile was tapped (or turned out to be connecting): the screen is looked at again later.</returns>
    bool PairBridgeTile(CancellationToken ct)
    {
        var now = Now;
        if (_newSession) { _newSession = false; _bridgeTilesDone.Clear(); _bridgeTilesTold = false; }
        if (bridgeTiles is not { Count: > 0 } || bridgeInUse?.Invoke() != true || now < _quietUntil
            || (bridgeChanged is not null && now - bridgeChanged() < BridgeTileDelay)
            || (obcAutomatic && !_obcAutoTried && !obcConnected()))   // OpenBikeControl first: its question covers the tiles
            return false;
        if (Next() is not { } tile)
        {
            if (!_bridgeTilesTold)
                Log.Info("auto connect: nothing to pair with the bridge by itself: " +
                         string.Join(", ", Tiles().Select(t => $"{t.Name} {t.State}")));
            _bridgeTilesTold = true;
            return false;
        }
        _clock.Sleep(StillBlue, ct);   // (a tile that is connecting shows blue for a second or two)
        if (Next()?.Name != tile.Name) return true;
        _bridgeTilesDone.Add(tile.Name);
        Log.Info($"auto connect: {tile.Name} with the bridge, by itself: {PairTile(tile, lanOnly: true, ct)}");
        _lastAction = Now;
        _quietUntil = _lastAction + AfterBridgeTile;
        return true;

        DeviceTile? Next()
        {
            var seen = Tiles().Where(t => bridgeTiles.Contains(t.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var t in seen.Where(t => t.State == TileState.Connected)) _bridgeTilesDone.Add(t.Name);
            return seen.FirstOrDefault(t => !_bridgeTilesDone.Contains(t.Name) && t.State is TileState.Unconnected or TileState.Optional);
        }
    }

    /// <summary>
    /// "Forget this device?" → Yes on the bridge's tile (seen 2026-12-01): the screen shows Power Source unconnected,
    /// but MyWhoosh keeps its connection to the bridge open and leaves the bridge out of its lists while it is open, so
    /// it could not be paired again until the bridge restarted. The connection is closed then (MyWhoosh no longer uses
    /// it), and the power source tile may be paired again.
    /// </summary>
    bool ForgotBridge()
    {
        var now = Now;
        bool forgotten = dropBridge is not null && bridgeInUse?.Invoke() == true && now >= _quietUntil
            && (bridgeChanged is null || now - bridgeChanged() >= ForgottenAfter)
            && Tiles().Any(t => t.Name == TileName.PowerSource && t.State is TileState.Unconnected or TileState.Optional);
        if (!forgotten) { _noSourceSince = DateTime.MaxValue; return false; }
        if (_noSourceSince == DateTime.MaxValue) { _noSourceSince = now; return true; }
        if (now - _noSourceSince < NoSourceFor) return true;
        _noSourceSince = DateTime.MaxValue;
        int closed = dropBridge!();
        Log.Info($"auto connect: no power source on the screen while MyWhoosh is connected to the bridge (it forgot it): " +
                 $"closed {closed} connection(s), so that MyWhoosh lists the bridge again");
        lock (_gate) { _tried.Remove(TileName.PowerSource); _tried.Remove(TileName.Trainer); }
        _lastAction = now;
        _quietUntil = now + AfterNothing;
        return true;
    }

    IReadOnlyList<DeviceTile> Tiles() =>
        menus.Read(r => MenuScreens.IsDevices(menus.Recognize()?.Screen) ? MenuScreens.FindDeviceTiles(r) : []);

    /// <summary>The first tile of the list that is unconnected now and not tried yet (the bridge's own only if allowed), or null.</summary>
    DeviceTile? NextTile(bool allowBridge = true) =>
        Tiles().FirstOrDefault(t => !_tried.Contains(t.Name) && tiles.Contains(t.Name, StringComparer.OrdinalIgnoreCase)
            && (allowBridge || !BridgeTiles.Contains(t.Name)) && t.State is TileState.Unconnected or TileState.Optional);

    /// <summary>The trainer tile is green (the six-tile layout: a power source is connected).</summary>
    bool TrainerConnected() => Tiles().Any(t => t.Name == TileName.Trainer && t.State == TileState.Connected);

    string TurnOnObc(MenuScreen screen, CancellationToken ct)
    {
        using var busy = menus.Busy("auto setup");   // a press now would answer the question before the bridge
        if (!menus.ClickAt(MenuScreens.ObcIcon(screen))) return "not clicked";
        if (WaitFor(MenuScreens.Discard, QuestionWait, ct) is null) return "no question appeared";
        menus.ClickAt(MenuScreens.DiscardYes);
        return "Yes";
    }

    /// <summary>
    /// Taps the tile, waits for the list of found devices to settle and pairs the one device that fits the tile (the
    /// bridge, a network device, with <paramref name="lanOnly"/>; anything but the bridge for the secondary power). Several that fit:
    /// the list is closed again and the tile left for the rider to pair by hand (left open, a "+" meant to go on paired
    /// the frame's first one: a crank power meter of another bike as the second rider's power, 2026-12-01).
    /// </summary>
    string PairTile(DeviceTile tile, bool lanOnly, CancellationToken ct)
    {
        using var busy = menus.Busy("auto setup");
        if (!menus.ClickAt(tile.ToTarget())) return "not clicked";
        // MyWhoosh searches: wait for devices to show up in the list, then a little more for the rest
        // the bridge (network) shows at once, an awake Bluetooth sensor within a few seconds
        var until = Now + ListWait;
        DateTime? firstSeen = null;
        while (Now < until)
        {
            _clock.Sleep(ListPoll, ct);
            var s = menus.Recognize();
            if (s?.Screen == MenuScreens.NoDeviceFound) { menus.ClickAt(MenuScreens.NoDeviceFound.Back!); return "nothing found"; }
            if (s?.Screen != MenuScreens.AvailableDevices) continue;
            var pairs = s.Targets.Where(t => t.Name.StartsWith("Pair")).ToList();
            bool lan(MenuTarget t) => t.Name.EndsWith(" LAN");
            if (pairs.Count == 0) continue;
            firstSeen ??= Now;
            if (Now - firstSeen < (lanOnly && pairs.Any(lan) ? LanSettle : ListSettle) && Now < until) continue;
            var fit = lanOnly ? pairs.Where(lan).ToList()
                : SensorOnlyTiles.Contains(tile.Name) ? pairs.Where(t => !lan(t)).ToList()
                : pairs;
            if (fit.Count == 1)
            {
                menus.ClickAt(fit[0]);
                return $"paired {fit[0].Name} of {pairs.Count}";
            }
            if (fit.Count > 1)
            {
                menus.ClickAt(MenuScreens.AvailableDevices.Back!);
                return $"{fit.Count} devices fit: none paired (the rider pairs one by hand)";
            }
            menus.ClickAt(MenuScreens.AvailableDevices.Back!);
            return $"none of the {pairs.Count} found fits";
        }
        var last = menus.Recognize()?.Screen;
        if (last == MenuScreens.AvailableDevices || last == MenuScreens.NoDeviceFound) menus.ClickAt(last.Back!);
        return "nothing found";
    }

    MenuState? WaitFor(MenuScreen screen, TimeSpan timeout, CancellationToken ct)
    {
        var until = Now + timeout;
        while (Now < until && !ct.IsCancellationRequested)
        {
            _clock.Sleep(QuestionPoll, ct);
            if (menus.Recognize() is { } s && s.Screen == screen) return s;
        }
        return null;
    }
}
