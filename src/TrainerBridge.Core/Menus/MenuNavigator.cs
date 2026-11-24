using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core.Menus;

/// <summary>
/// What a Click button does in a MyWhoosh menu: Y/Z/A/B move the frame up/left/right/down (the buttons sit in that
/// diamond on the puck), "+" presses the selected item, holding "+" goes back, holding Y presses the main button.
/// Next/Prev walk the items in order (control port, tests).
/// </summary>
public enum MenuKey { Up, Down, Left, Right, Activate, Back, Main, HoldZ, HoldA, HoldB, Next, Prev }

/// <summary>Reads probe colours from the screen once per recognition pass (reference pixels, scaled to the real screen).</summary>
public sealed class ProbeReader(IScreen screen)
{
    readonly Dictionary<(int, int, int), int> _cache = [];
    readonly (int W, int H) _size = screen.Size;
    byte[]? _frame;
    int _stride;
    public double ScaleX { get; } = screen.Size.Width / (double)MenuScreens.Width;
    public double ScaleY { get; } = screen.Size.Height / (double)MenuScreens.Height;

    /// <summary>The whole screen, captured once on first use (one capture is much faster than one per probe).</summary>
    byte[] Frame => _frame ??= screen.Capture(0, 0, _size.W, _size.H, out _stride);

    /// <summary>Average colour 0xRRGGBB of the (2r+1)² pixels around (x, y).</summary>
    public int Rgb(int x, int y, int r = 3)
    {
        if (_cache.TryGetValue((x, y, r), out var hit)) return hit;
        var (w, h) = _size;
        int sx = Math.Clamp((int)Math.Round(x * ScaleX) - r, 0, Math.Max(0, w - 2 * r - 1));
        int sy = Math.Clamp((int)Math.Round(y * ScaleY) - r, 0, Math.Max(0, h - 2 * r - 1));
        int n = 2 * r + 1;
        var px = Frame;
        long b = 0, g = 0, red = 0;
        for (int row = 0; row < n; row++)
            for (int col = 0; col < n; col++)
            {
                int i = (sy + row) * _stride + (sx + col) * 4;
                b += px[i]; g += px[i + 1]; red += px[i + 2];
            }
        int count = n * n;
        int rgb = (int)(red / count) << 16 | (int)(g / count) << 8 | (int)(b / count);
        _cache[(x, y, r)] = rgb;
        return rgb;
    }

    /// <summary>Colours 0xRRGGBB along a row from x0 to x1 (reference pixels), read with one capture.</summary>
    public int[] Row(int y, int x0, int x1)
    {
        var (w, h) = _size;
        int sy = Math.Clamp((int)Math.Round(y * ScaleY), 0, h - 1);
        var px = Frame;
        var row = new int[x1 - x0];
        for (int x = x0; x < x1; x++)
        {
            int i = sy * _stride + Math.Clamp((int)Math.Round(x * ScaleX), 0, w - 1) * 4;
            row[x - x0] = px[i + 2] << 16 | px[i + 1] << 8 | px[i];
        }
        return row;
    }

    public bool Matches(Probe p, int tolerance)
    {
        int c = Rgb(p.X, p.Y);
        return Math.Abs(((c >> 16) & 0xFF) - ((p.Rgb >> 16) & 0xFF)) <= tolerance
            && Math.Abs(((c >> 8) & 0xFF) - ((p.Rgb >> 8) & 0xFF)) <= tolerance
            && Math.Abs((c & 0xFF) - (p.Rgb & 0xFF)) <= tolerance;
    }
}

/// <summary>The recognised screen, its items now, the selected one and a press waiting for confirmation.</summary>
public sealed record MenuState(MenuScreen Screen, IReadOnlyList<MenuTarget> Targets, int Index, MenuTarget? Pending, double ScaleX, double ScaleY)
{
    public MenuTarget? Current => Targets.Count == 0 ? null : Targets[Math.Clamp(Index, 0, Targets.Count - 1)];
    /// <summary>A target's area in real screen pixels.</summary>
    public Area OnScreen(MenuTarget t) => t.Area.Scale(ScaleX, ScaleY);

