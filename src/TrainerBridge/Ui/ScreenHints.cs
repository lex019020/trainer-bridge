using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ui;

/// <summary>A round badge with a Click letter, in screen pixels; optional text next to it; <see cref="Hold"/>: the
/// button must be held (an arc around the badge).</summary>
readonly record struct HintBadge(int X, int Y, int Diameter, string Letter, Color Color, bool Dim, string? Label = null, bool Hold = false)
{
    /// <summary>Radius including the hold arc.</summary>
    public int Outer => Diameter / 2 + (Hold ? 7 : 0);
}

/// <summary>
/// Shows which Click button does what on the screen: at a junction a badge with the letter on each tile's top edge;
/// in a MyWhoosh menu a frame around the selected item (A presses it, "+"/B move it) and badges on the back (Z) and
/// main (Y) buttons. Driven by <see cref="ScreenWatcher"/>.
/// </summary>
sealed class ScreenHints : IDisposable
{
    readonly Dictionary<TurnDirection, string> _letters = [];
    readonly Dictionary<string, Color> _colors = new(StringComparer.OrdinalIgnoreCase);
    readonly bool _junctions, _menus;
    readonly HintForm _form;
    readonly FrameForm _frame;

    public ScreenHints(BridgeConfig cfg, IScreen? screen = null)
    {
        _screen = cfg.HintsInCaptures ? null : screen;   // the frame must not see itself
        _ui = SynchronizationContext.Current;
        _junctions = cfg.JunctionClicks && cfg.JunctionHints;
        _menus = cfg.MenuNavigation;
        foreach (var (letter, text) in cfg.ClickButtonColors) _colors[letter] = ParseColor(text);
        _form = new HintForm(excludeFromCapture: !cfg.HintsInCaptures, frameColor: ColorOf("A"));
        _frame = new FrameForm(ColorOf("A"), excludeFromCapture: !cfg.HintsInCaptures);
        foreach (var (letter, dirText) in cfg.ClickJunction)
            if (Enum.TryParse<TurnDirection>(dirText, ignoreCase: true, out var d)) _letters.TryAdd(d, letter.ToUpperInvariant());
        if (_screen is not null && _ui is not null) new Thread(LiveOutline) { IsBackground = true, Name = "live outline" }.Start();
    }

    // ---- the live outline: the framed button is watched about 30 times a second; when MyWhoosh animates it (it grows
    // under the pointer, pulses, shifts a little) its outline is found again and the frame follows it
    readonly IScreen? _screen;
    readonly SynchronizationContext? _ui;
    readonly object _liveLock = new();
    (Area Area, Shape Shape, string Screen, Point Origin, int Version)? _live;
    int _liveVersion;
    volatile bool _disposed;

    void Watch(Area? area, Shape? shape, string? screen, Point origin)
    {
        lock (_liveLock)
        {
            if (area is not { } a || shape is not { } s || screen is null) { _live = null; return; }
            // the same button looked at again: keep watching it (its outline from the new look)
            if (_live is { } was && was.Area == a && was.Screen == screen) { _live = was with { Shape = s, Origin = origin }; return; }
            _live = (a, s, screen, origin, ++_liveVersion);
        }
    }

    void LiveOutline()
    {
        long lastSum = -1;
        int lastVersion = -1;
        while (!_disposed)
        {
            Thread.Sleep(33);
            (Area Area, Shape Shape, string Screen, Point Origin, int Version)? live;
            lock (_liveLock) live = _live;
            if (live is not { } w) { lastSum = -1; continue; }
            try
            {
                // the button with room around it (more than the finder's own margin: no false screen edges)
                var (sw, sh) = _screen!.Size;
                var s = w.Shape.Offset(-w.Origin.X, -w.Origin.Y);
                int x0 = Math.Max(0, Math.Min(s.X, w.Area.X) - 56), y0 = Math.Max(0, Math.Min(s.Y, w.Area.Y) - 56);
                int x1 = Math.Min(sw, Math.Max(s.Right, w.Area.X + w.Area.W) + 56), y1 = Math.Min(sh, Math.Max(s.Bottom, w.Area.Y + w.Area.H) + 56);
                if (x1 - x0 < 16 || y1 - y0 < 16) continue;
                var px = _screen.Capture(x0, y0, x1 - x0, y1 - y0, out int stride);
                long sum = 0;
                for (int i = 0; i < px.Length; i += 28) sum = sum * 31 + px[i];
                if (sum == lastSum && w.Version == lastVersion) continue;
                bool first = w.Version != lastVersion;
                (lastSum, lastVersion) = (sum, w.Version);
                if (first) continue;    // the look that placed the frame saw this already
                var rel = new Area(w.Area.X - x0, w.Area.Y - y0, w.Area.W, w.Area.H);
                if (ShapeFinder.Find(px, stride, x1 - x0, y1 - y0, rel) is not { } found) continue;
                var moved = found.Offset(x0 + w.Origin.X, y0 + w.Origin.Y);
                if (moved == w.Shape) continue;
                lock (_liveLock) if (_live?.Version == w.Version) _live = w with { Shape = moved };
                _ui!.Post(_ =>
                {
                    lock (_liveLock) if (_live?.Version != w.Version) return;
                    _frame.SetShape(moved, w.Screen, glideMs: 45);
                }, null);
            }
            catch (Exception ex) { Log.Warn($"live outline: {ex.Message}"); Thread.Sleep(1000); }
        }
    }

