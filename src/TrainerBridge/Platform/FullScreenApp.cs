using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TrainerBridge.Platform;

/// <summary>The window in front when it fills its screen: its app's process name and that screen (physical pixels).</summary>
readonly record struct FullScreenApp(string ProcessName, Rectangle Screen)
{
    /// <summary>
    /// The window in front, when it covers its whole screen (a film in VLC, a browser's full-screen video, MyWhoosh
    /// itself); null when it does not. A maximized window with a title bar does not count, even over an auto-hidden
    /// taskbar; nor does the desktop or the taskbar.
    /// </summary>
    public static FullScreenApp? Front()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return null;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null;
        if (!GetWindowRect(hwnd, out var r)) return null;
        var mon = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref info)) return null;
        var m = info.rcMonitor;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return null;
        const long WS_CAPTION = 0xC00000;
        if (IsZoomed(hwnd) && (GetWindowLongPtr(hwnd, -16).ToInt64() & WS_CAPTION) == WS_CAPTION) return null; // GWL_STYLE
        GetWindowThreadProcessId(hwnd, out uint pid);
        string name;
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch (ArgumentException) { return null; }   // (it has just quit)
        return new FullScreenApp(name, Rectangle.FromLTRB(m.Left, m.Top, m.Right, m.Bottom));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