    /// <summary>
    /// The nearest item in a direction from the selected one (like the focus on a TV): it must lie that way, items
    /// in the same row (column) win, then the closest. Null when there is nothing that way.
    /// </summary>
    public MenuTarget? Neighbor(MenuKey dir)
    {
        if (Current is not { } cur) return null;
        bool horizontal = dir is MenuKey.Left or MenuKey.Right;
        int sign = dir is MenuKey.Right or MenuKey.Down ? 1 : -1;
        MenuTarget? best = null;
        double bestScore = double.MaxValue;
        foreach (var t in Targets)
        {
            if (ReferenceEquals(t, cur) || t.Area == cur.Area) continue;
            double primary = sign * (horizontal ? t.Area.Cx - cur.Area.Cx : t.Area.Cy - cur.Area.Cy);
            if (primary < 12) continue;
            bool overlap = horizontal
                ? t.Area.Y < cur.Area.Y + cur.Area.H && cur.Area.Y < t.Area.Y + t.Area.H
                : t.Area.X < cur.Area.X + cur.Area.W && cur.Area.X < t.Area.X + t.Area.W;
            double secondary = Math.Abs(horizontal ? t.Area.Cy - cur.Area.Cy : t.Area.Cx - cur.Area.Cx);
            // not in the same row/column: only within 45° of the direction (no jumping diagonally across the screen)
            if (!overlap && secondary > primary) continue;
            double score = primary + (overlap ? 0 : 1000 + 2 * secondary);
            if (score < bestScore) { bestScore = score; best = t; }
        }
        return best;
    }
}

/// <summary>
/// Menu navigation with the Click: recognises the MyWhoosh screen from probe colours (<see cref="MenuScreens"/>),
/// keeps the selected item per screen, and clicks targets with the mouse (or uses MyWhoosh's own focus through
/// OpenBikeControl buttons on the screens that show it).
/// </summary>
public sealed class MenuNavigator(IScreen screen, IPointer pointer, IForegroundApp foreground, Action<byte>? obcTap = null)
{
    readonly object _gate = new();
    readonly Dictionary<string, int> _index = [];
    /// <summary>The selected item's name per screen: it keeps the frame when the items around it change (scrolling).</summary>
    readonly Dictionary<string, string> _selected = [];
    MenuTarget? _pending;
    string? _pendingScreen;
    DateTime _pendingUtc;

    /// <summary>A press of a <see cref="MenuTarget.Confirm"/> target waits this long for the second press.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(4);

    public MenuState? Last { get; private set; }
    DateTime _lastUtc;
    /// <summary>After a button changed the selection or pressed something (to redraw the hints at once).</summary>
    public event Action<MenuState?>? Changed;
    /// <summary>After a click into MyWhoosh: the screen is about to change (look again soon).</summary>
    public event Action? Clicked;
    /// <summary>A held button asked for a bridge command (<see cref="MenuTarget.Command"/>), raised outside the lock.</summary>
    public event Action<string>? CommandRequested;
    string? _command;