    public static Color ParseColor(string? text)
    {
        try { if (!string.IsNullOrWhiteSpace(text)) return ColorTranslator.FromHtml(text); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { Log.Warn($"hints: bad colour '{text}'"); }
        return Color.FromArgb(60, 60, 70);
    }

    Color ColorOf(string letter) => _colors.TryGetValue(letter, out var c) ? c
        : Arrows.Contains(letter) && _colors.TryGetValue("Arrows", out var a) ? a
        : Color.FromArgb(160, 164, 170);

    /// <summary>The left Click's arrow buttons as they are drawn on badges.</summary>
    static readonly string[] Arrows = ["↑", "←", "→", "↓"];

    ScreenState _last = ScreenState.Empty;
    LaunchStage _launch;
    bool _suppressed;

    /// <summary>The left Click is in use: its arrows move the frame and "−" goes back (badges instead of Y/Z/A/B).</summary>
    public Func<bool> LeftInUse { get; set; } = () => false;
    /// <summary>Lines added to the legend: a puck reconnecting after its RESET (the gear window is hidden in menus).</summary>
    public Func<IReadOnlyList<string>> Notices { get; set; } = () => [];

    /// <summary>Call on the UI thread: draw the last screen again (a puck's state or the left Click changed).</summary>
    public void Refresh() => Show(_last);

    /// <summary>Call on the UI thread: nothing on the screen (MyWhoosh is closing after the bridge pressed its power button).</summary>
    public void Suppress(bool on)
    {
        if (_suppressed == on) return;
        _suppressed = on;
        Show(_last);
    }

    /// <summary>Call on the UI thread.</summary>
    public void Show(ScreenState st)
    {
        _last = st;
        try { ShowHints(st); }
        catch (Exception ex) { Log.Warn($"hints: {ex.Message}"); }
    }

    /// <summary>Call on the UI thread: the offer to start MyWhoosh (shown in the middle of the screen until it ends).</summary>
    public void ShowLaunch(LaunchStage stage)
    {
        _launch = stage;
        Show(_last);
    }

    void ShowHints(ScreenState st)
    {
        var origin = Screen.PrimaryScreen!.Bounds.Location; // state is in primary-screen pixels
        var badges = new List<HintBadge>();
        Shape? frame = null;
        Rectangle? panel = null;
        if (_suppressed && _launch == LaunchStage.None) { }   // MyWhoosh is closing: nothing
        else if (_launch != LaunchStage.None)
        {
            var bounds = Screen.PrimaryScreen!.Bounds;
            double sx = bounds.Width / (double)MenuScreens.Width, sy = bounds.Height / (double)MenuScreens.Height;
            var legend = _launch switch
            {
                LaunchStage.Offer => new List<(string, string, bool)> { ("", "MyWhoosh is closed.", false), ("", "Hold:", false), ("Y", "Start MyWhoosh", true) },
                LaunchStage.Confirm => [("A", "Confirm: Start MyWhoosh", false), ("", "Any other button cancels", false)],
                // the left puck's pad as a diamond of arrows: which Click, at a glance
                LaunchStage.ZwiftPress => [(Diamond, "Press the left Click now", false)],
                LaunchStage.ZwiftDone => [("", "The left Click is enabled:", false), ("", "Zwift closes", false)],
                _ => [("", "The Zwift app enables the left Click,", false), ("", "then MyWhoosh starts.", false), ("", "Zwift is starting: wait", false)],
            };
            // the press now is the one thing to see: big, in the middle (the game needs nothing else from the rider), on a
            // pulsing panel (HintForm.SetAlert); the other Zwift steps near the top: the launcher's start button (found by
            // its words) is in the middle
            bool alert = _launch == LaunchStage.ZwiftPress;
            var place = _launch is LaunchStage.Zwift or LaunchStage.ZwiftDone ? new LegendPlace(MenuScreens.Width / 2, MenuScreens.Height / 9)
                : new LegendPlace(MenuScreens.Width / 2, MenuScreens.Height / 2);
            int d = alert ? Math.Max(56, (int)(84 * sy)) : Math.Max(32, (int)(44 * sy));
            panel = Legend(legend, place, origin, sx, sy, d, badges, arrows: alert);
            _form.SetAlert(alert);
        }
        else if (_junctions && st.MyWhooshInFront && st.Tiles.Count > 0)
            foreach (var t in st.Tiles.Where(t => _letters.ContainsKey(t.Direction)))
            {
                var l = _letters[t.Direction];
                badges.Add(new HintBadge(t.Badge.X + origin.X, t.Badge.Y + origin.Y, t.Badge.Diameter, l, ColorOf(l), t.Selected));
            }
        else if (_menus && st.InMenu && st.Menu is { } m)
            (frame, panel) = MenuHints(m, origin, badges);
        else if (_menus && st.InRide && st.Menu is { Screen.Main: { } menuButton } ride)
        {
            // in a ride holding Y opens the pause menu through MyWhoosh's Menu button: a held-Y badge on its left edge,
            // left of the word (the gear window sits right above the button)
            var a = ride.OnScreen(menuButton);
            int d = Math.Max(28, (int)(32 * ride.ScaleY));
            var badge = new HintBadge(0, origin.Y + a.Cy, d, "Y", ColorOf("Y"), false, Hold: true);
            badges.Add(badge with { X = origin.X + Math.Max(a.X, badge.Outer + 2) });
        }
        if (_launch != LaunchStage.ZwiftPress) _form.SetAlert(false);
        _frame.SetShape(frame, st.Menu?.Screen.Name);
        Watch(frame is null ? null : _frameArea, frame, st.Menu?.Screen.Name, origin);
        _form.SetHints(badges, null, panel);
        if (frame is not null) _form.Raise();   // the badges over the frame
    }

    /// <summary>
    /// Menu hints: "+" on the selected item (frame) presses it; Y/Z/A/B on the items above/left/right/below show where
    /// the frame goes; held buttons (an arc around the badge): "+" on the back button, Y on the main button; a legend
    /// with words where the screen has room for it.
    /// </summary>
    (Shape? Frame, Rectangle? Panel) MenuHints(MenuState m, Point origin, List<HintBadge> badges)
    {
        int d = Math.Max(32, (int)(44 * m.ScaleY));
        int small = d * 4 / 5;
        Rectangle R(MenuTarget t) { var a = m.OnScreen(t); return new Rectangle(a.X + origin.X, a.Y + origin.Y, a.W, a.H); }
        Shape? frame = null;
        var screen = Screen.PrimaryScreen!.Bounds;
        var legend = new List<(string Letter, string Text, bool Hold)>();
        bool obc = m.Screen.Obc is not null;
        // with the left Click its arrows move the frame and "−" goes back (Y/Z/A/B and "+" held still do, unadvertised)
        bool left = LeftInUse();

        if (!obc && m.Current is { } cur)
        {
            // the button's real outline where it can be told from its surroundings, else its area slightly rounded
            var a = m.OnScreen(cur);
            // (a slider's preset or step is a point on its track: a circle there, not the piece of track the finder sees)
            var shape = (cur.Slider is not null ? PointShape(a) : m.Pixels?.ShapeOf(a) ?? FallbackShape(a)).Offset(origin.X, origin.Y);
            frame = shape;
            _frameArea = a;
            // "+" sits on the ring at its top left corner
            float rm = _frame.RingMiddle, cr = shape.TopLeft + rm;
            int bx = (int)Math.Round(shape.X - rm + cr * (1 - Math.Sqrt(0.5))), by = (int)Math.Round(shape.Y - rm + cr * (1 - Math.Sqrt(0.5)));
            string? label = m.Pending == cur ? $"+ again: {Nice(cur.Name)}" : null;
            badges.Add(new HintBadge(bx, by, d, "+", ColorOf("+"), false, label));
            // where each arrow button takes the frame
            var marked = new Dictionary<MenuTarget, int>();
            bool anyArrow = false;
            var moves = left
                ? new[] { ("↑", MenuKey.Up), ("←", MenuKey.Left), ("→", MenuKey.Right), ("↓", MenuKey.Down) }
                : [("Y", MenuKey.Up), ("Z", MenuKey.Left), ("A", MenuKey.Right), ("B", MenuKey.Down)];
            foreach (var (letter, dir) in moves)
            {
                // (no letter where that press scrolls the list: the frame stays and the list moves)
                if (m.Scrolls(dir)) continue;
                if (m.Neighbor(dir) is not { } to) continue;
                anyArrow = true;
                var r = R(to);
                int k = marked.GetValueOrDefault(to);
                marked[to] = k + 1;
                badges.Add(new HintBadge(r.Left + small / 2 + 4 + k * (small + 4), r.Top + small / 2 + 4, small, letter, ColorOf(letter), false));
            }
            if (anyArrow) legend.Add((Diamond, "Move", false));
            // scroll items, slider steps and buying say what they do; ordinary items just get pressed
            bool special = cur.Obc is not null || cur.Slider is not null || cur.Wheel is not null || cur.Confirm;
            // (a screen with one item says what "+" does: Claim, Close)
            legend.Add(("+", m.Pending == cur ? "Again: " + Nice(cur.Name) : special || m.Targets.Count == 1 ? Nice(cur.Name) : "Press", false));
        }
        else if (obc)
        {
            // MyWhoosh shows its own focus here (bigger card / yellow frame): the arrows move it
            legend.Add((Diamond, "Browse", false));
            legend.Add(("+", "Select", false));
        }

        // held buttons: back ("+") and the shortcuts of this screen (Y: the main button)
        // one button per action: where back and the main button are the same (Resume Ride, close) only Y is shown, and
        // on a screen with a single item (LEVEL UP's Claim, the reward's close) holds that do what "+" does are left out
        var holds = new List<(string Letter, MenuTarget Target, string Text)>();
        if (m.Screen.Back is { } back && m.Screen.Main?.Name != back.Name)
        {
            if (left)
            {
                // the left Click's "−" goes back with a short press
                var br = R(back);
                badges.Add(new HintBadge(br.Right, br.Top, d, "−", ColorOf("−"), false));
                legend.Add(("−", "Back", false));
            }
            else holds.Add(("+", back, "Back"));
        }
        foreach (var (letter, key) in new[] { ("Y", MenuKey.Main), ("Z", MenuKey.HoldZ), ("A", MenuKey.HoldA), ("B", MenuKey.HoldB) })
            if (m.Screen.Hold(key) is { } t) holds.Add((letter, t, Nice(t.Name)));
        if (m.Targets.Count == 1 && !obc) holds.RemoveAll(h => h.Target.Name == m.Targets[0].Name);
        foreach (var (letter, t, text) in holds)
        {
            var r = R(t);
            int x = r.Right - holds.TakeWhile(h => h.Target != t || h.Letter != letter).Count(h => h.Target == t) * (d + 14);
            badges.Add(new HintBadge(x, r.Top, d, letter, ColorOf(letter), false, Hold: true));
        }
        if (holds.Count > 0)
        {
            legend.Add(("", "Hold:", false));
            foreach (var (letter, _, text) in holds) legend.Add((letter, text, true));
        }

        // badges that would cover one another (the "+" on the frame's corner and the letter of an item right above it)
        // move right until they are clear
        for (int i = 1; i < badges.Count; i++)
        {
            var b = badges[i];
            for (int step = 0; step < 40 && badges.Take(i).Any(o => Overlap(o, b)); step++) b = b with { X = b.X + 4 };
            badges[i] = b;
        }
        static bool Overlap(HintBadge a, HintBadge b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, r = a.Outer + b.Outer;
            return dx * dx + dy * dy < r * r;
        }

        // a held button asks first (closing MyWhoosh): only its other button and "any other cancels" matter now
        if (m.Pending is { ConfirmWith: { } confirmKey } held)
        {
            string letter = confirmKey switch { MenuKey.Up => "Y", MenuKey.Left => "Z", MenuKey.Right => "A", MenuKey.Down => "B", _ => "+" };
            var hr = R(held);
            badges.Add(new HintBadge(hr.Left - d / 2 - 8, hr.Top + hr.Height / 2, d, letter, ColorOf(letter), false));
            legend.Clear();
            legend.Add((letter, "Confirm: " + Nice(held.Name), false));
            legend.Add(("", "Any other button cancels", false));
        }

        // a puck coming back from its RESET: its presses are lost for a few seconds
        foreach (var notice in Notices()) legend.Add(("", notice, false));

        // the legend at the place chosen for the screen (MenuScreen.Legend; the bottom edge if it has none)
        Rectangle? panel = legend.Count == 0 ? null
            : Legend(legend, m.Screen.Legend ?? new LegendPlace(MenuScreens.Width / 2, MenuScreens.Height), origin, m.ScaleX, m.ScaleY, d, badges, left);

        // keep badges on the screen (the back arrow sits in the corner)
        for (int i = 0; i < badges.Count; i++)
        {
            var b = badges[i];
            badges[i] = b with
            {
                X = Math.Clamp(b.X, screen.Left + b.Diameter / 2 + 2, screen.Right - b.Diameter / 2 - 2),
                Y = Math.Clamp(b.Y, screen.Top + b.Diameter / 2 + 2, screen.Bottom - b.Diameter / 2 - 2),
            };
        }
        return (frame, panel);
    }

    /// <summary>
    /// An item whose outline cannot be told from its surroundings (a white icon on a white page, a tab in its bar):
    /// MyWhoosh draws a square one as a circle and a low one as a pill; bigger ones get slightly rounded corners.
    /// </summary>
    public static Shape FallbackShape(Area a) =>
        Math.Abs(a.W - a.H) <= Math.Max(a.W, a.H) * 0.15 && Math.Max(a.W, a.H) <= 130 ? new Shape(a.X, a.Y, a.W, a.H, Math.Min(a.W, a.H) / 2)
        : a.H <= 90 ? new Shape(a.X, a.Y, a.W, a.H, Math.Min(a.W, a.H) / 2)
        : new Shape(a.X, a.Y, a.W, a.H, 10);

    /// <summary>A circle on an item's middle, as wide as the item is low (a slider's preset or step).</summary>
    static Shape PointShape(Area a)
    {
        int d = Math.Min(a.W, a.H);
        return new Shape(a.Cx - d / 2, a.Cy - d / 2, d, d, d / 2);
    }

    const string Diamond = "◆";

    /// <summary>
    /// The legend: one dark panel with the arrows as a diamond (like on the puck), badges and words, in a row or a
    /// column centred at <paramref name="place"/> (reference pixels), kept inside MyWhoosh and the screen.
    /// </summary>
    Rectangle Legend(List<(string Letter, string Text, bool Hold)> legend, LegendPlace place, Point origin, double sx, double sy,
        int d, List<HintBadge> badges, bool arrows)
    {
        var screen = Screen.PrimaryScreen!.Bounds;
        int ld = Math.Max(30, d);
        int ds = Math.Max(24, ld * 7 / 10);                // diamond badge
        const int Gap = 18, Pad = 14, RowGap = 8;
        using var font = HintForm.LabelFont(ld);
        int TextW(string t) => t.Length == 0 ? 0 : TextRenderer.MeasureText(t, font).Width + 14;
        int ItemW((string Letter, string Text, bool Hold) l) => l.Letter == Diamond ? 3 * ds + 6 + TextW(l.Text)
            : l.Letter.Length == 0 ? TextW(l.Text)
            : ld + (l.Hold ? 10 : 0) + (l.Text.Length == 0 ? 4 : TextW(l.Text));
        int ItemH((string Letter, string Text, bool Hold) l) => l.Letter == Diamond ? 3 * ds : ld;

        // the two layouts: each item's top-left offset inside the panel, and the panel size
        var row = new List<Point>(); int rx = Pad, rowH = legend.Max(ItemH);
        foreach (var l in legend) { row.Add(new Point(rx, Pad + (rowH - ItemH(l)) / 2)); rx += ItemW(l) + Gap; }
        var rowSize = new Size(rx - Gap + Pad, rowH + 2 * Pad);
        var col = new List<Point>(); int cy = Pad;
        foreach (var l in legend) { col.Add(new Point(Pad, cy)); cy += ItemH(l) + RowGap; }
        var colSize = new Size(legend.Max(ItemW) + 2 * Pad, cy - RowGap + Pad);

        bool column = place.Column;
        var size = column ? colSize : rowSize;
        var area = Rectangle.Intersect(screen, new Rectangle(origin.X, origin.Y,
            (int)(MenuScreens.Width * sx), (int)(MenuScreens.Height * sy)));
        area.Inflate(-8, -6);
        int px = origin.X + (int)Math.Round(place.X * sx), py = origin.Y + (int)Math.Round(place.Y * sy);
        var box = new Rectangle(
            Math.Clamp(px - size.Width / 2, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(py - size.Height / 2, area.Top, Math.Max(area.Top, area.Bottom - size.Height)),
            size.Width, size.Height);

        var offsets = column ? col : row;
        for (int i = 0; i < legend.Count; i++)
        {
            var (letter, text, hold) = legend[i];
            int x = box.Left + offsets[i].X, top = box.Top + offsets[i].Y;
            int y = top + ItemH(legend[i]) / 2;
            if (letter == Diamond)
            {
                int cx = x + 3 * ds / 2;
                // the arrows as a diamond, like on the puck: the left Click's pad, or Y/Z/A/B on the right one
                var (up, lf, rt, dn) = arrows ? ("↑", "←", "→", "↓") : ("Y", "Z", "A", "B");
                badges.Add(new HintBadge(cx, y - ds, ds, up, ColorOf(up), false));
                badges.Add(new HintBadge(cx - ds, y, ds, lf, ColorOf(lf), false));
                badges.Add(new HintBadge(cx + ds, y, ds, rt, ColorOf(rt), false));
                badges.Add(new HintBadge(cx, y + ds, ds, dn, ColorOf(dn), false));
                if (text.Length > 0) badges.Add(new HintBadge(x + 3 * ds + 6 - ld / 2 - 4, y, ld, "", Color.Empty, false, text));
            }
            else if (letter.Length == 0)
                badges.Add(new HintBadge(x - ld / 2 - 4, y, ld, "", Color.Empty, false, text));
            else
                badges.Add(new HintBadge(x + ld / 2 + (hold ? 5 : 0), y, ld, letter, ColorOf(letter), false, text.Length == 0 ? null : text, hold));
        }
        return box;
    }

    /// <summary>A target's name for the hints: a clearer word where MyWhoosh's is terse, always starting with a capital letter.</summary>
    static string Nice(string name)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Workout"] = "Workouts", ["Resume Ride"] = "Resume", ["Upload"] = "Upload ride", ["ALL Workouts"] = "All workouts",
            ["scroll >"] = "Scroll right", ["< scroll"] = "Scroll left", ["Unlock"] = "Buy",
            ["close MyWhoosh"] = "Close MyWhoosh", ["Gear Step +10 %"] = "Gear step +10 %", ["Gear Step -10 %"] = "Gear step −10 %",
        };
        if (known.TryGetValue(name, out var nice)) return nice;
        return name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>
    /// Debug (call on the UI thread): the primary screen with the frame, the badges and the legend drawn in, as the rider
    /// sees it (they are left out of ordinary captures).
    /// </summary>
    public Bitmap Composite()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        var bmp = new Bitmap(bounds.Width, bounds.Height);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        _frame.Compose(g, bounds.Location);
        _form.Compose(g, bounds.Location);
        return bmp;
    }

