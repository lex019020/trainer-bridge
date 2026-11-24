namespace TrainerBridge.Core.Menus;

/// <summary>
/// On MyWhoosh's Device Connection screen: turns on OpenBikeControl (icon → Yes) when MyWhoosh is not connected to it,
/// and pairs sensors whose tiles are still unconnected (blue): tap the tile, then the first "Pair" in the list.
/// Runs when asked (<see cref="RunNow"/>: holding A on that screen), each thing once per request; when
/// <paramref name="automatic"/>, also by itself after MyWhoosh had time to reconnect its saved devices (once per session).
/// </summary>
public sealed class AutoConnect(MenuNavigator menus, ScreenWatcher watcher, Func<bool> obcConnected, IReadOnlyCollection<string> tiles,
    TimeSpan? settle = null, bool automatic = true)
{
    readonly TimeSpan _settle = settle ?? TimeSpan.FromSeconds(10);
    readonly HashSet<string> _tried = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();
    bool _obcTried;
    DateTime _devicesSince = DateTime.MaxValue, _offDevicesSince = DateTime.MaxValue;
    // asked for by a held button; set without the lock (the request comes from the navigator, which this class calls)
    volatile bool _requested, _restart;

    /// <summary>Tiles whose device is the bridge itself (on the network): only a "LAN" device is paired there.</summary>
    static readonly HashSet<string> BridgeTiles = new(StringComparer.OrdinalIgnoreCase) { "trainer", "power source" };
    /// <summary>Tiles for a separate sensor (the bike's power meter): never the bridge.</summary>
    static readonly HashSet<string> SensorOnlyTiles = new(StringComparer.OrdinalIgnoreCase) { "secondary power" };

    /// <summary>Holding A on the device screen: try everything (again) now, without waiting.</summary>
    public void RunNow()
    {
        _restart = true;
        _requested = true;
        Log.Info("auto setup: asked for");
    }

    /// <summary>MyWhoosh (re)connected: everything may be tried again.</summary>
    public void NewSession()
    {
        lock (_gate) { _tried.Clear(); _obcTried = false; }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
            try { Step(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"auto connect: {ex.Message}"); }
        }
    }

    void Step(CancellationToken ct)
    {
        var st = watcher.State;
        if (!st.InMenu || st.Menu?.Screen != MenuScreens.Devices)
        {
            _devicesSince = DateTime.MaxValue;
            // a request ends when the device screen is left for good (pairing visits the device list for a while)
            if (_offDevicesSince == DateTime.MaxValue) _offDevicesSince = DateTime.UtcNow;
            else if (_requested && DateTime.UtcNow - _offDevicesSince > TimeSpan.FromSeconds(20)) _requested = false;
            return;
        }
        _offDevicesSince = DateTime.MaxValue;
        if (_devicesSince == DateTime.MaxValue) _devicesSince = DateTime.UtcNow;
        if (!_requested && (!automatic || DateTime.UtcNow - _devicesSince < _settle)) return;

        lock (_gate)
        {
            if (_restart) { _restart = false; _tried.Clear(); _obcTried = false; }
            if (!_obcTried && !obcConnected())
            {
                _obcTried = true;
                Log.Info($"auto connect: OpenBikeControl icon: {TurnOnObc(ct)}");
                return;
            }
            // the tiles as they are now (the layout depends on what is connected)
            var found = menus.Read(r => menus.Recognize()?.Screen == MenuScreens.Devices ? MenuScreens.FindDeviceTiles(r) : []);
            foreach (var tile in found)
            {
                if (_tried.Contains(tile.Name) || !tiles.Contains(tile.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (tile.State is not (TileState.Unconnected or TileState.Optional)) continue;
                _tried.Add(tile.Name);
                Log.Info($"auto connect: {tile.Name}: {PairTile(tile, ct)}");
                return; // one thing per pass: the screen changed
            }
            if (_requested) { _requested = false; Log.Info("auto setup: done"); }
        }
    }

    string TurnOnObc(CancellationToken ct)
    {
        if (!menus.ClickAt(new Area(1556, 55, 50, 50), "OpenBikeControl icon")) return "not clicked";
        if (WaitFor(MenuScreens.Discard, TimeSpan.FromSeconds(4), ct) is not { } dialog) return "no question appeared";
        menus.ClickAt(dialog.Screen.Targets[1].Area, "Yes");
        return "Yes";
    }

    /// <summary>
    /// Taps the tile, waits for the list of found devices to settle and pairs the one device that fits the tile (the
    /// bridge for the trainer / power source, anything else but the bridge for the secondary power). Several that fit:
    /// the list stays open for the rider to choose.
    /// </summary>
    string PairTile(DeviceTile tile, CancellationToken ct)
    {
        if (!menus.ClickAt(tile.Area, tile.Name)) return "not clicked";
        // MyWhoosh searches: wait for devices to show up in the list, then a little more for the rest
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        DateTime? firstSeen = null;
        while (DateTime.UtcNow < until)
        {
            ct.WaitHandle.WaitOne(700);
            var s = menus.Recognize();
            if (s?.Screen == MenuScreens.NoDeviceFound) { menus.ClickAt(MenuScreens.NoDeviceFound.Back!.Area, "Skip"); return "nothing found"; }
            if (s?.Screen != MenuScreens.AvailableDevices) continue;
            var pairs = s.Targets.Where(t => t.Name.StartsWith("Pair")).ToList();
            if (pairs.Count == 0) continue;
            firstSeen ??= DateTime.UtcNow;
            if (DateTime.UtcNow - firstSeen < TimeSpan.FromSeconds(3) && DateTime.UtcNow < until) continue;
            bool lan(MenuTarget t) => t.Name.EndsWith(" LAN");
            var fit = BridgeTiles.Contains(tile.Name) ? pairs.Where(lan).ToList()
                : SensorOnlyTiles.Contains(tile.Name) ? pairs.Where(t => !lan(t)).ToList()
                : pairs;
            if (fit.Count == 1)
            {
                menus.ClickAt(fit[0].Area, fit[0].Name);
                return $"paired {fit[0].Name} of {pairs.Count}";
            }
            if (fit.Count > 1) return $"{fit.Count} devices fit: left for the rider to choose";
            menus.ClickAt(MenuScreens.AvailableDevices.Back!.Area, "back");
            return $"none of the {pairs.Count} found fits";
        }
        var last = menus.Recognize()?.Screen;
        if (last == MenuScreens.AvailableDevices || last == MenuScreens.NoDeviceFound) menus.ClickAt(last.Back!.Area, last.Back.Name);
        return "nothing found";
    }

    MenuState? WaitFor(MenuScreen screen, TimeSpan timeout, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
        {
            ct.WaitHandle.WaitOne(400);
            if (menus.Recognize() is { } s && s.Screen == screen) return s;
        }
        return null;
    }
}
