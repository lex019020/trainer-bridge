using System.Diagnostics;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>Presses a keyboard key for MyWhoosh (route choice at junctions), only while MyWhoosh is in front.</summary>
static class KeySender
{
    /// <summary>Taps the key (down, short pause, up) if MyWhoosh is in front. Returns what happened, for the log.</summary>
    public static string Press(string keyName, int holdMs = 60)
    {
        var r = Down(keyName);
        if (!r.StartsWith("down")) return r;
        Thread.Sleep(holdMs);
        return Up(keyName) + $" after {holdMs} ms";
    }

    /// <summary>Key down (MyWhoosh steers while a key is held), only if MyWhoosh is in front.</summary>
    public static string Down(string keyName)
    {
        if (!Enum.TryParse<Keys>(keyName, ignoreCase: true, out var key)) return $"unknown key '{keyName}'";
        var proc = ForegroundProcess();
        if (!proc.Contains("whoosh", StringComparison.OrdinalIgnoreCase)) return $"not sent: {proc} is in front, not MyWhoosh";
        return Send(key, up: false) ? $"down {key} ({proc})" : $"SendInput failed ({Marshal.GetLastWin32Error()})";
    }

    /// <summary>Key up; always sent, so a held key is never left down.</summary>
    public static string Up(string keyName)
    {
        if (!Enum.TryParse<Keys>(keyName, ignoreCase: true, out var key)) return $"unknown key '{keyName}'";
        return Send(key, up: true) ? $"up {key}" : $"SendInput failed ({Marshal.GetLastWin32Error()})";
    }

    static string ForegroundProcess()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        try { return Process.GetProcessById((int)pid).ProcessName; }
        catch (ArgumentException) { return "?"; }
    }

    static bool Send(Keys key, bool up)
    {
        ushort vk = (ushort)key;
        ushort scan = (ushort)MapVirtualKey(vk, 0); // MAPVK_VK_TO_VSC
        uint flags = (IsExtended(key) ? 0x0001u : 0) | (up ? 0x0002u : 0); // KEYEVENTF_EXTENDEDKEY, KEYEVENTF_KEYUP
        var input = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    static bool IsExtended(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Insert or Keys.Delete
        or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    // INPUT is a union; the mouse variant is the largest, so pad to its size.
    [StructLayout(LayoutKind.Explicit)]
    struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
