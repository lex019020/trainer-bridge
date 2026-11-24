using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Menus;

namespace TrainerBridge.Ui;

/// <summary>A round badge with a Click letter, in screen pixels; optional text next to it.</summary>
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

    public ScreenHints(BridgeConfig cfg)
    {
        _junctions = cfg.JunctionClicks && cfg.JunctionHints;
        _menus = cfg.MenuNavigation;
        foreach (var (letter, text) in cfg.ClickButtonColors) _colors[letter] = ParseColor(text);
        _form = new HintForm(excludeFromCapture: !cfg.HintsInCaptures, frameColor: ColorOf("A"));
        foreach (var (letter, dirText) in cfg.ClickJunction)
            if (Enum.TryParse<TurnDirection>(dirText, ignoreCase: true, out var d)) _letters.TryAdd(d, letter.ToUpperInvariant());
    }

    static Color ParseColor(string? text)
    {
        try { if (!string.IsNullOrWhiteSpace(text)) return ColorTranslator.FromHtml(text); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { Log.Warn($"hints: bad colour '{text}'"); }
        return Color.FromArgb(60, 60, 70);
    }

    Color ColorOf(string letter) => _colors.TryGetValue(letter, out var c) ? c : Color.FromArgb(160, 164, 170);

    /// <summary>Call on the UI thread.</summary>
    public void Show(ScreenState st)
    {
        try { ShowHints(st); }
        catch (Exception ex) { Log.Warn($"hints: {ex.Message}"); }
    }

    void ShowHints(ScreenState st)
    {
        var origin = Screen.PrimaryScreen!.Bounds.Location; // state is in primary-screen pixels
        var badges = new List<HintBadge>();
        Rectangle? frame = null;
        if (_junctions && st.MyWhooshInFront && st.Tiles.Count > 0)
            foreach (var t in st.Tiles.Where(t => _letters.ContainsKey(t.Direction)))
            {
                var l = _letters[t.Direction];
                badges.Add(new HintBadge(t.Badge.X + origin.X, t.Badge.Y + origin.Y, t.Badge.Diameter, l, ColorOf(l), t.Selected));
            }
        else if (_menus && st.InMenu && st.Menu is { } m)
            frame = MenuHints(m, origin, badges);
        _form.SetHints(badges, frame);
    }

    /// <summary>
    /// Menu hints: "+" on the selected item (frame) presses it; Y/Z/A/B on the items above/left/right/below show where
    /// the frame goes; held buttons (an arc around the badge): "+" on the back button, Y on the main button; a legend
    /// with words along the bottom edge.
    /// </summary>
    Rectangle? MenuHints(MenuState m, Point origin, List<HintBadge> badges)
    {
        int d = Math.Max(32, (int)(44 * m.ScaleY));
        int small = d * 4 / 5;
        Rectangle R(MenuTarget t) { var a = m.OnScreen(t); return new Rectangle(a.X + origin.X, a.Y + origin.Y, a.W, a.H); }
        Rectangle? frame = null;
        var screen = Screen.PrimaryScreen!.Bounds;
        var legend = new List<(string Letter, string Text, bool Hold)>();
        bool obc = m.Screen.Obc is not null;

        if (!obc && m.Current is { } cur)
        {
            var f = R(cur);
            f.Inflate(6, 6);
            frame = f;
            string? label = m.Pending == cur ? $"ещё раз + — {cur.Name}" : null;
            badges.Add(new HintBadge(f.Left, f.Top, d, "+", ColorOf("+"), false, label));
            // where each arrow button takes the frame
            var marked = new Dictionary<MenuTarget, int>();
            bool anyArrow = false;
            foreach (var (letter, dir) in new[] { ("Y", MenuKey.Up), ("Z", MenuKey.Left), ("A", MenuKey.Right), ("B", MenuKey.Down) })
            {
                if (m.Neighbor(dir) is not { } to) continue;
                anyArrow = true;
                var r = R(to);
                int k = marked.GetValueOrDefault(to);
                marked[to] = k + 1;
                badges.Add(new HintBadge(r.Left + small / 2 + 4 + k * (small + 4), r.Top + small / 2 + 4, small, letter, ColorOf(letter), false));
            }
            if (anyArrow) { legend.Add(("Y", "", false)); legend.Add(("Z", "", false)); legend.Add(("A", "", false)); legend.Add(("B", "выбор", false)); }
            // scroll items and slider steps say what they do; ordinary items just get pressed
            legend.Add(("+", m.Pending == cur ? "ещё раз — " + cur.Name : cur.Obc is not null || cur.Slider is not null || cur.Wheel is not null ? cur.Name : "нажать", false));
        }
        else if (obc)
        {
            // MyWhoosh shows its own focus here (bigger card / yellow frame): the arrows move it
            legend.Add(("Y", "", false)); legend.Add(("Z", "", false)); legend.Add(("A", "", false)); legend.Add(("B", "листать", false));
            legend.Add(("+", "выбрать", false));
        }

        if (m.Screen.Back is { } back)
        {
            var r = R(back);
            badges.Add(new HintBadge(r.Right, r.Top, d, "+", ColorOf("+"), false, Hold: true));
            legend.Add(("+", "держать — назад", true));
        }
        // held letters: shortcuts on this screen (Y: the main button)
        var holds = new[] { ("Y", MenuKey.Main), ("Z", MenuKey.HoldZ), ("A", MenuKey.HoldA), ("B", MenuKey.HoldB) }
            .Where(h => m.Screen.Hold(h.Item2) is not null).ToList();
        foreach (var (letter, key) in holds)
        {
            var t = m.Screen.Hold(key)!;
            var r = R(t);
            int x = r.Right - (m.Screen.Back == t ? d + 14 : 0);
            badges.Add(new HintBadge(x, r.Top, d, letter, ColorOf(letter), false, Hold: true));
            legend.Add((letter, (holds.Count > 1 ? "" : "держать — ") + t.Name, true));
        }
        if (holds.Count > 1) legend.Insert(legend.Count - holds.Count, ("", "держать:", false));

        // the legend: badges with words in a row, centred on the bottom edge
        if (legend.Count > 0)
        {
            int ld = Math.Max(30, d);
            using var font = HintForm.LabelFont(ld);
            var widths = legend.Select(l => ld + (l.Hold ? 10 : 0) + (l.Text.Length == 0 ? 6 : TextRenderer.MeasureText(l.Text, font).Width + 22)).ToList();
            int x = screen.Left + (screen.Width - widths.Sum()) / 2, y = screen.Bottom - ld / 2 - 12;
            for (int i = 0; i < legend.Count; i++)
            {
                var (letter, text, hold) = legend[i];
                if (letter.Length == 0)
                {
                    // just a word ("держать:"): a label without a badge
                    badges.Add(new HintBadge(x - ld / 2 - ld / 2 + 2, y, ld, "", Color.Empty, false, text));
                    x += widths[i];
                    continue;
                }
                badges.Add(new HintBadge(x + ld / 2 + (hold ? 5 : 0), y, ld, letter, ColorOf(letter), false, text.Length == 0 ? null : text, hold));
                x += widths[i];
            }
        }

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
        return frame;
    }

    public void Dispose() => _form.Dispose();
}

