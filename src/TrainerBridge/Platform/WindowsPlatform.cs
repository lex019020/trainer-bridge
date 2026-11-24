using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Ble;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;
using TrainerBridge.Net;
using TrainerBridge.Ui;

namespace TrainerBridge.Platform;

/// <summary>Windows implementation: WinRT Bluetooth LE, Bonjour dns-sd.exe, GDI screen capture, SendInput.</summary>
sealed class WindowsPlatform : IPlatform
{
    public ITrainerDevice CreateTrainer(string address) => new TrainerClient(address);
    public IClickDevice CreateClick(string address, ClickKeepAlive keepAlive, int keepAliveSeconds) =>
        new ClickClient(address, keepAlive, keepAliveSeconds, verbose: false);
    public IPowerMeterDevice CreatePowerMeter(string address) => new PowerMeterClient(address);
    public IMdnsAdvertiser CreateMdns() => new MdnsAdvertiser();

    public IScreen Screen { get; } = new WinScreen();
    public IPointer Pointer { get; } = new WinPointer();
    public IKeyboard Keyboard { get; } = new WinKeyboard();
    public IForegroundApp Foreground { get; } = new WinForeground();
}

/// <summary>The primary screen through GDI (physical pixels: the app is per-monitor DPI aware).</summary>
sealed class WinScreen : IScreen
{
    static Rectangle Bounds => System.Windows.Forms.Screen.PrimaryScreen!.Bounds;

    public (int Width, int Height) Size => (Bounds.Width, Bounds.Height);

    public byte[] Capture(int x, int y, int width, int height, out int stride)
    {
        var b = Bounds;
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.X + x, b.Y + y, 0, 0, bmp.Size);
        var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            stride = data.Stride;
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>All monitors, as one JPEG (to see what MyWhoosh showed when a Click button was pressed).</summary>
    public string SaveJpeg(string dir, string tag)
    {
        var r = SystemInformation.VirtualScreen;
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss.fff}-{tag}.jpg");
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
        bmp.Save(path, codec, ep);
        return path;
    }
}

/// <summary>Mouse clicks through SetCursorPos + SendInput (MyWhoosh accepts these), pointer put back afterwards.</summary>
sealed class WinPointer : IPointer
{
    public void Click(int x, int y)
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        x += screen.X; y += screen.Y;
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
}

sealed class WinKeyboard : IKeyboard
{
    public string Down(string key) => KeySender.Down(key);
    public string Up(string key) => KeySender.Up(key);
}

sealed class WinForeground : IForegroundApp
{
    public string ProcessName
    {
        get
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
            catch (ArgumentException) { return "?"; }
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
