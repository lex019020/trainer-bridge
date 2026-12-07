using System.Drawing.Drawing2D;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>
/// Cinema mode's badge (<see cref="Cinema"/>): one small line in the top left corner of the screen a film fills: the
/// big number of the gear window (the gear, the workout's intensity, the own ERG's power), the mode in its colour, its
/// detail (grade and power, the target), and a warning or notice in amber. Never takes focus, clicks pass through.
/// </summary>
sealed class CinemaBadge : ClickThroughForm
{
    readonly Func<OverlayState> _state;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    readonly FontCache _fonts = new();
    OverlayState? _last;
    Rectangle _screen;
    int _topMostTick;
    /// <summary>B held for the ERG / SIM switch: a countdown on the badge (as in the gear window).</summary>
    HoldProgress? _hold;
    /// <summary>A press of B shorter than this is a shift: no countdown.</summary>
    const int QuietMs = 400;

    public CinemaBadge(Func<OverlayState> state) : base(excludeFromCapture: false)
    {
        _state = state;
        TopMost = true;
        BackColor = Dark;
        Opacity = 0.78;
        DoubleBuffered = true;
        Text = "Trainer Bridge";
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Shown in the top left corner of <paramref name="screen"/> (physical pixels), or moved there.</summary>
    public void ShowOn(Rectangle screen)
    {
        _screen = screen;
        _last = _state();
        Place();
        if (!Visible) Show();
        ReassertTopMost();
        _timer.Start();
    }

    /// <summary>Holding B in a ride (the ERG / SIM switch): the countdown shows until it switches or B is let go.</summary>
    public void ShowHold(HoldProgress h)
    {
        if (h.Letter != "B" || h.What != "ERG / SIM") return;
        if (h.Stage != HoldStage.Started && _hold is { } was && was.StartUtc != h.StartUtc) return;
        _hold = h.Stage == HoldStage.Started ? h : null;
        if (Visible) { Place(); Invalidate(); }
    }

    /// <summary>While B is held: where it switches to and how long is left.</summary>
    string? HoldText(OverlayState st)
    {
        if (_hold is not { Stage: HoldStage.Started } h) return null;
        double held = (DateTime.UtcNow - h.StartUtc).TotalMilliseconds;
        if (held < QuietMs) return null;
        // (its end never came: a lost release)
        if (held > h.DurationMs + 1000) { _hold = null; return null; }
        string to = st.NextMode ?? (st.Mode == "ERG" ? "SIM" : "ERG");
        return $"keep holding: {to} in {Math.Max(0, (h.DurationMs - held) / 1000):0.0} s";
    }

    public new void Hide()
    {
        _timer.Stop();
        base.Hide();
    }

    void Tick()
    {
        var st = _state();
        if (st != _last || _hold is not null)
        {
            _last = st;
            Place();
            Invalidate();
        }
        // a film's full-screen window (VLC "always on top") can push it down: top-most again every few seconds
        if (++_topMostTick % 8 == 0) ReassertTopMost();
    }

    protected override void OnDisplayChanged()
    {
        _fonts.Clear();
        if (Visible) Place();
    }

    /// <summary>As wide as its text, in the corner, with round ends.</summary>
    void Place()
    {
        float s = DeviceDpi / 96f;
        using (var g = CreateGraphics())
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var size = new Size((int)Math.Ceiling(Measure(g, _last ?? _state(), s)), (int)(High * s));
            if (size != Size) Size = size;
        }
        int m = (int)(16 * s);
        var at = new Point(_screen.Left + m, _screen.Top + m);
        if (at != Location) Location = at;
        using var path = Draw.Rounded(new RectangleF(0, 0, Width, Height), Height / 2f);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    const float High = 34, Pad = 14, Gap = 9;
    const string Regular = "Segoe UI", Semibold = "Segoe UI Semibold";
    static readonly Color Dark = Color.FromArgb(18, 18, 22);

    /// <summary>The badge's pieces left to right: text, font and colour.</summary>
    IEnumerable<(string Text, Font Font, Color Color)> Pieces(OverlayState st)
    {
        // the gear alone; the workout's intensity or the own power with its unit
        string value = st.Value is null ? st.BigText : $"{st.BigText}{(st.UnitText == "%" ? "" : " ")}{st.UnitText}";
        yield return (value, _fonts.Get(Semibold, 15, FontStyle.Bold, GraphicsUnit.Point), Color.White);
        yield return (st.Mode, _fonts.Get(Semibold, 10.5f, FontStyle.Bold, GraphicsUnit.Point), ModeColor(st.Mode));
        if (st.Detail.Length > 0) yield return (st.Detail, _fonts.Get(Regular, 10.5f, FontStyle.Regular, GraphicsUnit.Point), Color.FromArgb(215, 215, 222));
        if (st.RideTime is { } time) yield return (time, _fonts.Get(Regular, 10.5f, FontStyle.Regular, GraphicsUnit.Point), Color.FromArgb(160, 160, 172));
        if (HoldText(st) is { } hold) yield return (hold, _fonts.Get(Regular, 10.5f, FontStyle.Regular, GraphicsUnit.Point), Amber);
        else if (st.Warning is { Length: > 0 } w)
            yield return (w.Length > 40 ? w[..39] + "…" : w, _fonts.Get(Regular, 10.5f, FontStyle.Regular, GraphicsUnit.Point), Amber);
    }

    static readonly Color Amber = Color.FromArgb(255, 190, 60);

    /// <summary>The gear window's colours: SIM white, FLAT light blue, ERG and a sprint amber, no ride grey.</summary>
    static Color ModeColor(string mode) => mode switch
    {
        "FLAT" => Color.FromArgb(130, 195, 255),
        "ERG" or "SPRINT" => Amber,
        "—" => Color.FromArgb(150, 150, 160),
        _ => Color.White,
    };

    float Measure(Graphics g, OverlayState st, float s)
    {
        float w = 2 * Pad * s;
        int i = 0;
        foreach (var (text, font, _) in Pieces(st)) { w += TextWidth(g, text, font) + (i++ > 0 ? Gap * s : 0); }
        return w;
    }

    static float TextWidth(Graphics g, string text, Font font)
    {
        using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        return g.MeasureString(text, font, PointF.Empty, fmt).Width;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var st = _last ?? _state();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float s = DeviceDpi / 96f, x = Pad * s;
        using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.LineAlignment = StringAlignment.Center;
        int i = 0;
        foreach (var (text, font, color) in Pieces(st))
        {
            if (i++ > 0) x += Gap * s;
            using var brush = new SolidBrush(color);
            // (a hair lower: Segoe's line box sits high)
            g.DrawString(text, font, brush, new RectangleF(x, 1 * s, TextWidth(g, text, font) + 2, Height), fmt);
            x += TextWidth(g, text, font);
        }
    }

    /// <summary>The badge drawn off screen in one state (badge-preview), <paramref name="zoom"/> times its size.</summary>
    public static Bitmap Preview(OverlayState st, HoldProgress? hold = null, float zoom = 1)
    {
        using var f = new CinemaBadge(() => st);
        f._last = st;
        f._hold = hold;
        f._screen = Rectangle.Empty;
        f.Place();
        if (zoom != 1) return f.PaintZoomed(zoom, f.Height / 2f);
        var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _fonts.Dispose();
            var region = Region;
            Region = null;
            region?.Dispose();
        }
        base.Dispose(disposing);
    }
}