    /// <summary>Call on the UI thread: a button held for an action (its badges' ring fills, flashes when it fires).</summary>
    public void ShowHold(HoldProgress h) => _form.SetHold(h);

    Area _frameArea;

    public void Dispose()
    {
        _disposed = true;
        _form.Dispose();
        _frame.Dispose();
    }
}

/// <summary>Borderless, click-through, never-focused window shaped as the badges and the frame; left out of screen captures.</summary>
sealed class HintForm : Form
{
    IReadOnlyList<HintBadge> _badges = [];
    Rectangle? _frame, _panel;
    const int FrameWidth = 7;
    readonly bool _excludeFromCapture;
    readonly Color FrameColor;

    public HintForm(bool excludeFromCapture, Color frameColor)
    {
        _excludeFromCapture = excludeFromCapture;
        FrameColor = frameColor;
        _holdTimer.Tick += (_, _) =>
        {
            if (!HoldVisible(DateTime.UtcNow)) _holdTimer.Stop();
            Invalidate();
        };
        _alertTimer.Tick += (_, _) => Invalidate();
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(22, 22, 28);
        Opacity = 0.95; // also makes the layered window visible
        DoubleBuffered = true;
        Text = "Trainer Bridge hints";
    }

    protected override bool ShowWithoutActivation => true;