/// <summary>Borderless, click-through, never-focused window shaped as the badges and the frame; left out of screen captures.</summary>
sealed class HintForm : Form
{
    IReadOnlyList<HintBadge> _badges = [];
    Rectangle? _frame;
    const int FrameWidth = 7;
    readonly bool _excludeFromCapture;
    readonly Color FrameColor;

    public HintForm(bool excludeFromCapture, Color frameColor)
    {
        _excludeFromCapture = excludeFromCapture;
        FrameColor = frameColor;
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

    public static Font LabelFont(int d) => new("Segoe UI Semibold", d * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);

    static Rectangle LabelRect(HintBadge b)
    {
        if (b.Label is null) return Rectangle.Empty;
        using var f = LabelFont(b.Diameter);
        var size = TextRenderer.MeasureText(b.Label, f);
        return new Rectangle(b.X + b.Outer + 4, b.Y - b.Diameter / 2, size.Width + 16, b.Diameter);
    }

    public void SetHints(IReadOnlyList<HintBadge> badges, Rectangle? frame)
    {
        if (badges.SequenceEqual(_badges) && frame == _frame) return;
        _badges = badges;
        _frame = frame;
        if (badges.Count == 0 && frame is null) { Hide(); return; }

        var parts = new List<Rectangle>();
        foreach (var b in badges)
        {
            parts.Add(new Rectangle(b.X - b.Outer, b.Y - b.Outer, 2 * b.Outer + 1, 2 * b.Outer + 1));
            if (b.Label is not null) parts.Add(LabelRect(b));
        }
        if (frame is { } f) parts.Add(Rectangle.Inflate(f, FrameWidth, FrameWidth));
        int left = parts.Min(p => p.Left), top = parts.Min(p => p.Top), right = parts.Max(p => p.Right), bottom = parts.Max(p => p.Bottom);
        Bounds = new Rectangle(left, top, right - left, bottom - top);

        // window shape = hollow frame ∪ badge circles ∪ label boxes (in window coordinates)
        var region = new Region(Rectangle.Empty);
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
            using var font = new Font("Segoe UI Semibold", b.Diameter * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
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
        }

        static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}
