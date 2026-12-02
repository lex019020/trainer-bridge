using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>
/// Small borderless always-on-top window with the gear number and the ERG / SIM switch: the active mode highlighted,
/// and the B badge whose ring fills while B is held (the switch fires when it is full). Never takes focus, clicks
/// pass through.
/// </summary>
sealed class OverlayForm : Form
{
    readonly Func<OverlayState> _state;
    readonly string _corner;
    readonly Color _switchColor, _upColor, _minusColor;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 16 };
    OverlayState? _last;
    int _topMostTick;

    // B held for the switch: its progress, and how it ended
    HoldProgress? _hold;
    DateTime _holdEndUtc;
    /// <summary>A press of B shorter than this is a shift: nothing shows (the engine takes the step back after it too).</summary>
    const int QuietMs = 400, FlashMs = 500, FadeMs = 220;

    // the highlight slides between SIM (0) and ERG (1)
    double _slideFrom, _slideTo, _slide;
    DateTime _slideStart;
    const double SlideMs = 220;

    /// <param name="minusColor">The left Click's "−" (the step down while it is in use); the colour of "+" when null.</param>
    public OverlayForm(Func<OverlayState> state, string corner, Color switchColor, Color upColor, Color? minusColor = null)
    {
        _state = state;
        _corner = corner;
        _switchColor = switchColor;
        _upColor = upColor;
        _minusColor = minusColor ?? upColor;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(18, 18, 22);
        Opacity = 0.82;
        DoubleBuffered = true;
        Text = "Trainer Bridge";
        _timer.Tick += (_, _) => Tick();
        _anim.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            bool holding = _hold is { } h && (h.Stage == HoldStage.Started
                || (now - _holdEndUtc).TotalMilliseconds < (h.Stage == HoldStage.Fired ? FlashMs : FadeMs));
            bool sliding = (now - _slideStart).TotalMilliseconds < SlideMs;
            if (!holding && !sliding) _anim.Stop();
            Invalidate();
        };
    }

    /// <summary>Holding B in a ride (the ERG / SIM switch): the ring around B fills, flashes when it switches.</summary>
    public void ShowHold(HoldProgress h)
    {
        if (h.Letter != "B" || h.What != "ERG / SIM") return;
        if (h.Stage != HoldStage.Started && _hold is { } was && was.StartUtc != h.StartUtc) return;
        _hold = h;
        _holdSeconds = (h.DurationMs / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        _holdEndUtc = DateTime.UtcNow;
        _anim.Start();
        Invalidate();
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

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Place();
        _timer.Start();
    }

    void Place()
    {
        float s = DeviceDpi / 96f;
        Size = new Size((int)(Wide * s), (int)(High * s));
        var wa = Screen.PrimaryScreen!.WorkingArea;
        int m = (int)(24 * s);
        int x = _corner.EndsWith("Left", StringComparison.OrdinalIgnoreCase) ? wa.Left + m : wa.Right - Width - m;
        int y = _corner.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase) ? wa.Bottom - Height - m : wa.Top + m;
        Location = new Point(x, y);
        using var path = Rounded(new RectangleF(0, 0, Width, Height), 14 * s);
        Region = new Region(path);
    }

    void Tick()
    {
        var st = _state();
        if (st != _last)
        {
            // the mode changed: the highlight slides over
            double to = Slot(st.Mode);
            if (IsSwitchMode(st.Mode) && to != _slideTo)
            {
                bool first = _last is null || !IsSwitchMode(_last.Mode);
                _slideFrom = first ? to : _slide;
                _slideTo = to;
                _slideStart = DateTime.UtcNow;
                if (!first) _anim.Start();
            }
            _last = st;
            Invalidate();
        }
        // Full-screen apps can push the window down; re-assert top-most every few seconds without activating.
        // (no SWP_SHOWWINDOW: the tray hides the overlay while MyWhoosh is not running)
        if (Visible && ++_topMostTick % 15 == 0)
            SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    static bool IsSwitchMode(string mode) => mode is "SIM" or "FLAT" or "ERG";
    /// <summary>The mode's place in the switch: SIM 0, FLAT 1, ERG 2.</summary>
    static double Slot(string mode) => mode switch { "FLAT" => 1, "ERG" => 2, _ => 0 };

    /// <summary>The window's size at 96 dpi and where its right column starts.</summary>
    const float Wide = 292, High = 124, Col = 132;

    protected override void OnPaint(PaintEventArgs e)
    {
        var st = _last ?? _state();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float s = DeviceDpi / 96f;

        using var mid = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Point);
        using var seg = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
        using var small = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        using var white = new SolidBrush(Color.White);
        using var grey = new SolidBrush(Color.FromArgb(170, 170, 180));
        using var amber = new SolidBrush(Color.FromArgb(255, 190, 60));

        // the big number: what "+" / B change now (the gear; the workout's intensity in ERG; the own ERG's power),
        // smaller when it has three digits, its unit under it, and the two buttons beside it
        string value = st.BigText;
        float pt = 46;
        Font big = new("Segoe UI Semibold", pt, FontStyle.Bold, GraphicsUnit.Point);
        while (pt > 26 && g.MeasureString(value, big).Width > 92 * s)
        {
            big.Dispose();
            big = new Font("Segoe UI Semibold", pt -= 4, FontStyle.Bold, GraphicsUnit.Point);
        }
        var bigSize = g.MeasureString(value, big);
        g.DrawString(value, big, white, 6 * s, (8 * s) + (78 * s - bigSize.Height) / 2);
        big.Dispose();
        g.DrawString(st.UnitText, small, grey, 12 * s, 86 * s);
        bool live = st.App == LinkDot.On;
        Badge(g, s, 112, 32, 20, "+", _upColor, live);
        // the step down: B, or the left Click's "−" while it is in use (B then only switches ERG / SIM)
        Badge(g, s, 112, 68, 20, st.DownLetter, st.DownLetter == "B" ? _switchColor : _minusColor, live);

        // the ERG / SIM switch and what B held does
        // (no lasting "hold B" caption: only the countdown while B is held)
        string? caption = null;
        if (IsSwitchMode(st.Mode))
        {
            PaintSwitch(g, s, seg, st);
            caption = HoldText(st) ?? caption;
        }
        else
        {
            g.DrawString(st.Mode, mid, white, Col * s, 12 * s);
            caption = null;
        }
        if (caption is not null)
            g.DrawString(caption, small, HoldText(st) is null ? grey : amber, Col * s, 40 * s);
        g.DrawString(st.Detail, small, white, Col * s, 57 * s);

        if (st.Warning is { } w)
            g.DrawString(w, small, amber, new RectangleF(Col * s, 74 * s, Width - (Col + 4) * s, 20 * s));

        // the links in a row, each a small drawing of its device: the trainer, the Click (with the left one each puck,
        // the left one first, as in the hands), the app (MyWhoosh)
        var links = st.LeftClick is { } left
            ? new[] { (DeviceIcon.Shape.Trainer, st.Trainer), (DeviceIcon.Shape.LeftClick, left), (DeviceIcon.Shape.RightClick, st.Click), (DeviceIcon.Shape.App, st.App) }
            : [(DeviceIcon.Shape.Trainer, st.Trainer), (DeviceIcon.Shape.RightClick, st.Click), (DeviceIcon.Shape.App, st.App)];
        float dx = Col - 2;
        foreach (var (shape, state) in links)
        {
            LinkIcon(g, s, dx, 95, LinkSize, shape, state, BackColor);
            dx += LinkSize + LinkGap;
        }
    }

    /// <summary>The size of a link's drawing and the gap between two, at 96 dpi.</summary>
    const float LinkSize = 20, LinkGap = 8;

    /// <summary>
    /// A link: its device drawn green when connected, amber while it reconnects (a Click after its RESET), red and
    /// struck through when it is not connected.
    /// </summary>
    static void LinkIcon(Graphics g, float s, float x, float y, float size, DeviceIcon.Shape shape, LinkDot state, Color back)
    {
        var color = state switch
        {
            LinkDot.On => Color.FromArgb(80, 210, 120),
            LinkDot.Reconnecting => Color.FromArgb(255, 190, 60),
            _ => Color.FromArgb(235, 90, 80),
        };
        var box = new RectangleF(x * s, y * s, size * s, size * s);
        DeviceIcon.Draw(g, shape, box, color, 1.5f * s);
        if (state != LinkDot.Off) return;
        // the strike: a gap of the background around a line from corner to corner
        var (a, b) = (new PointF(box.X + 2 * s, box.Y + 2 * s), new PointF(box.Right - 2 * s, box.Bottom - 2 * s));
        using (var gap = new Pen(back, 4.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(gap, a, b);
        using var line = new Pen(color, 1.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(line, a, b);
    }

    /// <summary>How long B is held for the switch, as the engine said with the last hold (shown in the caption).</summary>
    string _holdSeconds = "3";

    /// <summary>A Click button's badge: a coloured circle with its letter (dimmed while it does nothing).</summary>
    static void Badge(Graphics g, float s, float cx0, float cy0, float d0, string letter, Color color, bool live)
    {
        float cx = cx0 * s, cy = cy0 * s, d = d0 * s;
        int alpha = live ? 255 : 90;
        using (var fill = new SolidBrush(Color.FromArgb(alpha, color))) g.FillEllipse(fill, cx - d / 2, cy - d / 2, d, d);
        bool light = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.62;
        using var text = new SolidBrush(Color.FromArgb(alpha, light ? Color.FromArgb(18, 18, 22) : Color.White));
        using var font = new Font("Segoe UI Semibold", d * (letter is "+" or "−" ? 0.85f : 0.58f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(letter, font, text, new RectangleF(cx - d / 2, cy - d / 2 + (letter is "+" or "−" ? -d * 0.06f : d * 0.03f), d, d), fmt);
    }

    /// <summary>While B is held: where it switches to and how long is left.</summary>
    string? HoldText(OverlayState st)
    {
        if (_hold is not { Stage: HoldStage.Started } h) return null;
        double held = (DateTime.UtcNow - h.StartUtc).TotalMilliseconds;
        if (held < QuietMs) return null;
        string to = st.NextMode ?? (st.Mode == "ERG" ? "SIM" : "ERG");
        return $"keep holding: {to} in {Math.Max(0, (h.DurationMs - held) / 1000):0.0} s";
    }

    /// <summary>
    /// The switch: SIM | FLAT | ERG in a pill with the active one highlighted (it slides over when the mode changes; SIM
    /// greyed while MyWhoosh sends no grades), and the B badge with a hold ring that fills while B is held.
    /// </summary>
    void PaintSwitch(Graphics g, float s, Font font, OverlayState st)
    {
        var now = DateTime.UtcNow;
        double t = Math.Clamp((now - _slideStart).TotalMilliseconds / SlideMs, 0, 1);
        _slide = _slideFrom + (_slideTo - _slideFrom) * (1 - Math.Pow(1 - t, 3));

        var box = new RectangleF(Col * s, 10 * s, 116 * s, 28 * s);
        using (var back = new SolidBrush(Color.FromArgb(46, 46, 54)))
        using (var path = Rounded(box, box.Height / 2)) g.FillPath(back, path);
        float segW = box.Width / 3, inset = 2.5f * s;
        var hl = new RectangleF(box.X + inset + (float)_slide * segW, box.Y + inset, segW - 2 * inset, box.Height - 2 * inset);
        // white for SIM, a light blue for FLAT, amber for ERG (blended while it slides)
        var flat = Color.FromArgb(130, 195, 255);
        var hlColor = _slide <= 1 ? Mix(Color.White, flat, _slide) : Mix(flat, Color.FromArgb(255, 190, 60), _slide - 1);
        using (var hlBrush = new SolidBrush(hlColor))
        using (var path = Rounded(hl, hl.Height / 2)) g.FillPath(hlBrush, path);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var dark = new SolidBrush(Color.FromArgb(18, 18, 22));
        using var dim = new SolidBrush(Color.FromArgb(150, 150, 160));
        using var off = new SolidBrush(Color.FromArgb(85, 85, 95));
        using var small = new Font(font.FontFamily, font.Size * 0.86f, font.Style, font.Unit);
        string[] names = ["SIM", "FLAT", "ERG"];
        for (int i = 0; i < 3; i++)
        {
            bool on = Math.Abs(_slide - i) < 0.5;
            var brush = on ? dark : i == 0 && !st.SimAvailable ? off : dim;
            g.DrawString(names[i], small, brush, new RectangleF(box.X + i * segW, box.Y, segW, box.Height), fmt);
        }

        // the B badge: what switches it, a ring around it like the other "hold" badges
        float cx = (Col + 136) * s, cy = 24 * s, d = 22 * s, ringR = 14.5f * s;
        int alpha = st.CanSwitch ? 255 : 90;
        using (var badge = new SolidBrush(Color.FromArgb(alpha, _switchColor))) g.FillEllipse(badge, cx - d / 2, cy - d / 2, d, d);
        bool light = (0.299 * _switchColor.R + 0.587 * _switchColor.G + 0.114 * _switchColor.B) / 255 > 0.62;
        using (var letter = new SolidBrush(Color.FromArgb(alpha, light ? Color.FromArgb(18, 18, 22) : Color.White)))
        using (var lf = new Font("Segoe UI Semibold", d * 0.55f, FontStyle.Bold, GraphicsUnit.Pixel))
            g.DrawString("B", lf, letter, new RectangleF(cx - d / 2, cy - d / 2 + d * 0.03f, d, d), fmt);
        using (var ring = new Pen(Color.FromArgb(alpha * 140 / 255, 255, 255, 255), 2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(ring, cx - ringR, cy - ringR, 2 * ringR, 2 * ringR, -60, 300);

        if (_hold is not { } h) return;
        // the ring fills from empty once the press is a hold (after the quiet time) to full at the end
        double held = (now - h.StartUtc).TotalMilliseconds, a = 1, width = 3.5;
        double Progress(double ms) => Math.Clamp((ms - QuietMs) / Math.Max(1, h.DurationMs - QuietMs), 0, 1);
        double p = Progress(held);
        var color = Color.FromArgb(255, 190, 60);
        switch (h.Stage)
        {
            case HoldStage.Started when held < QuietMs:
                return;
            case HoldStage.Fired:
                double f = (now - _holdEndUtc).TotalMilliseconds / FlashMs;
                if (f >= 1) return;
                (p, color, a) = (1, Color.FromArgb(80, 210, 120), 1 - Math.Max(0, f - 0.4) / 0.6);
                width = 3.5 + 2 * Math.Sin(Math.PI * Math.Min(1, f * 2));
                using (var glow = new SolidBrush(Color.FromArgb((int)(120 * a), color))) g.FillEllipse(glow, cx - d / 2, cy - d / 2, d, d);
                break;
            case HoldStage.Released:
                double r = (now - _holdEndUtc).TotalMilliseconds / FadeMs;
                if (r >= 1 || (_holdEndUtc - h.StartUtc).TotalMilliseconds < QuietMs) return;
                p = Progress((_holdEndUtc - h.StartUtc).TotalMilliseconds) * (1 - r);
                a = 1 - r;
                break;
        }
        float sweep = (float)(360 * p);
        if (sweep < 1) return;
        using var pen = new Pen(Color.FromArgb((int)(255 * a), color), (float)width * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, cx - ringR, cy - ringR, 2 * ringR, 2 * ringR, -90, sweep);
    }

    static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>The window drawn off screen in one state (overlay-preview).</summary>
    public static Bitmap Preview(OverlayState st, HoldProgress? hold, Color switchColor, Color upColor, Color? minusColor = null)
    {
        using var f = new OverlayForm(() => st, "TopRight", switchColor, upColor, minusColor);
        float s = f.DeviceDpi / 96f;
        f.Size = new Size((int)(Wide * s), (int)(High * s));
        f._last = st;
        f._slide = f._slideFrom = f._slideTo = Slot(st.Mode);
        f._slideStart = DateTime.MinValue;
        if (hold is not null)
        {
            f._hold = hold;
            f._holdEndUtc = hold.Stage == HoldStage.Fired ? hold.StartUtc.AddMilliseconds(hold.DurationMs) : DateTime.UtcNow;
        }
        var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _anim.Dispose(); }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