    // ---- an alert: the legend's panel pulses between two oranges inside a bright edge (the Zwift step's "press the left
    // Click now", which the dark panel of the other hints did not make stand out: 2026-12-04 the press came 6 s late)
    readonly System.Windows.Forms.Timer _alertTimer = new() { Interval = 40 };
    DateTime _alertSinceUtc;
    static readonly Color AlertDark = Color.FromArgb(178, 52, 8), AlertBright = Color.FromArgb(234, 88, 12), AlertEdge = Color.FromArgb(255, 212, 59);
    const double AlertPeriodMs = 900;

    /// <summary>The legend's panel pulses (until set false again).</summary>
    public void SetAlert(bool on)
    {
        if (on == _alertTimer.Enabled) return;
        if (on) { _alertSinceUtc = DateTime.UtcNow; _alertTimer.Start(); }
        else _alertTimer.Stop();
        Invalidate();
    }

    void PaintAlert(Graphics g)
    {
        if (!_alertTimer.Enabled || _panel is not { } p) return;
        double t = (DateTime.UtcNow - _alertSinceUtc).TotalMilliseconds / AlertPeriodMs;
        double k = (1 + Math.Sin(2 * Math.PI * t)) / 2;
        var fill = Color.FromArgb((int)(AlertDark.R + (AlertBright.R - AlertDark.R) * k), (int)(AlertDark.G + (AlertBright.G - AlertDark.G) * k),
            (int)(AlertDark.B + (AlertBright.B - AlertDark.B) * k));
        var r = p; r.Offset(-Left, -Top);
        using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, r);
        const int Edge = 6;
        var e = Rectangle.Inflate(r, -Edge / 2, -Edge / 2);
        using var path = RoundedRect(e, 16 - Edge / 2);
        using var pen = new Pen(AlertEdge, Edge);
        g.DrawPath(pen, path);
    }

    // ---- a held button: its badges' ring fills while it is held, flashes when it fires, fades when let go early
    HoldProgress? _hold;
    DateTime _holdEndUtc;
    readonly System.Windows.Forms.Timer _holdTimer = new() { Interval = 16 };
    /// <summary>
    /// Nothing shows for a press shorter than HoldQuietMs (most presses of a button that can also be held); the ring
    /// flashes for HoldFlashMs when the action fires and empties in HoldFadeMs when the button is let go early.
    /// </summary>
    const int HoldQuietMs = 220, HoldFlashMs = 380, HoldFadeMs = 200;

    public void SetHold(HoldProgress h)
    {
        if (h.Stage != HoldStage.Started && _hold is { } was && (was.Letter != h.Letter || was.StartUtc != h.StartUtc)) return;
        _hold = h;
        _holdEndUtc = DateTime.UtcNow;
        _holdTimer.Start();
        Invalidate();
    }

    bool HoldVisible(DateTime now) => _hold is { } h && h.Stage switch
    {
        HoldStage.Started => true,
        HoldStage.Fired => (now - _holdEndUtc).TotalMilliseconds < HoldFlashMs,
        _ => (now - _holdEndUtc).TotalMilliseconds < HoldFadeMs,
    };

    /// <summary>The progress ring over a held badge: filling, full and fading out after it fired, shrinking back when let go.</summary>
    void PaintHold(Graphics g, HintBadge b)
    {
        if (_hold is not { } h || !b.Hold || b.Letter != h.Letter) return;
        var now = DateTime.UtcNow;
        double held = (now - h.StartUtc).TotalMilliseconds;
        if (h.Stage == HoldStage.Started && held < HoldQuietMs) return;
        double progress = Math.Clamp(held / h.DurationMs, 0, 1), alpha = 1, width = 5;
        if (h.Stage == HoldStage.Fired)
        {
            double t = (now - _holdEndUtc).TotalMilliseconds / HoldFlashMs;
            if (t >= 1) return;
            progress = 1;
            width = 5 + 2 * Math.Sin(Math.PI * Math.Min(1, t * 2));   // a short pulse
            alpha = 1 - Math.Max(0, t - 0.5) * 2;
        }
        else if (h.Stage == HoldStage.Released)
        {
            double t = (now - _holdEndUtc).TotalMilliseconds / HoldFadeMs;
            if (t >= 1 || (_holdEndUtc - h.StartUtc).TotalMilliseconds < HoldQuietMs) return;
            progress = Math.Clamp((_holdEndUtc - h.StartUtc).TotalMilliseconds / h.DurationMs, 0, 1) * (1 - t);
            alpha = 1 - t;
        }
        float o = b.Outer - 2.5f;
        var c = Color.FromArgb((int)(255 * alpha), FrameColor);
        using var dark = new Pen(Color.FromArgb((int)(170 * alpha), 20, 22, 28), (float)width + 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var pen = new Pen(c, (float)width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float sweep = (float)(360 * progress);
        if (sweep < 1) return;
        var rect = new RectangleF(b.X - Left - o, b.Y - Top - o, 2 * o, 2 * o);
        g.DrawArc(dark, rect, -90, sweep);
        g.DrawArc(pen, rect, -90, sweep);
        if (h.Stage == HoldStage.Fired)
        {
            // fired: the badge glows in the ring's colour for a moment
            using var glow = new SolidBrush(Color.FromArgb((int)(110 * alpha), FrameColor));
            g.FillEllipse(glow, b.X - Left - b.Diameter / 2f, b.Y - Top - b.Diameter / 2f, b.Diameter, b.Diameter);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // the bridge reads the screen to recognise MyWhoosh: its own hints must not be in those captures
        if (_excludeFromCapture) SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE);
    }

    static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int dd = radius * 2;
        p.AddArc(r.X, r.Y, dd, dd, 180, 90);
        p.AddArc(r.Right - dd, r.Y, dd, dd, 270, 90);
        p.AddArc(r.Right - dd, r.Bottom - dd, dd, dd, 0, 90);
        p.AddArc(r.X, r.Bottom - dd, dd, dd, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Debug: the badges and the legend as they show now, drawn onto a screen capture.</summary>
    public void Compose(Graphics g, Point origin)
    {
        if (!Visible || Width <= 0 || Height <= 0) return;
        using var bmp = new Bitmap(Width, Height);
        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        var state = g.Save();
        if (Region is { } region)
        {
            using var clip = region.Clone();
            clip.Translate(Left - origin.X, Top - origin.Y);
            g.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Replace);
        }
        g.DrawImage(bmp, Left - origin.X, Top - origin.Y);
        g.Restore(state);
    }

    /// <summary>Above the other top-most windows (the frame), without taking the focus.</summary>
    public void Raise()
    {
        if (Visible) SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static Font LabelFont(int d) => new("Segoe UI Semibold", d * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);

    static Rectangle LabelRect(HintBadge b)
    {
        if (b.Label is null) return Rectangle.Empty;
        using var f = LabelFont(b.Diameter);
        var size = TextRenderer.MeasureText(b.Label, f);
        return new Rectangle(b.X + b.Outer + 4, b.Y - b.Diameter / 2, size.Width + 16, b.Diameter);
    }

    public void SetHints(IReadOnlyList<HintBadge> badges, Rectangle? frame, Rectangle? panel = null)
    {
        if (badges.SequenceEqual(_badges) && frame == _frame && panel == _panel) return;
        _badges = badges;
        _frame = frame;
        _panel = panel;
        if (badges.Count == 0 && frame is null) { Hide(); return; }

        var parts = new List<Rectangle>();
        foreach (var b in badges)
        {
            parts.Add(new Rectangle(b.X - b.Outer, b.Y - b.Outer, 2 * b.Outer + 1, 2 * b.Outer + 1));
            if (b.Label is not null) parts.Add(LabelRect(b));
        }
        if (frame is { } f) parts.Add(Rectangle.Inflate(f, FrameWidth, FrameWidth));
        if (panel is { } pn) parts.Add(pn);
        int left = parts.Min(p => p.Left), top = parts.Min(p => p.Top), right = parts.Max(p => p.Right), bottom = parts.Max(p => p.Bottom);
        Bounds = new Rectangle(left, top, right - left, bottom - top);

        // window shape = hollow frame ∪ legend panel ∪ badge circles ∪ label boxes (in window coordinates)
        var region = new Region(Rectangle.Empty);
        if (panel is { } lp)
        {
            var r = lp; r.Offset(-left, -top);
            using var rounded = RoundedRect(r, 16);
            region.Union(rounded);
        }
        if (frame is { } fr)
        {
            var outer = Rectangle.Inflate(fr, FrameWidth, FrameWidth); outer.Offset(-left, -top);
            var inner = fr; inner.Offset(-left, -top);
            using var ring = new Region(outer);
            ring.Exclude(inner);
            region.Union(ring);
        }
        foreach (var b in badges)
        {
            if (b.Letter.Length > 0)
            {
                using var circle = new GraphicsPath();
                circle.AddEllipse(b.X - b.Outer - left, b.Y - b.Outer - top, 2 * b.Outer, 2 * b.Outer);
                region.Union(circle);
            }
            if (b.Label is not null) { var lr = LabelRect(b); lr.Offset(-left, -top); region.Union(lr); }
        }
        var old = Region;
        Region = region;
        old?.Dispose();
        Invalidate();
        if (!Visible) Show();
        TopMost = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        try { PaintHints(e); }
        catch (Exception ex) { Log.Warn($"hints paint: {ex.Message}"); }
    }

    void PaintHints(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        PaintAlert(g);
        if (_frame is { } f)
        {
            // the ring in the A colour ("A presses this") with a dark edge, visible on light and dark screens
            var r = Rectangle.Inflate(f, FrameWidth, FrameWidth);
            r.Offset(-Left, -Top);
            using var dark = new SolidBrush(Color.FromArgb(25, 25, 30));
            using var ring = new SolidBrush(FrameColor);
            g.FillRectangle(dark, r);
            g.FillRectangle(ring, Rectangle.Inflate(r, -2, -2));
            using var inner = new Pen(Color.FromArgb(25, 25, 30), 1);
            var i = f; i.Offset(-Left, -Top); i.Inflate(1, 1);
            g.DrawRectangle(inner, i.X, i.Y, i.Width - 1, i.Height - 1);
        }
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var b in _badges)
        {
            var r = new RectangleF(b.X - b.Diameter / 2 - Left, b.Y - b.Diameter / 2 - Top, b.Diameter, b.Diameter);
            if (b.Hold)
            {
                // "hold": a thick arc around the badge, like a progress ring with a gap
                using var arc = new Pen(Color.White, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float o = b.Outer - 2.5f;
                g.DrawArc(arc, b.X - Left - o, b.Y - Top - o, 2 * o, 2 * o, -60, 300);
            }
            if (b.Letter.Length == 0)
            {
                // a word only (legend): its label, no circle
                if (b.Label is { } word)
                {
                    var wr = LabelRect(b); wr.Offset(-Left, -Top);
                    using var wf = LabelFont(b.Diameter);
                    using var wb = new SolidBrush(Color.White);
                    g.DrawString(word, wf, wb, new RectangleF(wr.X + 8, wr.Y, wr.Width - 8, wr.Height), new StringFormat { LineAlignment = StringAlignment.Center });
                }
                continue;
            }
            var fill = b.Dim ? Blend(b.Color, BackColor, 0.55) : b.Color;
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using var ring = new Pen(b.Dim ? Color.FromArgb(110, 110, 120) : Color.White, Math.Max(1.5f, b.Diameter / 16f));
            float inset = ring.Width / 2 + 0.5f;
            g.DrawEllipse(ring, r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset);
            using var font = new Font("Segoe UI Semibold", b.Diameter * (b.Letter == "−" ? 0.7f : 0.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            bool light = (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255 > 0.62;
            using var text = new SolidBrush(light ? Color.FromArgb(25, 25, 30) : b.Dim ? Color.FromArgb(185, 185, 195) : Color.White);
            g.DrawString(b.Letter, font, text, new RectangleF(r.X, r.Y + b.Diameter * 0.03f, r.Width, r.Height), fmt);
            if (b.Label is { } label)
            {
                var lr = LabelRect(b); lr.Offset(-Left, -Top);
                using var lf = LabelFont(b.Diameter);
                using var white = new SolidBrush(Color.White);
                g.DrawString(label, lf, white, new RectangleF(lr.X + 8, lr.Y, lr.Width - 8, lr.Height), new StringFormat { LineAlignment = StringAlignment.Center });
            }
            PaintHold(g, b);
        }

        static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}
