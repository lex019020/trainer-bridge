using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>Small borderless always-on-top window with the gear number. Never takes focus, clicks pass through.</summary>
sealed class OverlayForm : Form
{
    readonly Func<OverlayState> _state;
    readonly string _corner;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    OverlayState? _last;
    int _topMostTick;
    HoldProgress? _hold;
    DateTime _holdEndUtc;
    readonly System.Windows.Forms.Timer _holdTimer = new() { Interval = 16 };

    /// <summary>Holding B in a ride (the ERG / SIM switch): a bar fills under the mode, flashes when it switches.</summary>
    public void ShowHold(HoldProgress h)
    {
        if (h.Letter != "B" || h.What != "ERG / SIM") return;
        _hold = h;
        _holdEndUtc = DateTime.UtcNow;
        _holdTimer.Start();
        Invalidate();
    }

    public OverlayForm(Func<OverlayState> state, string corner)
    {
        _state = state;
        _corner = corner;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(18, 18, 22);
        Opacity = 0.82;
        DoubleBuffered = true;
        Text = "Trainer Bridge";
        _timer.Tick += (_, _) => Tick();
        _holdTimer.Tick += (_, _) =>
        {
            if (_hold is not { } h || (h.Stage != HoldStage.Started && (DateTime.UtcNow - _holdEndUtc).TotalMilliseconds > 450))
            {
                _hold = null;
                _holdTimer.Stop();
            }
            Invalidate();
        };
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
        Size = new Size((int)(250 * s), (int)(118 * s));
        var wa = Screen.PrimaryScreen!.WorkingArea;
        int m = (int)(24 * s);
        int x = _corner.EndsWith("Left", StringComparison.OrdinalIgnoreCase) ? wa.Left + m : wa.Right - Width - m;
        int y = _corner.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase) ? wa.Bottom - Height - m : wa.Top + m;
        Location = new Point(x, y);
        using var path = Rounded(new Rectangle(0, 0, Width, Height), (int)(14 * s));
        Region = new Region(path);
    }

    void Tick()
    {
        var st = _state();
        if (st != _last) { _last = st; Invalidate(); }
        // Full-screen apps can push the window down; re-assert top-most every few seconds without activating.
        // (no SWP_SHOWWINDOW: the tray hides the overlay while MyWhoosh is not running)
        if (Visible && ++_topMostTick % 15 == 0)
            SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var st = _last ?? _state();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float s = DeviceDpi / 96f;

        using var big = new Font("Segoe UI Semibold", 46 , FontStyle.Bold, GraphicsUnit.Point);
        using var mid = new Font("Segoe UI", 13 , FontStyle.Regular, GraphicsUnit.Point);
        using var small = new Font("Segoe UI", 9.5f , FontStyle.Regular, GraphicsUnit.Point);
        using var white = new SolidBrush(Color.White);
        using var grey = new SolidBrush(Color.FromArgb(170, 170, 180));
        using var amber = new SolidBrush(Color.FromArgb(255, 190, 60));

        g.DrawString(st.Gear.ToString(), big, white, 10 * s, 2 * s);
        g.DrawString($"/ {st.GearCount}", small, grey, 12 * s, 84 * s);

        var modeBrush = st.Mode == "ERG" ? amber : white;
        g.DrawString(st.Mode, mid, modeBrush, 100 * s, 12 * s);
        g.DrawString(st.Detail, small, grey, 100 * s, 38 * s);

        PaintHold(g, s, small);

        if (st.Warning is { } w)
        {
            g.DrawString(w, small, amber, new RectangleF(100 * s, 56 * s, Width - 104 * s, 30 * s));
        }

        Dot(g, s, 100, "trainer", st.Trainer);

        void PaintHold(Graphics gr, float sc, Font font)
        {
            if (_hold is not { } h) return;
            var now = DateTime.UtcNow;
            double held = (now - h.StartUtc).TotalMilliseconds;
            if (held < 110 && h.Stage == HoldStage.Started) return;
            double p = Math.Clamp(held / h.DurationMs, 0, 1);
            int alpha = 255;
            if (h.Stage == HoldStage.Fired) { p = 1; alpha = (int)(255 * Math.Clamp(1 - (now - _holdEndUtc).TotalMilliseconds / 450, 0, 1)); }
            else if (h.Stage == HoldStage.Released)
            {
                double t = Math.Clamp((now - _holdEndUtc).TotalMilliseconds / 200, 0, 1);
                p = Math.Clamp((_holdEndUtc - h.StartUtc).TotalMilliseconds / h.DurationMs, 0, 1) * (1 - t);
                alpha = (int)(255 * (1 - t));
            }
            // a bar across the window above the dots: "B held: ERG / SIM", filling to the right
            var bar = new RectangleF(100 * sc, 58 * sc, Width - 112 * sc, 22 * sc);
            using var back = new SolidBrush(Color.FromArgb(alpha * 60 / 255, 255, 255, 255));
            using var fill = new SolidBrush(Color.FromArgb(alpha, h.Stage == HoldStage.Fired ? Color.FromArgb(80, 210, 120) : Color.FromArgb(255, 190, 60)));
            using var text = new SolidBrush(Color.FromArgb(alpha, 18, 18, 22));
            using var path = Rounded(Rectangle.Round(bar), (int)(11 * sc));
            gr.FillPath(back, path);
            var clip = gr.Clip;
            gr.SetClip(new RectangleF(bar.X, bar.Y, (float)(bar.Width * p), bar.Height));
            gr.FillPath(fill, path);
            gr.Clip = clip;
            using var white = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
            gr.DrawString(h.Stage == HoldStage.Fired ? "switched" : "hold B: ERG / SIM", font, p > 0.5 ? text : white,
                bar, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        }
        Dot(g, s, 160, "click", st.Click);
        Dot(g, s, 200, "app", st.App);

        void Dot(Graphics gr, float sc, float x, string label, LinkDot state)
        {
            using var b = new SolidBrush(state switch
            {
                LinkDot.On => Color.FromArgb(80, 210, 120),
                LinkDot.Reconnecting => Color.FromArgb(255, 190, 60),
                _ => Color.FromArgb(230, 80, 70),
            });
            gr.FillEllipse(b, x * sc, 94 * sc, 8 * sc, 8 * sc);
            gr.DrawString(label, small, grey, (x + 9) * sc, 89 * sc);
        }
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