    public bool MyWhooshInFront => foreground.ProcessName.Contains("whoosh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Recognises the screen now; null when it is none of <see cref="MenuScreens.All"/>.</summary>
    public MenuState? Recognize()
    {
        lock (_gate)
        {
            var r = new ProbeReader(screen);
            MenuState? state = null;
            foreach (var s in MenuScreens.All)
            {
                if (!s.Probes.All(p => r.Matches(p, MenuScreens.Tolerance))) continue;
                // things found on the screen first (cards, devices), then the fixed ones (scroll, month arrows)
                IReadOnlyList<MenuTarget> targets = s.Dynamic is null ? s.Targets : [.. Steady(s.Name, s.Dynamic(r)), .. s.Targets];
                if (_pending is not null && (_pendingScreen != s.Name || DateTime.UtcNow - _pendingUtc > ConfirmWindow)) _pending = null;
                int i = _index.GetValueOrDefault(s.Name);
                if (_selected.TryGetValue(s.Name, out var sel) && targets.Select(t => t.Name).ToList().IndexOf(sel) is var byName and >= 0) i = byName;
                state = new MenuState(s, targets, targets.Count == 0 ? 0 : Math.Clamp(i, 0, targets.Count - 1), _pending, r.ScaleX, r.ScaleY);
                break;
            }
            Last = state;
            _lastUtc = DateTime.UtcNow;
            return state;
        }
    }

    /// <summary>Where each found item was last seen (screen, name), to keep it still while MyWhoosh animates it.</summary>
    readonly Dictionary<(string, string), Area> _steady = [];
    const int SteadyPx = 40;

    /// <summary>
    /// Found items keep their last place while they move only a little (MyWhoosh pulses some tiles: the hints would
    /// move and flicker with them); a bigger move (scrolling, a new layout) takes the new place.
    /// </summary>
    List<MenuTarget> Steady(string screen, IReadOnlyList<MenuTarget> found)
    {
        var list = new List<MenuTarget>(found.Count);
        foreach (var t in found)
        {
            var key = (screen, t.Name);
            if (_steady.TryGetValue(key, out var was) && Near(was, t.Area)) { list.Add(t with { Area = was }); continue; }
            _steady[key] = t.Area;
            list.Add(t);
        }
        return list;
    }

    static bool Near(Area a, Area b) =>
        Math.Abs(a.X - b.X) <= SteadyPx && Math.Abs(a.Y - b.Y) <= SteadyPx
        && Math.Abs(a.X + a.W - b.X - b.W) <= SteadyPx && Math.Abs(a.Y + a.H - b.Y - b.H) <= SteadyPx;

    /// <summary>Does what <paramref name="key"/> means on the current screen; returns what happened, for the log.</summary>
    public string Handle(MenuKey key)
    {
        string result;
        bool clicked;
        lock (_gate)
        {
            // moving the frame needs no new look at the screen when the last one is fresh: instant
            bool move = key is MenuKey.Up or MenuKey.Down or MenuKey.Left or MenuKey.Right or MenuKey.Next or MenuKey.Prev;
            // the last look is fresh (the watcher looks 4 times a second, and right after every click): no new capture
            var s = Last is { Screen.IsMenu: true } && DateTime.UtcNow - _lastUtc < TimeSpan.FromMilliseconds(600)
                ? Last : Recognize();
            if (s is null || !s.Screen.IsMenu) return "not in a menu";
            if (!MyWhooshInFront) return $"not done: {foreground.ProcessName} is in front";
            _clicks = 0;
            _command = null;
            result = s.Screen.Obc is { } obc ? HandleObc(s, obc, key) : HandleTargets(s, key);
            clicked = _clicks > 0;
            if (move && s.Screen.Obc is null && _index.TryGetValue(s.Screen.Name, out var i))
            {
                Last = s with { Index = Math.Clamp(i, 0, Math.Max(0, s.Targets.Count - 1)), Pending = _pending };
                _lastUtc = DateTime.UtcNow;
            }
            else if (!clicked) Recognize();
            else
            {
                // the screen is changing: the next press must look again
                Last = Last is null ? null : Last with { Pending = _pending };
                _lastUtc = DateTime.MinValue;
            }
        }
        Changed?.Invoke(Last);
        if (clicked) Clicked?.Invoke();
        if (_command is { } command) CommandRequested?.Invoke(command);
        return result;
    }

    string HandleObc(MenuState s, ObcNav obc, MenuKey key)
    {
        switch (key)
        {
            // MyWhoosh moves its own focus: the arrows go straight to it
            case MenuKey.Up: return Tap(0x10, "up");
            case MenuKey.Down: return Tap(0x11, "down");
            case MenuKey.Left: return Tap(0x12, "left");
            case MenuKey.Right: return Tap(0x13, "right");
            case MenuKey.Next: return Tap(obc.Next, "next");
            case MenuKey.Prev: return Tap(obc.Prev, "previous");
            case MenuKey.Activate: return Tap(obc.Select, "select");
            case MenuKey.Back: return s.Screen.Back is { } back ? Click(s, back) : "no back here";
            default: return s.Screen.Main is { } main ? Click(s, main) : Tap(obc.Select, "select");
        }

        string Tap(byte id, string what)
        {
            if (obcTap is null) return "OpenBikeControl is off";
            obcTap(id);
            return $"{what} (OpenBikeControl 0x{id:X2})";
        }
    }

    string HandleTargets(MenuState s, MenuKey key)
    {
        string name = s.Screen.Name;
        switch (key)
        {
            case MenuKey.Up or MenuKey.Down or MenuKey.Left or MenuKey.Right:
                if (s.Neighbor(key) is not { } to) return $"nothing {key.ToString().ToLowerInvariant()} of {s.Current?.Name ?? "-"}";
                int ti = s.Targets.ToList().IndexOf(to);
                _index[name] = ti;
                _selected[name] = to.Name;
                _pending = null;
                return $"-> {to.Name}";
            case MenuKey.Next or MenuKey.Prev:
                if (s.Targets.Count == 0) return "no items here";
                int i = (s.Index + (key == MenuKey.Next ? 1 : -1) + s.Targets.Count) % s.Targets.Count;
                _index[name] = i;
                _selected[name] = s.Targets[i].Name;
                _pending = null;
                return $"-> {s.Targets[i].Name}";
            case MenuKey.Activate:
                if (s.Current is not { } cur) return "no items here";
                if (cur.Confirm && _pending != cur)
                {
                    _pending = cur; _pendingScreen = name; _pendingUtc = DateTime.UtcNow;
                    return $"press again to {cur.Name}";
                }
                _pending = null;
                if (cur.Obc is { } press) return Tap(press);
                if (cur.Slider is { } slider) return MoveSlider(s, cur, slider);
                if (cur.Wheel is { } notches)
                {
                    var at = (cur.WheelAt ?? cur.Area).Scale(s.ScaleX, s.ScaleY);
                    pointer.Wheel(at.Cx, at.Cy, notches);
                    _clicks++;
                    return $"{cur.Name}: wheel {notches}";
                }
                return Click(s, cur);
            case MenuKey.Back:
                _pending = null;
                return s.Screen.Back is { } back ? Click(s, back) : "no back here";
            case MenuKey.HoldZ or MenuKey.HoldA or MenuKey.HoldB:
                _pending = null;
                if (s.Screen.Hold(key) is not { } shortcut) return "nothing on that hold here";
                if (shortcut.Command is { } cmd) { _command = cmd; return $"command {cmd}"; }
                return Click(s, shortcut);
            default:
                _pending = null;
                return s.Screen.Main is { } main ? Click(s, main) : "no main button here";
        }
    }

    string Tap(ObcPress press)
    {
        if (obcTap is null) return "OpenBikeControl is off";
        for (int i = 0; i < press.Times; i++)
        {
            obcTap(press.Id);
            Thread.Sleep(150);
        }
        _clicks++;
        return $"OpenBikeControl 0x{press.Id:X2} x{press.Times}";
    }

    /// <summary>Finds the slider's handle (the dark run on its track ends at the handle's right edge) and drags it by the step.</summary>
    string MoveSlider(MenuState s, MenuTarget t, SliderMove slider)
    {
        var r = new ProbeReader(screen);
        int x0 = MenuScreens.SliderLeft - MenuScreens.SliderHandleHalf - 20, x1 = MenuScreens.SliderRight + MenuScreens.SliderHandleHalf + 20;
        var row = r.Row(slider.Y, x0, x1);
        int right = -1;
        for (int i = 0; i < row.Length; i++)
            if (Math.Max((row[i] >> 16) & 0xFF, Math.Max((row[i] >> 8) & 0xFF, row[i] & 0xFF)) < 100) right = x0 + i;
        if (right < 0) return $"{t.Name}: slider handle not found";
        double perPercent = (MenuScreens.SliderRight - MenuScreens.SliderLeft) / 100.0;
        int from = right - MenuScreens.SliderHandleHalf;
        double target = slider.To is { } pct ? MenuScreens.SliderLeft + pct * perPercent : from + slider.Step * perPercent;
        int to = Math.Clamp((int)Math.Round(target), MenuScreens.SliderLeft, MenuScreens.SliderRight);
        int y = (int)Math.Round(slider.Y * s.ScaleY);
        pointer.Drag((int)Math.Round(from * s.ScaleX), y, (int)Math.Round(to * s.ScaleX), y, 250);
        _clicks++;
        int before = (int)Math.Round((from - MenuScreens.SliderLeft) / perPercent), after = (int)Math.Round((to - MenuScreens.SliderLeft) / perPercent);
        return $"{t.Name}: {before} -> {after} %";
    }

    int _clicks;

    string Click(MenuState s, MenuTarget t)
    {
        var a = s.OnScreen(t);
        pointer.Click(a.Cx, a.Cy);
        _clicks++;
        return $"clicked {t.Name} at {a.Cx},{a.Cy}";
    }

    /// <summary>Colour 0xRRGGBB around a point (reference pixels).</summary>
    public int ReadRgb(int x, int y) => new ProbeReader(screen).Rgb(x, y);

    /// <summary>Reads the screen now (one capture) with <paramref name="read"/>.</summary>
    public T Read<T>(Func<ProbeReader, T> read)
    {
        lock (_gate) return read(new ProbeReader(screen));
    }

    /// <summary>Clicks the centre of an area (reference pixels) if MyWhoosh is in front.</summary>
    public bool ClickAt(Area area, string what)
    {
        lock (_gate)
        {
            if (!MyWhooshInFront) return false;
            var r = new ProbeReader(screen);
            var a = area.Scale(r.ScaleX, r.ScaleY);
            pointer.Click(a.Cx, a.Cy);
            Log.Info($"menu: clicked {what} at {a.Cx},{a.Cy}");
        }
        return true;
    }

    /// <summary>In a ride: clicks MyWhoosh's Menu button (opens the pause menu). False when not riding.</summary>
    public bool OpenRideMenu()
    {
        lock (_gate)
        {
            var s = Recognize();
            if (s?.Screen != MenuScreens.Ride || s.Screen.Main is not { } menu || !MyWhooshInFront) return false;
            Click(s, menu);
        }
        Changed?.Invoke(Last);
        return true;
    }

    /// <summary>For the control port: the screen, its items and the selected one.</summary>
    public string Describe()
    {
        var s = Recognize();
        if (s is null) return "screen: unknown";
        var items = s.Targets.Select((t, i) => i == s.Index && s.Screen.Obc is null ? $"[{t.Name}]" : t.Name);
        return $"screen: {s.Screen.Name}{(s.Screen.Obc is not null ? " (MyWhoosh focus, OpenBikeControl)" : "")}; items: {string.Join(", ", items)}" +
               $"; Z: {s.Screen.Back?.Name ?? "-"}; Y: {s.Screen.Main?.Name ?? "-"}{(s.Pending is { } p ? $"; waiting for A: {p.Name}" : "")}";
    }
}

/// <summary>What the bridge sees on the screen: the MyWhoosh screen (if known) and junction tiles.</summary>
public sealed record ScreenState(MenuState? Menu, IReadOnlyList<JunctionTile> Tiles, bool MyWhooshInFront, DateTime Utc)
{
    public static readonly ScreenState Empty = new(null, [], false, DateTime.MinValue);
    public bool InMenu => MyWhooshInFront && Menu?.Screen.IsMenu == true;
    public bool InRide => MyWhooshInFront && Menu?.Screen == MenuScreens.Ride;
    public bool Fresh => DateTime.UtcNow - Utc < TimeSpan.FromSeconds(1.5);
}

/// <summary>Looks at the screen about three times a second while MyWhoosh is in front (menus, junction tiles).</summary>
public sealed class ScreenWatcher
{
    readonly MenuNavigator _menus;
    readonly JunctionChooser _junctions;
    readonly TimeSpan _period;

