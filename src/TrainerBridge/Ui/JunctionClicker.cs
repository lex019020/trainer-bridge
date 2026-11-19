using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>
/// Chooses the road at a MyWhoosh junction: finds the direction tiles on the screen and clicks the wanted one with the
/// mouse (MyWhoosh has no key or network command for it), then puts the pointer back.
/// </summary>
static class JunctionClicker
{
    static readonly object Gate = new();

    /// <summary>Junction tiles on the primary screen now (screen coordinates), empty when there are none.</summary>
    public static IReadOnlyList<JunctionTile> Find()
    {
        var screen = Screen.PrimaryScreen!.Bounds;
        var tiles = Capture(screen);
        return screen.X == 0 && screen.Y == 0 ? tiles : tiles.Select(t => t with { X = t.X + screen.X, Y = t.Y + screen.Y }).ToList();
    }

    public static bool MyWhooshInFront() => ForegroundProcess().Contains("whoosh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tiles on the screen now, e.g. "[straight] right" (the chosen one in brackets), or "none".</summary>
    public static string Describe()
    {
        var tiles = Capture(Screen.PrimaryScreen!.Bounds);
        return tiles.Count == 0 ? "none" : List(tiles);
    }

    /// <summary>
    /// Clicks the tile for <paramref name="dir"/> if MyWhoosh shows junction tiles.
    /// TilesShown is false when there are none (the button can then do something else).
    /// </summary>
    public static (bool TilesShown, string Result) Choose(TurnDirection dir)
    {
        lock (Gate)
        {
            var screen = Screen.PrimaryScreen!.Bounds;
            var tiles = Capture(screen);
            if (tiles.Count == 0) return (false, "no junction tiles");
            string list = List(tiles);
            var want = tiles.FirstOrDefault(t => t.Direction == dir);
            if (want is null) return (true, $"{list}: no {dir} here");
            if (want.Selected) return (true, $"{list}: {dir} already chosen");
            var front = ForegroundProcess();
            if (!front.Contains("whoosh", StringComparison.OrdinalIgnoreCase)) return (true, $"{list}: not clicked, {front} is in front");

            var sw = Stopwatch.StartNew();
            Click(screen.X + want.X, screen.Y + want.Y, screen);
            Thread.Sleep(300);
            var after = Capture(screen);
            bool ok = after.Any(t => t.Selected && t.Direction == dir);
            return (true, $"{list}: clicked {dir} at {want.X},{want.Y} -> {(ok ? "chosen" : $"not confirmed ({(after.Count == 0 ? "tiles gone" : List(after))})")} in {sw.ElapsedMilliseconds} ms");
        }
    }

    static string List(IReadOnlyList<JunctionTile> tiles) =>
        string.Join(" ", tiles.Select(t =>
        {
            string a = t.Direction.ToString().ToLowerInvariant(); // plain ASCII: the log goes through consoles
            return t.Selected ? $"[{a}]" : a;
        }));

    static IReadOnlyList<JunctionTile> Capture(Rectangle screen)
    {
        var band = JunctionDetector.Band(screen.Width, screen.Height);
        using var bmp = new Bitmap(band.Width, band.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(screen.X + band.X, screen.Y + band.Y, 0, 0, bmp.Size);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return JunctionDetector.Detect(bytes, bmp.Width, bmp.Height, data.Stride, band.X, band.Y, screen.Width, screen.Height);
        }
        finally { bmp.UnlockBits(data); }
    }

    static void Click(int x, int y, Rectangle screen)
    {
        GetCursorPos(out var old);
        SetCursorPos(x, y);
        // also an absolute move through SendInput, so the game sees the pointer over the tile before the click
        int nx = (int)Math.Round((x - screen.X) * 65535.0 / Math.Max(1, screen.Width - 1));
        int ny = (int)Math.Round((y - screen.Y) * 65535.0 / Math.Max(1, screen.Height - 1));
        Send(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, nx, ny);
        Thread.Sleep(40);
        Send(MOUSEEVENTF_LEFTDOWN, 0, 0);
        Thread.Sleep(50);
        Send(MOUSEEVENTF_LEFTUP, 0, 0);
        Thread.Sleep(40);
        SetCursorPos(old.X, old.Y);
    }

    static string ForegroundProcess()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        try { return Process.GetProcessById((int)pid).ProcessName; }
        catch (ArgumentException) { return "?"; }
    }

    const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_ABSOLUTE = 0x8000;

    static void Send(uint flags, int dx, int dy)
    {
        var input = new INPUT { type = 0, mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = flags } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
