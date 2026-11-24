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

    /// <summary>Tile name → a point inside the tile away from its icon and text (reference pixels).</summary>
    static readonly Dictionary<string, (int X, int Y)> TileSpots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["trainer"] = (450, 280), ["secondary power"] = (1060, 280), ["heart rate"] = (240, 590),
        ["cadence"] = (640, 590), ["speed / control"] = (1020, 590),
    };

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
            foreach (var name in tiles)
            {
                if (_tried.Contains(name) || !TileSpots.TryGetValue(name, out var spot)) continue;
                if (!Unconnected(spot)) continue;
                _tried.Add(name);
                Log.Info($"auto connect: {name}: {PairTile(name, ct)}");
                return; // one thing per pass: the screen changed
            }
            if (_requested) { _requested = false; Log.Info("auto setup: done"); }
        }
    }

    /// <summary>Blue tile = "Tap to find device" (connected ones are green); the light Secondary Power tile counts too.</summary>
    bool Unconnected((int X, int Y) spot)
    {
        var s = menus.Recognize();
        if (s?.Screen != MenuScreens.Devices) return false;
        int c = menus.ReadRgb(spot.X, spot.Y);
        int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
        bool blue = b > 170 && r < 100 && g < 130;          // #3A58D2
        bool light = r > 200 && g > 205 && b > 235 && b - r > 12; // #DDE3F9
        return blue || light;
    }

    string TurnOnObc(CancellationToken ct)
    {
        if (!menus.ClickAt(new Area(1556, 55, 50, 50), "OpenBikeControl icon")) return "not clicked";
        if (WaitFor(MenuScreens.Discard, TimeSpan.FromSeconds(4), ct) is not { } dialog) return "no question appeared";
        menus.ClickAt(dialog.Screen.Targets[1].Area, "Yes");
        return "Yes";
    }

    string PairTile(string name, CancellationToken ct)
    {
        var tile = MenuScreens.Devices.Targets.First(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (!menus.ClickAt(tile.Area, name)) return "not clicked";
        // MyWhoosh searches: wait for a device to show up in the list
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < until)
        {
            ct.WaitHandle.WaitOne(700);
            var s = menus.Recognize();
            if (s?.Screen == MenuScreens.NoDeviceFound) { menus.ClickAt(MenuScreens.NoDeviceFound.Back!.Area, "Skip"); return "nothing found"; }
            if (s?.Screen != MenuScreens.AvailableDevices) continue;
            if (s.Targets.FirstOrDefault(t => t.Name.StartsWith("Pair")) is { } pair)
            {
                ct.WaitHandle.WaitOne(500);
                menus.ClickAt(pair.Area, pair.Name);
                return "paired the first device found";
            }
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