    public ScreenWatcher(MenuNavigator menus, JunctionChooser junctions, TimeSpan? period = null)
    {
        _menus = menus;
        _junctions = junctions;
        _period = period ?? TimeSpan.FromMilliseconds(250);
        _menus.Changed += m => Publish(State with { Menu = m, Utc = DateTime.UtcNow });
        // after a click MyWhoosh animates to the next screen: look a few times while it does
        _menus.Clicked += () => _ = Task.Run(async () =>
        {
            foreach (int ms in new[] { 120, 180, 350 })
            {
                await Task.Delay(ms);
                try { Look(); } catch (Exception ex) { Log.Warn($"screen watcher: {ex.Message}"); }
            }
        });
    }

    public ScreenState State { get; private set; } = ScreenState.Empty;
    public event Action<ScreenState>? Changed;

    void Publish(ScreenState s) { State = s; Changed?.Invoke(s); }

    /// <summary>One look at the screen (also used right before acting on a button).</summary>
    public ScreenState Look()
    {
        if (!_menus.MyWhooshInFront) { Publish(ScreenState.Empty with { Utc = DateTime.UtcNow }); return State; }
        var menu = _menus.Recognize();
        // junction tiles only show while riding, never in a menu
        IReadOnlyList<JunctionTile> tiles = menu is { Screen.IsMenu: true } ? [] : _junctions.Find();
        Publish(new ScreenState(menu, tiles, true, DateTime.UtcNow));
        return State;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        bool failed = false;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(_period, ct); } catch (OperationCanceledException) { return; }
            try { Look(); failed = false; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!failed) Log.Warn($"screen watcher: {ex.Message}");
                failed = true;
            }
        }
    }
}
