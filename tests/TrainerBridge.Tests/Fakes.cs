using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

/// <summary>
/// A 1920×1080 BGRA screen: grey with the probe colours of a screen painted in, a real screenshot, or frames that
/// follow one another (<see cref="Next"/>: a click moves MyWhoosh on).
/// </summary>
sealed class FakeScreen : IScreen
{
    public const int W = 1920, H = 1080;
    readonly Queue<byte[]> _next = new();
    // swapped whole (Show, Next): a capture on another thread (the watcher) never sees half a frame
    volatile byte[] _px;

    public FakeScreen(MenuScreen? s = null) => _px = Painted(s);

    public FakeScreen(byte[] first, params byte[][] next)
    {
        _px = first;
        foreach (var f in next) _next.Enqueue(f);
    }

    /// <summary>The pixels shown now (BGRA).</summary>
    public byte[] Px => _px;

    /// <summary>Grey with the probe colours of <paramref name="s"/> (nothing but grey for null).</summary>
    public void Show(MenuScreen? s) => _px = Painted(s);

    /// <summary>The next queued frame, if there is one.</summary>
    public void Next() { lock (_next) if (_next.Count > 0) _px = _next.Dequeue(); }

    public void Fill(int x, int y, int w, int h, int rgb) => Fill(_px, x, y, w, h, rgb);

    /// <summary>Copies a part of the picture to another place in it (not onto itself).</summary>
    public void Copy(int x, int y, int w, int h, int toX, int toY)
    {
        var px = _px;
        for (int row = 0; row < Math.Min(h, H - toY); row++)
            Array.Copy(px, ((y + row) * W + x) * 4, px, ((toY + row) * W + toX) * 4, w * 4);
    }

    static void Fill(byte[] px, int x, int y, int w, int h, int rgb)
    {
        for (int yy = Math.Max(0, y); yy < Math.Min(H, y + h); yy++)
            for (int xx = Math.Max(0, x); xx < Math.Min(W, x + w); xx++)
            {
                int i = (yy * W + xx) * 4;
                px[i] = (byte)rgb; px[i + 1] = (byte)(rgb >> 8); px[i + 2] = (byte)(rgb >> 16); px[i + 3] = 255;
            }
    }

    static byte[] Painted(MenuScreen? s)
    {
        var px = new byte[W * H * 4];
        Fill(px, 0, 0, W, H, 0x777777);
        if (s is not null) foreach (var p in s.Probes) Fill(px, p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        return px;
    }

    /// <summary>A screenshot, scaled to 1920×1080.</summary>
    public static FakeScreen FromFile(string path)
    {
        var px = new byte[W * H * 4];
        using var src = new Bitmap(path);
        using var bmp = new Bitmap(src, new Size(W, H));
        var data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { for (int y = 0; y < H; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * W * 4, W * 4); }
        finally { bmp.UnlockBits(data); }
        return new FakeScreen(px);
    }

    public (int Width, int Height) Size => (W, H);

    public byte[] Capture(int x, int y, int width, int height, out int stride)
    {
        var px = _px;
        stride = width * 4;
        var r = new byte[stride * height];
        for (int row = 0; row < height; row++) Buffer.BlockCopy(px, ((y + row) * W + x) * 4, r, row * stride, stride);
        return r;
    }

    public string SaveJpeg(string dir, string tag) => "";
}

/// <summary>Records the clicks (screen pixels) and the other pointer actions; <c>onClick</c> lets the fake MyWhoosh react.</summary>
sealed class FakePointer(Action<(int X, int Y)>? onClick = null) : IPointer
{
    public List<(int X, int Y)> Clicks { get; } = [];
    public List<string> Other { get; } = [];

    public void Click(int x, int y)
    {
        lock (Clicks) Clicks.Add((x, y));
        onClick?.Invoke((x, y));
    }

    public void Wheel(int x, int y, int notches, bool horizontal = false) { lock (Other) Other.Add($"wheel {x},{y} {notches}{(horizontal ? " h" : "")}"); }
    public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { lock (Other) Other.Add($"drag {x1},{y1} {x2},{y2}"); }
}

/// <summary>The window in front (MyWhoosh unless told otherwise).</summary>
/// <summary>The same picture on a bigger screen (nearest pixel).</summary>
sealed class BiggerScreen(FakeScreen small, int w, int h) : IScreen
{
    public (int Width, int Height) Size => (w, h);

    public byte[] Capture(int x, int y, int width, int height, out int stride)
    {
        stride = width * 4;
        var px = new byte[stride * height];
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
                Array.Copy(small.Px, ((y + row) * FakeScreen.H / h * FakeScreen.W + (x + col) * FakeScreen.W / w) * 4, px, row * stride + col * 4, 4);
        return px;
    }

    public string SaveJpeg(string dir, string tag) => "";
}

sealed class FakeForeground(string name = "MyWhoosh") : IForegroundApp
{
    public string ProcessName { get; set; } = name;
}

/// <summary>
/// A clock that moves on only when something waits on it or the test moves it: every wait is instant, and what the
/// fake MyWhoosh does after a while (<see cref="After"/>) happens on the way.
/// </summary>
sealed class FakeClock : MenuClock
{
    readonly object _gate = new();
    readonly List<(DateTime At, Action Do)> _planned = [];
    DateTime _now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    public override DateTime UtcNow { get { lock (_gate) return _now; } }

    public override void Sleep(TimeSpan time, CancellationToken ct = default) => Advance(time);

    public override Task Delay(TimeSpan time, CancellationToken ct)
    {
        Advance(time);
        return Task.CompletedTask;
    }

    /// <summary>Moves the time on by <paramref name="time"/>; what was planned until then happens in its order.</summary>
    public void Advance(TimeSpan time)
    {
        DateTime until;
        lock (_gate) until = _now + time;
        for (;;)
        {
            Action next;
            lock (_gate)
            {
                int i = _planned.FindIndex(p => p.At <= until);
                if (i < 0) { if (until > _now) _now = until; return; }
                for (int j = i + 1; j < _planned.Count; j++) if (_planned[j].At < _planned[i].At) i = j;
                var due = _planned[i];
                _planned.RemoveAt(i);
                if (due.At > _now) _now = due.At;
                next = due.Do;
            }
            next();
        }
    }

    /// <summary>Does <paramref name="what"/> once the time has moved on by <paramref name="after"/>.</summary>
    public void After(TimeSpan after, Action what) { lock (_gate) _planned.Add((_now + after, what)); }
}
