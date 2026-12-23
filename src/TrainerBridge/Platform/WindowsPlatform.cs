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
sealed class WindowsPlatform(bool parkPointer = false, string myWhooshLaunch = "", string zwiftLauncher = "") : IPlatform
{
    public ITrainerDevice CreateTrainer(string address) => new TrainerClient(address);
    public IClickDevice CreateClick(string address, ClickKeepAlive keepAlive, int keepAliveSeconds, ClickSide side = ClickSide.Right) =>
        new ClickClient(address, keepAlive, keepAliveSeconds, verbose: false, side);
    public IPowerMeterDevice CreatePowerMeter(string address, string label = "meter") => new PowerMeterClient(address, label);
    public ICadenceDevice CreateCadenceSensor(string address) => new CadenceSensorClient(address);
    public IMdnsAdvertiser CreateMdns() => new MdnsAdvertiser();

    public IScreen Screen { get; } = new WinScreen();
    public IPointer Pointer { get; } = new WinPointer(parkPointer);
    public IKeyboard Keyboard { get; } = new WinKeyboard();
    public IForegroundApp Foreground { get; } = new WinForeground();
    public IAppLauncher MyWhoosh { get; } = new WinApp("MyWhoosh", myWhooshLaunch);
    ITextReader? _text;
    public ITextReader? Text => _text ??= new WinOcr(Screen);
    IZwiftApp? _zwift;
    public IZwiftApp? Zwift => _zwift ??= new WinZwift(Screen, Pointer, Text, zwiftLauncher);
}

/// <summary>
/// An app found by its process name and started through the shell: a Microsoft Store app as
/// "shell:AppsFolder\{package family}!{app id}" (through explorer.exe), or a path to an .exe.
/// </summary>
sealed class WinApp(string processName, string launch) : IAppLauncher
{
    public bool IsRunning
    {
        get
        {
            var found = Process.GetProcessesByName(processName);
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }
    }

    public bool Launch()
    {
        if (string.IsNullOrWhiteSpace(launch)) return false;
        var start = launch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("explorer.exe", launch) { UseShellExecute = true }
            : new ProcessStartInfo(launch) { UseShellExecute = true };
        using var p = Process.Start(start);
        return true;
    }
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

/// <summary>
/// Mouse clicks through SetCursorPos + SendInput (MyWhoosh accepts these). Afterwards the pointer goes back where it
/// was, or, when parked, to the bottom right corner: the arrow then lies outside the screen and hovers nothing.
/// </summary>
sealed class WinPointer(bool park) : IPointer
{
    // about one frame (60 Hz) for the game to see the pointer before the button, and the button down before up
    DateTime _lastUse = DateTime.MinValue;

    public void Click(int x, int y) => WithPointer(() =>
    {
        // after a pause MyWhoosh takes the first mouse event to show its pointer again and drops a click with it:
        // wake it with a move first (150 ms was not enough in the garage: the first "+" on a card after a pause was lost
        // every time, 2026-11-28)
        if (DateTime.UtcNow - _lastUse > TimeSpan.FromSeconds(1.5))
        {
            MoveTo(x - 20, y);
            Thread.Sleep(350);
        }
        // widgets take a press only once they have seen the hover; over a ride (the workout summary) MyWhoosh draws
        // fewer frames and lost a click with 35 ms: a nudge gives it a second move, and the press lasts a few frames too
        MoveTo(x + 1, y);
        Thread.Sleep(40);
        MoveTo(x, y);
        Thread.Sleep(50);
        Send(MOUSEEVENTF_LEFTDOWN, 0, 0);
        Thread.Sleep(50);
        Send(MOUSEEVENTF_LEFTUP, 0, 0);
        Thread.Sleep(10);
    });

    public void Wheel(int x, int y, int notches, bool horizontal = false) => WithPointer(() =>
    {
        MoveTo(x, y);
        Thread.Sleep(40);
        for (int i = 0; i < Math.Abs(notches); i++)
        {
            // WHEEL_DELTA = 120 per notch; mouseData is signed
            Send(horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)(Math.Sign(notches) * 120)));
            Thread.Sleep(30);
        }
        Thread.Sleep(40);
    });

    public void Drag(int x1, int y1, int x2, int y2, int ms = 300) => WithPointer(() =>
    {
        MoveTo(x1, y1);
        Thread.Sleep(40);
        Send(MOUSEEVENTF_LEFTDOWN, 0, 0);
        int steps = Math.Max(5, ms / 15);
        for (int i = 1; i <= steps; i++)
        {
            MoveTo(x1 + (x2 - x1) * i / steps, y1 + (y2 - y1) * i / steps);
            Thread.Sleep(ms / steps);
        }
        Thread.Sleep(60);
        Send(MOUSEEVENTF_LEFTUP, 0, 0);
        Thread.Sleep(40);
    });

    /// <summary>Runs <paramref name="act"/> and puts the pointer back where it was.</summary>
    void WithPointer(Action act)
    {
        GetCursorPos(out var old);
        try { act(); }
        finally
        {
            _lastUse = DateTime.UtcNow;
            if (park)
            {
                var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                SetCursorPos(screen.Right - 1, screen.Bottom - 1);
            }
            else SetCursorPos(old.X, old.Y);
        }
    }

    /// <summary>SetCursorPos plus an absolute SendInput move, so the game sees the pointer there before a button.</summary>
    static void MoveTo(int x, int y)
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        SetCursorPos(x + screen.X, y + screen.Y);
        int nx = (int)Math.Round(x * 65535.0 / Math.Max(1, screen.Width - 1));
        int ny = (int)Math.Round(y * 65535.0 / Math.Max(1, screen.Height - 1));
        Send(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, nx, ny);
    }

    const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004,
        MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000, MOUSEEVENTF_ABSOLUTE = 0x8000;

    static void Send(uint flags, int dx, int dy, uint data = 0)
    {
        var input = new INPUT { type = 0, mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } };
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
