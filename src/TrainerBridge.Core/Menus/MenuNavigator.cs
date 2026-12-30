using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core.Menus;

/// <summary>
/// What a Click button does in a MyWhoosh menu: Y/Z/A/B move the frame up/left/right/down (the buttons sit in that
/// diamond on the puck), "+" presses the selected item, holding "+" goes back, holding Y presses the main button.
/// Next/Prev walk the items in order (control port, tests). Cancel only answers "no" to a held button that asks first
/// (the left Click's buttons while it waits: its → would otherwise confirm like A); with no question it does nothing.
/// </summary>
public enum MenuKey { Up, Down, Left, Right, Activate, Back, Main, HoldZ, HoldA, HoldB, Next, Prev, Cancel }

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

    /// <summary>The captured screen itself (to find the buttons' outlines in).</summary>
    public ScreenPixels Pixels => new(Frame, _stride, _size.W, _size.H);

    /// <summary>
    /// Average colour 0xRRGGBB of the (2r+1)² reference pixels around (x, y). On a bigger screen as much of the picture
    /// is averaged, so more pixels: at 2560×1440 the fixed 7×7 saw less of the thin power and settings icons, and the
    /// profile selection and the device screen were not recognised.
    /// </summary>
    public int Rgb(int x, int y, int r = 3)
    {
        if (_cache.TryGetValue((x, y, r), out var hit)) return hit;
        var key = (x, y, r);
        r = Math.Max(r, (int)Math.Round(r * ScaleX));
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
        _cache[key] = rgb;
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

/// <summary>One capture of the screen, where the outlines of its buttons are found when asked for (once each).</summary>
public sealed class ScreenPixels(byte[] px, int stride, int width, int height)
{
    readonly Dictionary<Area, Shape?> _shapes = [];

    /// <summary>The real outline of the button at <paramref name="onScreen"/> (screen pixels), null when it has none.</summary>
    public Shape? ShapeOf(Area onScreen)
    {
        lock (_shapes)
        {
            if (!_shapes.TryGetValue(onScreen, out var shape))
                _shapes[onScreen] = shape = ShapeFinder.Find(px, stride, width, height, onScreen);
            return shape;
        }
    }
}

/// <summary>The recognised screen, its items now, the selected one and a press waiting for confirmation.</summary>
public sealed record MenuState(MenuScreen Screen, IReadOnlyList<MenuTarget> Targets, int Index, MenuTarget? Pending, double ScaleX, double ScaleY)
{
    /// <summary>The capture the screen was recognised in: the buttons' outlines (null in tests that make states up).</summary>
    public ScreenPixels? Pixels { get; init; }

    public MenuTarget? Current => Targets.Count == 0 ? null : Targets[Math.Clamp(Index, 0, Targets.Count - 1)];
    /// <summary>A target's area in real screen pixels.</summary>
    public Area OnScreen(MenuTarget t) => t.Area.Scale(ScaleX, ScaleY);

    /// <summary>Pressing that way scrolls the list (the frame stays): the nearest thing that way is the strip for it.</summary>
    public bool Scrolls(MenuKey dir) =>
        Current is { IsScroll: false } && Neighbor(dir, scrollStrips: true) is { } n && n.Name == MenuTarget.ScrollStrip(dir);

    /// <summary>
    /// The nearest item in a direction from the selected one (like the focus on a TV): it must lie that way, items
    /// in the same row (column) win, then the closest. Null when there is nothing that way.
    /// </summary>
    /// <param name="scrollStrips">Count a list's scroll strips too (to tell that a press scrolls); the frame never stops on one.</param>
    public MenuTarget? Neighbor(MenuKey dir, bool scrollStrips = false)
    {
        if (Current is not { } cur) return null;
        bool horizontal = dir is MenuKey.Left or MenuKey.Right;
        int sign = dir is MenuKey.Right or MenuKey.Down ? 1 : -1;
        MenuTarget? best = null;
        double bestScore = double.MaxValue;
        var c = cur.NavArea ?? cur.Area;
        foreach (var t in Targets)
        {
            // (never onto a list's scroll strip: pressing on past the edge card scrolls the list)
            if (ReferenceEquals(t, cur) || t.Area == cur.Area || (t.IsScroll && !scrollStrips)) continue;
            var a = t.NavArea ?? t.Area;
            double primary = sign * (horizontal ? a.Cx - c.Cx : a.Cy - c.Cy);
            if (primary < 12) continue;
            bool overlap = horizontal
                ? a.Y < c.Y + c.H && c.Y < a.Y + a.H
                : a.X < c.X + c.W && c.X < a.X + a.W;
            double secondary = Math.Abs(horizontal ? a.Cy - c.Cy : a.Cx - c.Cx);
            // not in the same row/column: only within 45° of the direction (no jumping diagonally across the screen)
            if (!overlap && secondary > primary) continue;
            // in the same row/column the one most in line wins: the tiles of two rows overlap a little at their edges
            // (up from Speed / Control is Secondary Power right above it, not the Trainer it touches by 6 px)
            double score = primary + (overlap ? 0.5 * secondary : 1000 + 2 * secondary);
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
public sealed class MenuNavigator(IScreen screen, IPointer pointer, IForegroundApp foreground, Action<byte>? obcTap = null,
    Func<bool>? obcConnected = null, MenuClock? clock = null)
{
    readonly MenuClock _clock = clock ?? MenuClock.System;
    DateTime Now => _clock.UtcNow;

    /// <summary>MyWhoosh listens to the OpenBikeControl remote (off until it is turned on on the device screen).</summary>
    bool ObcOn => obcTap is not null && (obcConnected?.Invoke() ?? true);

    readonly object _gate = new();
    readonly Dictionary<string, int> _index = [];
    /// <summary>The selected item's name per screen: it keeps the frame when the items around it change (scrolling).</summary>
    readonly Dictionary<string, string> _selected = [];
    volatile MenuTarget? _pending;
    string? _pendingScreen;
    DateTime _pendingUtc;

    /// <summary>
    /// A held button asked first (<see cref="MenuTarget.ConfirmWith"/>: closing MyWhoosh, save and exit) and waits for
    /// its answer. Read on a press without the lock (a screen capture may hold it): a reference and a time, read once.
    /// </summary>
    public bool AwaitsConfirm
    {
        get
        {
            var held = _pending;
            return held is { ConfirmWith: not null } && Now - _pendingUtc <= MenuTiming.ConfirmWindow;
        }
    }

    public MenuState? Last { get; private set; }
    DateTime _lastUtc;
    /// <summary>After a button changed the selection or pressed something (to redraw the hints at once).</summary>
    public event Action<MenuState?>? Changed;
    /// <summary>After a click into MyWhoosh: the screen is about to change (look again soon).</summary>
    public event Action? Clicked;
    /// <summary>The bridge just pressed MyWhoosh's power button (it closes at once): the hints and the gear window go away.</summary>
    public event Action? MyWhooshClosing;
    /// <summary>A held button asked for a bridge command (<see cref="MenuTarget.Command"/>), raised outside the lock.</summary>
    public event Action<string>? CommandRequested;
    string? _command;

    public bool MyWhooshInFront => foreground.ProcessName.Contains("whoosh", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Recognises the screen now and remembers nothing (the control port, the auto setup, tools); null when it is none
    /// of <see cref="MenuScreens.All"/>. <see cref="Observe"/> is the look that counts.
    /// </summary>
    public MenuState? Recognize()
    {
        lock (_gate)
        {
            var r = new ProbeReader(screen);
            return Build(r, Choose(r), keep: false);
        }
    }

    /// <summary>
    /// The look that counts (the watcher's, a press's): recognises the screen, follows it in the history and the screen
    /// graph (a press that seems lost is pressed again there) and keeps it as <see cref="Last"/>.
    /// </summary>
    public MenuState? Observe()
    {
        MenuState? state;
        lock (_gate) state = ObserveLocked(out _);
        RaiseClicked();
        return state;
    }

    /// <param name="pressedAgain">The last press seemed lost and was pressed again: the screen is about to change.</param>
    MenuState? ObserveLocked(out bool pressedAgain)
    {
        var r = new ProbeReader(screen);
        var chosen = Choose(r);
        // (before the state: a screen entered anew starts on its first item)
        pressedAgain = MyWhooshInFront && (Track(chosen?.Name) || ChooseFramed(r, chosen));
        var state = Build(r, chosen, keep: true);
        Last = state;
        // (pressed again: the screen is changing, this look is not fresh)
        _lastUtc = pressedAgain ? DateTime.MinValue : Now;
        _seen = (state?.Screen.Name, Now);
        return state;
    }

    /// <summary>The screen whose probes all match; when two do, the one the last press should lead to.</summary>
    MenuScreen? Choose(ProbeReader r)
    {
        MenuScreen? chosen = null;
        // the riding view's HUD (the Menu button and the icons next to it) shows on no menu: whatever else seems to
        // match then is the world behind the HUD (a milestone "seen" there drew frames over it). The ride itself goes
        // on behind the pause menu and the other menus of a ride too; those hide the Menu button and are not affected
        IReadOnlyList<MenuScreen> all = MenuScreens.Ride.Probes.All(p => r.Matches(p, MenuScreens.Tolerance)) ? [MenuScreens.Ride] : MenuScreens.All;
        foreach (var m in all)
        {
            if (!m.Probes.All(p => r.Matches(p, MenuScreens.Tolerance))) continue;
            chosen ??= m;
            // the probes of two screens match: the one the last press should lead to wins
            if (_expect is null) break;
            if (_expect.Edge.To.Contains(m.Name)) { chosen = m; break; }
        }
        return chosen;
    }

    /// <summary>
    /// The state of the chosen screen: its items now and the framed one. <paramref name="keep"/>: remembers what it
    /// found (the items' steady places, the frame moved off a vanished item, a question that ran out).
    /// </summary>
    MenuState? Build(ProbeReader r, MenuScreen? chosen, bool keep)
    {
        if (chosen is not { } s) return null;
        // MyWhoosh's own focus needs OpenBikeControl: while that is off, the screen's items are clicked instead
        if (s.Obc is not null && s.WithoutObc is { } mouse && !ObcOn) s = s with { Obc = null, Dynamic = mouse };
        // things found on the screen first (cards, devices), then the fixed ones (scroll, month arrows)
        IReadOnlyList<MenuTarget> targets = s.Dynamic is null ? s.Targets : [.. Steady(s.Name, s.Dynamic(r), keep), .. s.Targets];
        // a main button among the found items (the first profile card) is pressed where it was found
        if (s.Main is { } fixedMain && targets.FirstOrDefault(t => t.Name == fixedMain.Name) is { } found && found != fixedMain)
            s = s with { Main = found };
        else if (s.MainFound && s.Main is { } absent && targets.All(t => t.Name != absent.Name)) s = s with { Main = null };
        var pending = _pending is not null && (_pendingScreen != s.Name || Now - _pendingUtc > MenuTiming.ConfirmWindow) ? null : _pending;
        if (keep) _pending = pending;
        int i = _index.GetValueOrDefault(s.Name);
        if (_selected.TryGetValue(s.Name, out var sel) && targets.Select(t => t.Name).ToList().IndexOf(sel) is var byName and >= 0) i = byName;
        // the framed item is gone (Equip after putting the item on): the frame goes back to the item pressed
        // before it on this screen (the card put on), else to the nearest one, not to whatever has its number
        else if (Last is { Current: { } gone } was && was.Screen.Name == s.Name && targets.Count > 0
                 && targets.All(t => t.Name != gone.Name))
        {
            var g = gone.NavArea ?? gone.Area;
            var near = (_activated.TryGetValue(s.Name, out var pressed) ? targets.FirstOrDefault(t => t.Name == pressed) : null)
                ?? targets.Where(t => !t.IsScroll).MinBy(t => Math.Pow(t.Area.Cx - g.Cx, 2) + Math.Pow(t.Area.Cy - g.Cy, 2));
            if (near is not null)
            {
                i = targets.ToList().IndexOf(near);
                if (keep)
                {
                    _index[s.Name] = i;
                    _selected[s.Name] = near.Name;
                }
            }
        }
        int at = targets.Count == 0 ? 0 : Math.Clamp(i, 0, targets.Count - 1);
        return FramedIsMain(new MenuState(s, targets, at, pending, r.ScaleX, r.ScaleY) { Pixels = r.Pixels });
    }

    /// <summary>
    /// Choosing a profile, or one of a day's workouts: Y (held or the main button) takes the framed one, and the hints
    /// show it there (Y held opened the first profile while the frame was on the second, and MyWhoosh was closed and
    /// started again twice, 2026-12-01).
    /// </summary>
    static MenuState FramedIsMain(MenuState st) =>
        st.Current is { } framed && (st.Screen.Name == ScreenName.SelectProfile && framed.Name.StartsWith("profile ")
                                     || st.Screen.Name == ScreenName.CalendarDay && framed.Name.StartsWith("Load"))
            ? st with { Screen = st.Screen with { Main = framed } }
            : st;

    /// <summary>The item last pressed with "+" on each screen (the frame goes back to it when the item it is on vanishes).</summary>
    readonly Dictionary<string, string> _activated = [];

    /// <summary>Where each found item was last seen (screen, name), to keep it still while MyWhoosh animates it.</summary>
    readonly Dictionary<(string, string), Area> _steady = [];
    const int SteadyPx = 40;

    /// <summary>
    /// Found items keep their last place while they move only a little (MyWhoosh pulses some tiles: the hints would
    /// move and flicker with them); a bigger move (scrolling, a new layout) takes the new place (remembered if
    /// <paramref name="keep"/>).
    /// </summary>
    List<MenuTarget> Steady(string screen, IReadOnlyList<MenuTarget> found, bool keep)
    {
        var list = new List<MenuTarget>(found.Count);
        foreach (var t in found)
        {
            var key = (screen, t.Name);
            if (_steady.TryGetValue(key, out var was) && Near(was, t.Area)) { list.Add(t with { Area = was }); continue; }
            if (keep) _steady[key] = t.Area;
            list.Add(t);
        }
        return list;
    }

    static bool Near(Area a, Area b) =>
        Math.Abs(a.X - b.X) <= SteadyPx && Math.Abs(a.Y - b.Y) <= SteadyPx
        && Math.Abs(a.X + a.W - b.X - b.W) <= SteadyPx && Math.Abs(a.Y + a.H - b.Y - b.H) <= SteadyPx;

    /// <summary>Who presses through MyWhoosh by itself now (<see cref="Busy"/>), or null.</summary>
    volatile string? _busyWho;

    /// <summary>
    /// The bridge presses through MyWhoosh by itself (the auto setup: icon → Yes, tile → Pair): until the result is
    /// disposed the Click presses in menus are not done, so that none answers its question first (2026-12-01: "+" chose
    /// No in the OpenBikeControl question a quarter of a second before the bridge's Yes).
    /// </summary>
    public IDisposable Busy(string who)
    {
        _busyWho = who;
        return new BusyScope(this);
    }

    sealed class BusyScope(MenuNavigator nav) : IDisposable
    {
        public void Dispose() => nav._busyWho = null;
    }

    /// <summary>Does what <paramref name="key"/> means on the current screen; returns what happened, for the log.</summary>
    /// <param name="heldOn">
    /// The screen a held button was offered on: the engine fires a hold a while after the press, and when another screen
    /// shows by then the hold is not done there (a held B on the worlds opened a route).
    /// </param>
    public string Handle(MenuKey key, MenuScreen? heldOn = null)
    {
        string result;
        bool clicked;
        for (;;)
        {
            RaiseClicked();
            // the last press shows first (the auto setup's Pair: a "+" right after it pressed the list MyWhoosh was leaving)
            AwaitSettled();
            // Ride starts the chosen route: the framed one is chosen first. Moving on or back drops that choice
            if (key is MenuKey.Main or MenuKey.Activate or MenuKey.Right) AwaitChosen();
            else if (key is MenuKey.Up or MenuKey.Down or MenuKey.Next or MenuKey.Prev or MenuKey.Back) lock (_gate) _choosing = null;
            lock (_gate)
            {
                // moving the frame needs no new look at the screen when the last one is fresh: instant
                bool move = key is MenuKey.Up or MenuKey.Down or MenuKey.Left or MenuKey.Right or MenuKey.Next or MenuKey.Prev;
                // the last look is fresh (the watcher looks 4 times a second, and right after every click): no new capture
                bool pressedAgain = false;
                var s = Last is { Screen.IsMenu: true } && Now - _lastUtc < MenuTiming.Fresh
                    ? Last : ObserveLocked(out pressedAgain);
                // (that look pressed a lost press again: it shows first too)
                if (pressedAgain) continue;
                if (s is null || !s.Screen.IsMenu) return "not in a menu";
                if (!MyWhooshInFront) return $"not done: {foreground.ProcessName} is in front";
                if (_busyWho is { } busy) return $"not done: the {busy} is pressing";
                if (heldOn is not null && heldOn.Name != s.Screen.Name) return $"not done: held on {heldOn.Name}, now {s.Screen.Name}";
                _clicks = 0;
                _command = null;
                _via = null;
                _at = null;
                result = s.Screen.Obc is { } obc ? HandleObc(s, obc, key) : HandleTargets(s, key);
                clicked = _clicks > 0;
                // (a press first: an arrow may have pressed something too, a scroll strip or A confirming a question)
                if (clicked)
                {
                    Pressed(s.Screen.Name, _via, _at);
                    Last = Last is null ? null : Last with { Pending = _pending };
                }
                else
                {
                    // a bridge command (auto setup on the pause menu): where it should lead, though the bridge presses later
                    if (_via is { } via) Expect(s.Screen.Name, via);
                    if (move && s.Screen.Obc is null && _index.TryGetValue(s.Screen.Name, out var i))
                    {
                        Last = FramedIsMain(s with { Index = Math.Clamp(i, 0, Math.Max(0, s.Targets.Count - 1)), Pending = _pending });
                        _lastUtc = Now;
                    }
                    else ObserveLocked(out _);
                }
            }
            break;
        }
        Changed?.Invoke(Last);
        RaiseClicked();
        if (_command is { } command) CommandRequested?.Invoke(command);
        return result;
    }

    // ---- one step for every press into MyWhoosh

    /// <summary>A press on its way to the screen: the next press waits for it (<see cref="AwaitSettled"/>).</summary>
    sealed record Settling(string? From, DateTime Utc, bool MustLeave);
    Settling? _settling;
    /// <summary>The last look that counts: the screen's name and when.</summary>
    (string? Screen, DateTime Utc) _seen = (null, DateTime.MinValue);
    /// <summary>Where the press now being handled clicked (screen pixels), null for a press that is not a click.</summary>
    (int X, int Y)? _at;
    int _clickedToRaise;

    /// <summary>
    /// Every press into MyWhoosh ends here (a Click button's, the auto setup's, the finisher's, the pause menu's, a
    /// lost one pressed again): where it should lead is remembered, the last look is no longer fresh, the watcher is
    /// told to look often (<see cref="Clicked"/>, raised once out of the lock) and the next press waits until this one
    /// shows. Under the lock.
    /// </summary>
    /// <param name="via">What was pressed (an edge of the screen graph), null for MyWhoosh's focus moving.</param>
    /// <param name="at">Where it clicked, to press there again when it seems lost; null for other presses.</param>
    /// <param name="again">The same press again (it seemed lost): it is not pressed a third time.</param>
    void Pressed(string? from, string? via, (int X, int Y)? at, bool again = false)
    {
        var edge = from is null || via is null ? null : Expect(from, via);
        if (!again)
        {
            _lastPress = from is not null && at is { } p ? (from, p.X, p.Y) : null;
            _retried = false;
        }
        _lastUtc = DateTime.MinValue;
        // one that leads to another screen holds the next press until that shows; one that may stay, for a moment
        _settling = via is null ? null
            : new Settling(from, Now, edge is { } e && !e.To.Contains(from!) && !e.To.Contains(ScreenGraph.Closed));
        _clickedToRaise = 1;
    }

    void RaiseClicked()
    {
        if (Interlocked.Exchange(ref _clickedToRaise, 0) == 1) Clicked?.Invoke();
    }

    /// <summary>
    /// Waits (out of the lock) until the last press has shown: its screen left for another one when it leads away, or
    /// <see cref="MenuTiming.PressSettle"/> for one that may stay (a scroll, a tab), never longer than
    /// <see cref="MenuTiming.PressCap"/>.
    /// </summary>
    void AwaitSettled()
    {
        for (;;)
        {
            Settling? p;
            lock (_gate) p = _settling;
            if (p is null) return;
            var waited = Now - p.Utc;
            if (waited >= MenuTiming.PressCap || !MyWhooshInFront || (p.MustLeave ? LeftBy(p) : waited >= MenuTiming.PressSettle))
            {
                lock (_gate) if (ReferenceEquals(_settling, p)) _settling = null;
                return;
            }
            _clock.Sleep(MenuTiming.BurstStep);
        }
    }

    /// <summary>Another known screen shows than the one <paramref name="p"/> was pressed on (the watcher's look when recent, else a look now).</summary>
    bool LeftBy(Settling p)
    {
        (string? Screen, DateTime Utc) seen;
        lock (_gate) seen = _seen;
        if (seen.Utc <= p.Utc || Now - seen.Utc >= MenuTiming.BurstStep) seen = (Observe()?.Screen.Name, Now);
        return seen.Screen is { } name && name != p.From;
    }

    // ---- the screen graph: where the bridge is, where it was, what it expects after a press

    sealed record Expectation(ScreenEdge Edge, string From, string Via, DateTime Utc);
    readonly List<ScreenVisit> _history = [];
    Expectation? _expect;
    string? _via;
    DateTime _unknownSince = DateTime.MaxValue, _lastShot = DateTime.MinValue;
    bool _unknownShot;

    /// <summary>Saves a screenshot with a tag (set by the engine): a press led somewhere unexpected or unknown.</summary>
    public Action<string>? Snapshot { get; set; }

    /// <summary>The screens seen lately, oldest first (<see cref="Unknown"/> for one the bridge does not know).</summary>
    public IReadOnlyList<ScreenVisit> History { get { lock (_gate) return [.. _history]; } }

    /// <summary>What the last press should lead to, or null.</summary>
    public string? Expecting { get { lock (_gate) return _expect is { } e ? $"{string.Join(" / ", e.Edge.To)} (after {e.Via} on {e.From})" : null; } }

    /// <summary>The history's mark for "MyWhoosh closed or behind another window".</summary>
    public const string Away = "(MyWhoosh not in front)";

    /// <summary>The history's mark for a screen the bridge does not know.</summary>
    public const string Unknown = "unknown";

    /// <summary>
    /// MyWhoosh is not in front (closed, or another window): what was seen before does not lead to what comes next
    /// (its start screens are not "after" the last menu), and nothing is expected any more.
    /// </summary>
    public void NotInFront()
    {
        lock (_gate)
        {
            _expect = null;
            _unknownSince = DateTime.MaxValue;
            if (_history.Count == 0 || _history[^1].Screen == Away) return;
            _history.Add(new ScreenVisit(Away, Now, null));
            if (_history.Count > MenuTiming.HistoryLength) _history.RemoveAt(0);
        }
    }

    /// <summary>A press of <paramref name="via"/> on <paramref name="from"/>: remember where it should lead (its edge, or null).</summary>
    ScreenEdge? Expect(string from, string via)
    {
        var edge = ScreenGraph.Find(from, via);
        if (edge is null) { Log.Info($"screen graph: no edge for {via} on {from}"); _expect = null; return null; }
        _expect = edge.To.Contains(ScreenGraph.Closed) ? null : new Expectation(edge, from, via, Now);
        return edge;
    }

    /// <summary>Follows the screen in the history and the graph; true when it pressed a lost press again.</summary>
    bool Track(string? name)
    {
        var now = Now;
        string shown = name ?? Unknown;
        string? prev = _history.Count > 0 ? _history[^1].Screen : null;
        if (shown != prev)
        {
            string? via = _expect is { } x && x.From == prev ? x.Via : null;
            // entered anew: the frame starts on the first item, not where it was the last time (two lists share a
            // screen name, a tab is another screen); come back to, it stays (asked before the history moves on)
            if (name is not null && !CameBack(name, prev, via, now)) { _index.Remove(name); _selected.Remove(name); }
            _history.Add(new ScreenVisit(shown, now, via));
            if (_history.Count > MenuTiming.HistoryLength) _history.RemoveAt(0);
            Log.Info($"screen: {prev ?? "-"} -> {shown}{(via is null ? "" : $" (after {via})")}");
            _unknownSince = name is null ? now : DateTime.MaxValue;
            _unknownShot = false;
        }
        if (_expect is { } e)
        {
            if (name is not null && name != e.From)
            {
                if (!e.Edge.To.Contains(name)) Unexpected($"{e.Via} on {e.From} led to {name}, expected {string.Join(" / ", e.Edge.To)}", "unexpected");
                _expect = null;
            }
            else if (name == e.From && !_retried && !e.Edge.Slow && !e.Edge.To.Contains(e.From) && now - e.Utc > MenuTiming.LostPress
                     && _lastPress is { } lp && lp.Screen == e.From && MenuScreens.Named(e.From) is not { NoRetry: true } && MyWhooshInFront)
            {
                // MyWhoosh drops a click now and then (right after a screen change, or the first one after a pause)
                _retried = true;
                pointer.Click(lp.X, lp.Y);
                Log.Info($"screen graph: {e.Via} on {e.From} seems lost: pressed again");
                Pressed(e.From, e.Via, (lp.X, lp.Y), again: true);
                return true;
            }
            else if (now - e.Utc > (e.Edge.Slow ? MenuTiming.ExpectSlowWait : MenuTiming.ExpectWait))
            {
                if (name is null) Unexpected($"{e.Via} on {e.From} led to a screen the bridge does not know (expected {string.Join(" / ", e.Edge.To)})", "unknown");
                else if (!e.Edge.To.Contains(e.From)) Log.Info($"screen graph: {e.Via} on {e.From}: still on it");
                _expect = null;
            }
        }
        // a screen the bridge does not know right after a menu (a new popup or layout): one screenshot for it
        else if (name is null && !_unknownShot && now - _unknownSince > MenuTiming.UnknownShotAfter && _history.Count >= 2
                 && MenuScreens.Named(_history[^2].Screen) is { IsMenu: true } before)
        {
            _unknownShot = true;
            Unexpected($"a screen the bridge does not know after {before.Name}", "unknown");
        }
        return false;
    }

    /// <summary>Exits that go back to the screen the one left was opened from (a dialog's, settings', the device screen's).</summary>
    static readonly HashSet<string> BackLike = new(StringComparer.OrdinalIgnoreCase)
        { "back", "close", "Cancel", "Save", "Done", "Skip", "No", "Okay", "Next" };

    /// <summary>
    /// <paramref name="name"/> shows again rather than anew: <paramref name="prev"/> was left with a back-like exit (or
    /// its own back button), or <paramref name="name"/> showed a moment ago with only a short unknown screen since (a
    /// toast over it, a fade). Asked before the new screen joins the history.
    /// </summary>
    bool CameBack(string name, string? prev, string? via, DateTime now) =>
        via is not null && (BackLike.Contains(via) || MenuScreens.Named(prev)?.Back?.Name == via)
        || prev == Unknown && _history.Count >= 2 && _history[^2].Screen == name && now - _history[^1].Utc < MenuTiming.UnknownBlip;

    void Unexpected(string what, string tag)
    {
        Log.Warn($"screen graph: {what}");
        if (Snapshot is not { } shoot || Now - _lastShot < MenuTiming.ShotGap) return;
        _lastShot = Now;
        _ = Task.Run(() =>
        {
            try { shoot(tag); }
            catch (Exception ex) { Log.Warn($"screen graph: screenshot: {ex.Message}"); }
        });
    }

    // ---- the route list: MyWhoosh's focus only frames a card there, a click chooses it

    /// <summary>
    /// The focus moved in a list where a click chooses (<see cref="FocusChoice"/>): the framed card is clicked once it
    /// rests. <paramref name="At"/>: where the frame was in the last look (it is clicked when it stands still).
    /// </summary>
    sealed record Choosing(string Screen, DateTime Due, Area? At = null, int Clicks = 0);
    Choosing? _choosing;

    /// <summary>
    /// One look's step towards the framed card being the chosen one (<see cref="MenuTiming.ChooseAfter"/>): true when it
    /// clicked. Until 2026-12-30 only the frame moved, and Ride started the route shown before. Under the lock.
    /// </summary>
    bool ChooseFramed(ProbeReader r, MenuScreen? on)
    {
        if (_choosing is not { } c) return false;
        if (on is not null && on.Name != c.Screen || !ObcOn) { _choosing = null; return false; }
        if (_busyWho is not null || on?.Choice is not { } choice || choice.Framed(r) is not { } card)
        {
            if (Now - c.Due <= MenuTiming.ChosenShows) return false;
            Log.Info($"menu {c.Screen}: no framed card found to click");
            _choosing = null;
            return false;
        }
        if (c.At is not { } was || Math.Abs(was.Cy - card.Cy) > 2) { _choosing = c with { At = card }; return false; }
        if (Now < c.Due) return false;
        if (choice.Shown(r, card))
        {
            if (c.Clicks > 0) Log.Info($"menu {c.Screen}: the framed card is the chosen one now");
            _choosing = null;
            return false;
        }
        if (c.Clicks == 2)
        {
            Log.Info($"menu {c.Screen}: clicked the framed card twice, its name does not show as chosen");
            _choosing = null;
            return false;
        }
        var a = card.Scale(r.ScaleX, r.ScaleY);
        pointer.Click(a.Cx, a.Cy);
        Log.Info($"menu {c.Screen}: clicked the framed card at {a.Cx},{a.Cy}");
        _choosing = c with { Clicks = c.Clicks + 1, Due = Now + MenuTiming.ChosenShows };
        Pressed(c.Screen, null, null);
        return true;
    }

    /// <summary>Waits (out of the lock) until the framed card is the chosen one, if the focus has just moved.</summary>
    void AwaitChosen()
    {
        var until = Now + MenuTiming.ChooseCap;
        for (;;)
        {
            lock (_gate) if (_choosing is null) return;
            if (!MyWhooshInFront) return;
            if (Now >= until) { lock (_gate) _choosing = null; return; }
            Observe();
            _clock.Sleep(MenuTiming.BurstStep);
        }
    }

    string HandleObc(MenuState s, ObcNav obc, MenuKey key)
    {
        // up and down in the list: the framed card is clicked once the focus rests (with the focus moved off the list by
        // →, the frame stays on the chosen card and nothing is clicked)
        if (s.Screen.Choice is not null && key is MenuKey.Up or MenuKey.Down or MenuKey.Next or MenuKey.Prev)
            _choosing = new Choosing(s.Screen.Name, Now + MenuTiming.ChooseAfter);
        switch (key)
        {
            // MyWhoosh moves its own focus: the arrows go straight to it
            case MenuKey.Up: return Tap(0x10, "up");
            case MenuKey.Down: return Tap(0x11, "down");
            case MenuKey.Left: return Tap(0x12, "left");
            case MenuKey.Right: return Tap(0x13, "right");
            case MenuKey.Next: return Tap(obc.Next, "next");
            case MenuKey.Prev: return Tap(obc.Prev, "previous");
            // a framed card that is not the chosen one is clicked: only a click is known to choose it
            case MenuKey.Activate when s.Screen.Choice is { } choice && new ProbeReader(screen) is var r
                                       && choice.Framed(r) is { } card && !choice.Shown(r, card):
                return Click(s, new MenuTarget("route (framed)", card));
            case MenuKey.Activate: _via = "select"; return Tap(obc.Select, "select");
            case MenuKey.Back: return s.Screen.Back is { } back ? Click(s, back) : "no back here";
            case MenuKey.Cancel: return "nothing asked here";
            // the screen's own holds only (none of them asks first: a question needs the bridge's frame)
            case MenuKey.HoldZ or MenuKey.HoldA or MenuKey.HoldB: return Held(s, key);
            default: return s.Screen.Main is { } main ? Click(s, main) : Tap(obc.Select, "select");
        }

        string Tap(byte id, string what)
        {
            if (obcTap is null) return "OpenBikeControl is off";
            obcTap(id);
            _clicks++;   // a press into MyWhoosh like a click: "select" opens a world or a route
            return $"{what} (OpenBikeControl 0x{id:X2})";
        }
    }

    string HandleTargets(MenuState s, MenuKey key)
    {
        string name = s.Screen.Name;
        // a held button asked first (closing MyWhoosh): its other button confirms, any other cancels
        if (_pending is { ConfirmWith: { } confirmKey } held)
        {
            _pending = null;
            bool valid = _pendingScreen == name && Now - _pendingUtc <= MenuTiming.ConfirmWindow;
            if (valid && key == confirmKey)
            {
                if (held.Command is not { } confirmed) return Click(s, held);
                _command = confirmed; _via = confirmed;
                return $"command {confirmed}";
            }
            if (valid) return $"{held.Name}: cancelled";
        }
        switch (key)
        {
            case MenuKey.Up or MenuKey.Down or MenuKey.Left or MenuKey.Right:
            {
                var next = s.Neighbor(key);
                // at the edge of a list, pressing on scrolls it and the frame stays at the edge (on the card that comes
                // into view there): no stop on the scroll item, keep pressing to keep scrolling
                var nearest = s.Neighbor(key, scrollStrips: true);
                if (ScrollItem(s, key) is { } scroll && s.Current is { } edge && !IsScroll(edge) && (nearest is null || nearest == scroll))
                {
                    _pending = null;
                    // the last press scrolled the same way and the list did not move: it is at its end, go on past the
                    // scroll strip (the tabs above the event list and the garage). Looked at no sooner than
                    // MenuTiming.PressSettle after that scroll (AwaitSettled): a quick second press saw a list that
                    // had not started to move yet
                    string look = ListLook(s, scroll);
                    if (_lastScroll is { } ls && ls.Screen == name && ls.Item == scroll.Name && Now - ls.Utc < MenuTiming.ScrollWindow
                        && SameLook(ls.Look, look))
                    {
                        _lastScroll = null;
                        var beyond = (s with { Index = s.Targets.ToList().IndexOf(scroll) }).Neighbor(key);
                        if (beyond is null || IsScroll(beyond)) return $"{scroll.Name}: the list is at its end";
                        _index[name] = s.Targets.ToList().IndexOf(beyond);
                        _selected[name] = beyond.Name;
                        return $"-> {beyond.Name} (the list is at its end)";
                    }
                    _lastScroll = (name, scroll.Name, Now, look);
                    _via = scroll.Name;
                    return $"{Act(s, scroll)} (frame stays on {edge.Name})";
                }
                if (next is not { } to) return $"nothing {key.ToString().ToLowerInvariant()} of {s.Current?.Name ?? "-"}";
                int ti = s.Targets.ToList().IndexOf(to);
                _index[name] = ti;
                _selected[name] = to.Name;
                _pending = null;
                return $"-> {to.Name}";
            }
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
                    _pending = cur; _pendingScreen = name; _pendingUtc = Now;
                    return $"press again to {cur.Name}";
                }
                _pending = null;
                _via = cur.Name;
                if (cur.NavArea is null) _activated[name] = cur.Name;   // (not Equip itself: it is the one that vanishes)
                return Act(s, cur);
            case MenuKey.Back:
                _pending = null;
                return s.Screen.Back is { } back ? Click(s, back) : "no back here";
            case MenuKey.HoldZ or MenuKey.HoldA or MenuKey.HoldB:
                return Held(s, key);
            case MenuKey.Cancel:
                return "nothing asked here";   // (a question was answered above)
            default:
                _pending = null;
                // (choosing a profile or a day's workout: the main button is the framed one, FramedIsMain)
                return s.Screen.Main is { } main ? Click(s, main) : "no main button here";
        }
    }

    /// <summary>Holding Z, A or B: the screen's shortcut for it, a bridge command, or a question first; nothing where it has none.</summary>
    string Held(MenuState s, MenuKey key)
    {
        _pending = null;
        if (s.Screen.Hold(key) is not { } shortcut) return "nothing on that hold here";
        // a held button that asks first (closing MyWhoosh, save and exit): its other button confirms
        if (shortcut.ConfirmWith is { } other)
        {
            _pendingScreen = s.Screen.Name; _pendingUtc = Now; _pending = shortcut;   // the time first: AwaitsConfirm reads them without the lock
            string letter = other switch { MenuKey.Up => "Y", MenuKey.Left => "Z", MenuKey.Right => "A", MenuKey.Down => "B", _ => "+" };
            return $"{shortcut.Name}: press {letter} to confirm";
        }
        if (shortcut.Command is { } cmd) { _command = cmd; _via = cmd; return $"command {cmd}"; }
        return Click(s, shortcut);
    }

    /// <summary>Does what pressing <paramref name="t"/> means: an OpenBikeControl press, a slider drag, the wheel or a click.</summary>
    string Act(MenuState s, MenuTarget t)
    {
        if (t.Obc is { } press && (ObcOn || t.Wheel is null)) return Tap(press);
        if (t.Slider is { } slider) return MoveSlider(s, t, slider);
        if (t.Wheel is { } notches)
        {
            var at = (t.WheelAt ?? t.Area).Scale(s.ScaleX, s.ScaleY);
            pointer.Wheel(at.Cx, at.Cy, notches);
            _clicks++;
            return $"{t.Name}: wheel {notches}";
        }
        return Click(s, t);
    }

    (string Screen, string Item, DateTime Utc, string Look)? _lastScroll;

    /// <summary>
    /// Colours along one line through the list (a column for a list that scrolls up and down, a row for one that scrolls
    /// sideways), away from what moves by itself (the events' "Starts in" timers, the featured carousel): the same after
    /// a scroll = the list is at its end.
    /// </summary>
    string ListLook(MenuState s, MenuTarget scroll)
    {
        var items = s.Targets.Where(t => !IsScroll(t) && s.Screen.Back != t).Select(t => t.Area).ToList();
        if (items.Count == 0) return "";
        var band = scroll.WheelAt ?? scroll.Area;
        bool vertical = scroll.Name is "scroll down" or "scroll up";
        int y0 = items.Min(a => a.Y), y1 = items.Max(a => a.Y + a.H), x0 = items.Min(a => a.X), x1 = items.Max(a => a.X + a.W);
        var r = new ProbeReader(screen);
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i <= 24; i++)
        {
            int x = vertical ? band.X + band.W / 4 : x0 + (x1 - x0) * i / 25;
            int y = vertical ? y0 + (y1 - y0) * i / 25 : band.Cy;
            sb.Append((r.Rgb(x, y, 2) >> 4) & 0x0F0F0F).Append(',');   // coarse: a little noise is the same
        }
        return sb.ToString();
    }

    /// <summary>At most two of the samples differ (our own pointer leaves a hover glow where the wheel turned).</summary>
    static bool SameLook(string a, string b)
    {
        var x = a.Split(','); var y = b.Split(',');
        return x.Length == y.Length && x.Zip(y).Count(p => p.First != p.Second) <= 2;
    }

    /// <summary>The screen's scroll item for a direction ("scroll &gt;", "&lt; scroll", "scroll down", "scroll up"), or null.</summary>
    static MenuTarget? ScrollItem(MenuState s, MenuKey key) => s.Targets.FirstOrDefault(t => t.Name == MenuTarget.ScrollStrip(key));

    static bool IsScroll(MenuTarget t) => t.IsScroll;


    string Tap(ObcPress press)
    {
        if (obcTap is null) return "OpenBikeControl is off";
        for (int i = 0; i < press.Times; i++)
        {
            obcTap(press.Id);
            _clock.Sleep(MenuTiming.ObcTapGap);
        }
        _clicks++;
        // (MyWhoosh drops its OpenBikeControl connection when the bridge restarts: pause, hold A brings it back)
        return $"OpenBikeControl 0x{press.Id:X2} x{press.Times}{(ObcOn ? "" : " (MyWhoosh is not connected to OpenBikeControl: it does not hear it)")}";
    }

    /// <summary>The filled part of a slider's track, up to the handle.</summary>
    const int SliderTrackDark = 100;

    /// <summary>Finds the slider's handle (the dark run on its track ends at the handle's right edge) and drags it by the step.</summary>
    string MoveSlider(MenuState s, MenuTarget t, SliderMove slider)
    {
        var r = new ProbeReader(screen);
        int x0 = MenuScreens.SliderLeft - MenuScreens.SliderHandleHalf - 20, x1 = MenuScreens.SliderRight + MenuScreens.SliderHandleHalf + 20;
        var row = r.Row(slider.Y, x0, x1);
        int right = -1;
        for (int i = 0; i < row.Length; i++)
            if (Rgb.IsDark(row[i], SliderTrackDark)) right = x0 + i;
        if (right < 0) return $"{t.Name}: slider handle not found";
        double perPercent = (MenuScreens.SliderRight - MenuScreens.SliderLeft) / 100.0;
        int from = right - MenuScreens.SliderHandleHalf;
        double target = slider.To is { } pct ? MenuScreens.SliderLeft + pct * perPercent : from + slider.Step * perPercent;
        int to = Math.Clamp((int)Math.Round(target), MenuScreens.SliderLeft, MenuScreens.SliderRight);
        int y = (int)Math.Round(slider.Y * s.ScaleY);
        pointer.Drag((int)Math.Round(from * s.ScaleX), y, (int)Math.Round(to * s.ScaleX), y, (int)MenuTiming.SliderDrag.TotalMilliseconds);
        _clicks++;
        int before = (int)Math.Round((from - MenuScreens.SliderLeft) / perPercent), after = (int)Math.Round((to - MenuScreens.SliderLeft) / perPercent);
        return $"{t.Name}: {before} -> {after} %";
    }

    int _clicks;

    /// <summary>The last click into MyWhoosh (screen pixels), to press it again when it seems lost.</summary>
    (string Screen, int X, int Y)? _lastPress;
    bool _retried;

    string Click(MenuState s, MenuTarget t)
    {
        var a = s.OnScreen(t);
        pointer.Click(a.Cx, a.Cy);
        if (t.Twice) { _clock.Sleep(MenuTiming.TabClickGap); pointer.Click(a.Cx, a.Cy); }
        _at = (a.Cx, a.Cy);
        _clicks++;
        _via = t.Name;
        if (t.Name == MenuScreens.CloseMyWhoosh) MyWhooshClosing?.Invoke();
        return $"clicked {t.Name} at {a.Cx},{a.Cy}";
    }

    /// <summary>Reads the screen now (one capture) with <paramref name="read"/>.</summary>
    public T Read<T>(Func<ProbeReader, T> read)
    {
        lock (_gate) return read(new ProbeReader(screen));
    }

    /// <summary>The screen the bridge last saw (where a press of its own is pressed), or null.</summary>
    string? Here => _history.Count > 0 ? _history[^1].Screen : null;

    /// <summary>Clicks the middle of <paramref name="t"/> if MyWhoosh is in front (after the last press has shown).</summary>
    public bool ClickAt(MenuTarget t)
    {
        AwaitSettled();
        lock (_gate)
        {
            if (!MyWhooshInFront) return false;
            var r = new ProbeReader(screen);
            var a = t.Area.Scale(r.ScaleX, r.ScaleY);
            pointer.Click(a.Cx, a.Cy);
            Log.Info($"menu: clicked {t.Name} at {a.Cx},{a.Cy}");
            Pressed(Here, t.Name, (a.Cx, a.Cy));
        }
        if (t.Name == MenuScreens.CloseMyWhoosh) MyWhooshClosing?.Invoke();
        RaiseClicked();
        return true;
    }

    /// <summary>
    /// Presses an item as "+" would: its OpenBikeControl button where it has one (LEVEL UP takes no clicks), else a
    /// click on its middle; false when MyWhoosh is not in front.
    /// </summary>
    public bool PressItem(MenuTarget t)
    {
        if (t.Obc is not { } obc) return ClickAt(t);
        AwaitSettled();
        lock (_gate)
        {
            if (!MyWhooshInFront) return false;
            Log.Info($"menu: {t.Name}: {Tap(obc)}");
            Pressed(Here, t.Name, null);
        }
        RaiseClicked();
        return true;
    }

    /// <summary>In a ride: clicks MyWhoosh's Menu button (opens the pause menu). False when not riding.</summary>
    public bool OpenRideMenu()
    {
        AwaitSettled();
        lock (_gate)
        {
            var s = Recognize();
            if (s?.Screen != MenuScreens.Ride || s.Screen.Main is not { } menu || !MyWhooshInFront) return false;
            Click(s, menu);
            Pressed(s.Screen.Name, menu.Name, _at);
        }
        Changed?.Invoke(Last);
        RaiseClicked();
        return true;
    }

    /// <summary>For the control port: the screen, its items and the selected one.</summary>
    public string Describe()
    {
        var s = Recognize();
        if (s is null) return "screen: unknown" + Trail();
        var items = s.Targets.Select((t, i) => i == s.Index && s.Screen.Obc is null ? $"[{t.Name}]" : t.Name);
        return $"screen: {s.Screen.Name}{(s.Screen.Obc is not null ? " (MyWhoosh focus, OpenBikeControl)" : "")}; items: {string.Join(", ", items)}" +
               $"; Z: {s.Screen.Back?.Name ?? "-"}; Y: {s.Screen.Main?.Name ?? "-"}{(s.Pending is { } p ? $"; waiting to confirm: {p.Name}" : "")}" +
               Trail();
    }

    /// <summary>Where the bridge was and what it expects, for the control port.</summary>
    string Trail()
    {
        var past = History.Reverse().Skip(1).Take(5).Select(v => v.Via is null ? v.Screen : $"{v.Screen} (after {v.Via})");
        var now = History.LastOrDefault();
        return $"\ncame from: {string.Join(" <- ", past)}{(now?.Via is { } via ? $" (here after {via})" : "")}" +
               $"\nexpecting: {Expecting ?? "-"}";
    }
}

/// <summary>What the bridge sees on the screen: the MyWhoosh screen (if known) and junction tiles.</summary>
public sealed record ScreenState(MenuState? Menu, IReadOnlyList<JunctionTile> Tiles, bool MyWhooshInFront, DateTime Utc)
{
    public static readonly ScreenState Empty = new(null, [], false, DateTime.MinValue);
    public bool InMenu => MyWhooshInFront && Menu?.Screen.IsMenu == true;
    public bool InRide => MyWhooshInFront && Menu?.Screen == MenuScreens.Ride;
    public bool Fresh => DateTime.UtcNow - Utc < MenuTiming.StateFresh;
    /// <summary>A workout starts from this menu screen (<see cref="ScreenGraph.WorkoutAhead"/>): the hints show its start mode.</summary>
    public bool WorkoutAhead { get; init; }
}

/// <summary>
/// Looks at the screen four times a second while MyWhoosh is in front (menus, junction tiles), and every 40 ms after a
/// click or a scroll until the screen has settled: the frame then shows on the new screen as soon as its animation ends.
/// </summary>
public sealed class ScreenWatcher
{
    readonly MenuNavigator _menus;
    readonly JunctionChooser _junctions;
    readonly TimeSpan _period;

    public ScreenWatcher(MenuNavigator menus, JunctionChooser junctions, TimeSpan? period = null)
    {
        _menus = menus;
        _junctions = junctions;
        _period = period ?? MenuTiming.WatchPeriod;
        _menus.Changed += m => Publish(State with { Menu = m, Utc = DateTime.UtcNow });
        // after a click MyWhoosh animates to the next screen: look often while it does, until the same screen (and
        // item) has shown four times running, for at most 1.5 s (a newer click starts over)
        _menus.Clicked += () =>
        {
            int burst = Interlocked.Increment(ref _burst);
            _ = Task.Run(async () =>
            {
                var until = DateTime.UtcNow + MenuTiming.BurstFor;
                string? last = null;
                int same = 0;
                while (DateTime.UtcNow < until && burst == Volatile.Read(ref _burst))
                {
                    await Task.Delay(MenuTiming.BurstStep);
                    try
                    {
                        var st = Look();
                        string now = $"{st.Menu?.Screen.Name}|{st.Menu?.Current?.Name}|{st.Menu?.Targets.Count}";
                        same = now == last && st.Menu is not null ? same + 1 : 0;
                        last = now;
                        if (same >= MenuTiming.BurstSame) break;
                    }
                    catch (Exception ex) { Log.Warn($"screen watcher: {ex.Message}"); break; }
                }
            });
        };
    }

    int _burst;

    public ScreenState State { get; private set; } = ScreenState.Empty;
    public event Action<ScreenState>? Changed;

    void Publish(ScreenState s)
    {
        s = s with { WorkoutAhead = s.InMenu && ScreenGraph.WorkoutAhead(s.Menu, _menus.History) };
        State = s;
        Changed?.Invoke(s);
    }

    /// <summary>One look at the screen (also used right before acting on a button).</summary>
    public ScreenState Look()
    {
        if (!_menus.MyWhooshInFront)
        {
            _menus.NotInFront();
            Publish(ScreenState.Empty with { Utc = DateTime.UtcNow });
            return State;
        }
        var menu = _menus.Observe();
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
