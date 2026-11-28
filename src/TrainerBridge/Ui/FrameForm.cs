using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Menus;

namespace TrainerBridge.Ui;

/// <summary>
/// The menu frame: a ring around the selected button that follows its outline (each corner's radius, a small gap
/// away), drawn antialiased with per-pixel alpha in its own click-through window, left out of screen captures. It
/// glides to the next button on the same screen like a focus ring, fades in on a new screen and fades out when the
/// screen changes.
/// </summary>
sealed class FrameForm : Form
{
    /// <summary>The ring's gap to the button and its width (at 96 dpi; scaled by the screen's dpi).</summary>
    const float Gap = 3f, Ring = 4.5f;
    const double GlideMs = 140, FadeMs = 90;

    readonly Color _color;
    readonly bool _excludeFromCapture;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };

    // the outline shown now (it moves towards _to), from where it glides, and the fade
    Geometry _shown, _from, _to;
    DateTime _glideStart;
    double _alpha, _alphaFrom, _alphaTo;
    DateTime _fadeStart;
    bool _visible;

    public FrameForm(Color color, bool excludeFromCapture)
    {
        _color = color;
        _excludeFromCapture = excludeFromCapture;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "Trainer Bridge frame";
        _timer.Tick += (_, _) => Animate();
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
        if (_excludeFromCapture) SetWindowDisplayAffinity(Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
    }

    /// <summary>How far out from the button the middle of the ring runs (screen pixels).</summary>
    public float RingMiddle => (Gap + Ring / 2) * DeviceDpi / 96f;

    /// <summary>The button's outline in screen pixels and the screen it is on (null hides the frame).</summary>
    public void SetShape(Shape? shape, string? screen, double glideMs = GlideMs)
    {
        if (shape is not { } s)
        {
            FadeTo(0);
            return;
        }
        var target = Geometry.Of(s);
        bool glide = _visible && _alphaTo > 0 && screen == _screen && !_shown.IsEmpty;
        _screen = screen;
        if (target.Equals(_to) && _alphaTo > 0) return;
        _from = glide ? _shown : target;
        _to = target;
        _glideStart = DateTime.UtcNow;
        _glideMs = glideMs;
        if (!glide) _shown = target;
        FadeTo(1);
        Start();
    }

    string? _screen;
    double _glideMs = GlideMs;

    void FadeTo(double alpha)
    {
        if (alpha == _alphaTo) return;
        _alphaFrom = _alpha;
        _alphaTo = alpha;
        _fadeStart = DateTime.UtcNow;
        Start();
    }

    void Start()
    {
        if (!_timer.Enabled) _timer.Start();
        Animate();
    }

    void Animate()
    {
        var now = DateTime.UtcNow;
        double g = Math.Clamp((now - _glideStart).TotalMilliseconds / Math.Max(1, _glideMs), 0, 1);
        double f = Math.Clamp((now - _fadeStart).TotalMilliseconds / FadeMs, 0, 1);
        double ease = 1 - Math.Pow(1 - g, 3);
        _shown = Geometry.Lerp(_from, _to, ease);
        _alpha = _alphaFrom + (_alphaTo - _alphaFrom) * f;
        if (g >= 1 && f >= 1) _timer.Stop();
        if (_alpha <= 0.001)
        {
            if (_visible) { Hide(); _visible = false; }
            return;
        }
        if (!_visible) { Show(); _visible = true; }
        Render();
    }

    void Render()
    {
        float s = DeviceDpi / 96f, gap = Gap * s, ring = Ring * s;
        float pad = gap + ring + 3;
        var b = _shown;
        int left = (int)Math.Floor(b.X - pad), top = (int)Math.Floor(b.Y - pad);
        int w = (int)Math.Ceiling(b.W + 2 * pad) + 1, h = (int)Math.Ceiling(b.H + 2 * pad) + 1;
        if (w <= 0 || h <= 0) return;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var gr = Graphics.FromImage(bmp))
        {
            gr.SmoothingMode = SmoothingMode.AntiAlias;
            gr.PixelOffsetMode = PixelOffsetMode.HighQuality;
            gr.Clear(Color.Transparent);
            DrawRing(gr, new RectangleF(b.X - left, b.Y - top, b.W, b.H), b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft, s, _color);
        }
        Present(bmp, left, top, (byte)Math.Round(255 * _alpha));
    }

    /// <summary>Debug: the frame as it shows now, drawn onto a screen capture (the window itself is left out of captures).</summary>
    public void Compose(Graphics g, Point origin)
    {
        if (!_visible || _alpha < 0.05) return;
        var b = _shown;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawRing(g, new RectangleF(b.X - origin.X, b.Y - origin.Y, b.W, b.H), b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft,
            DeviceDpi / 96f, Color.FromArgb((int)(255 * _alpha), _color));
        g.Restore(state);
    }

    /// <summary>The ring around a button's outline (<paramref name="rect"/> and its corners' radii), dpi scale <paramref name="s"/>.</summary>
    public static void DrawRing(Graphics gr, RectangleF rect, float tl, float tr, float br, float bl, float s, Color color)
    {
        var g = new Geometry(rect.X, rect.Y, rect.Width, rect.Height, tl, tr, br, bl);
        float gap = Gap * s, ring = Ring * s;
        using var ringPath = new GraphicsPath(FillMode.Alternate);
        using (var outerEdge = Outline(rect, g, gap + ring)) ringPath.AddPath(outerEdge, false);
        using (var innerEdge = Outline(rect, g, gap)) ringPath.AddPath(innerEdge, false);
        using (var fill = new SolidBrush(color)) gr.FillPath(fill, ringPath);
        // dark edges on both sides: the ring shows on white screens and on dark ones
        using (var outer = new Pen(Color.FromArgb(190, 20, 22, 28), 1.4f * s))
        using (var path = Outline(rect, g, gap + ring + 0.6f * s)) gr.DrawPath(outer, path);
        using (var inner = new Pen(Color.FromArgb(150, 20, 22, 28), 1f * s))
        using (var path = Outline(rect, g, gap - 0.4f * s)) gr.DrawPath(inner, path);
    }

    /// <summary>The button's outline grown by <paramref name="d"/>: each corner's radius grows by d too (concentric).</summary>
    static GraphicsPath Outline(RectangleF r, Geometry g, float d)
    {
        var p = new GraphicsPath();
        float x0 = r.X - d, y0 = r.Y - d, x1 = r.Right + d, y1 = r.Bottom + d;
        float maxR = Math.Min(x1 - x0, y1 - y0) / 2;
        float tl = Math.Min(g.TopLeft + d, maxR), tr = Math.Min(g.TopRight + d, maxR), br = Math.Min(g.BottomRight + d, maxR), bl = Math.Min(g.BottomLeft + d, maxR);
        Corner(p, x0, y0, tl, 180);
        Corner(p, x1 - 2 * tr, y0, tr, 270);
        Corner(p, x1 - 2 * br, y1 - 2 * br, br, 0);
        Corner(p, x0, y1 - 2 * bl, bl, 90);
        p.CloseFigure();
        return p;

        static void Corner(GraphicsPath path, float x, float y, float radius, float start)
        {
            if (radius < 0.5f)
            {
                // a sharp corner: the point itself (x, y is the corner's box, its size 2r = 0)
                path.AddLine(x, y, x, y);
                return;
            }
            path.AddArc(x, y, 2 * radius, 2 * radius, start, 90);
        }
    }

    void Present(Bitmap bmp, int left, int top, byte alpha)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc), hBitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(memDc, hBitmap);
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { x = left, y = top };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2); // ULW_ALPHA
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memDc, old);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>An outline with float coordinates, to glide between two.</summary>
    readonly record struct Geometry(float X, float Y, float W, float H, float TopLeft, float TopRight, float BottomRight, float BottomLeft)
    {
        public bool IsEmpty => W <= 0 || H <= 0;
        public static Geometry Of(Shape s) => new(s.X, s.Y, s.W, s.H, s.TopLeft, s.TopRight, s.BottomRight, s.BottomLeft);
        public static Geometry Lerp(Geometry a, Geometry b, double t)
        {
            float L(float u, float v) => (float)(u + (v - u) * t);
            return new(L(a.X, b.X), L(a.Y, b.Y), L(a.W, b.W), L(a.H, b.H), L(a.TopLeft, b.TopLeft), L(a.TopRight, b.TopRight),
                L(a.BottomRight, b.BottomRight), L(a.BottomLeft, b.BottomLeft));
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}
