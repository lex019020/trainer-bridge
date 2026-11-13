using System.Diagnostics;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>Presses a keyboard key for MyWhoosh (route choice at junctions), only while MyWhoosh is in front.</summary>
static class KeySender
{
    /// <summary>Sends the key if the foreground window belongs to MyWhoosh. Returns what happened, for the log.</summary>
    public static string Press(string keyName)
    {
        if (!Enum.TryParse<Keys>(keyName, ignoreCase: true, out var key)) return $"unknown key '{keyName}'";
        var fg = GetForegroundWindow();
        GetWindowThreadProcessId(fg, out uint pid);
        string proc;
        try { proc = Process.GetProcessById((int)pid).ProcessName; }
        catch (ArgumentException) { proc = "?"; }
        if (!proc.Contains("whoosh", StringComparison.OrdinalIgnoreCase)) return $"not sent: {proc} is in front, not MyWhoosh";

        ushort vk = (ushort)key;
        ushort scan = (ushort)MapVirtualKey(vk, 0); // MAPVK_VK_TO_VSC
        uint ext = IsExtended(key) ? 0x0001u : 0; // KEYEVENTF_EXTENDEDKEY
        var down = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = ext } };
        var up = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = ext | 0x0002 } }; // KEYEVENTF_KEYUP
        uint sent = SendInput(1, [down], Marshal.SizeOf<INPUT>());
        Thread.Sleep(40);
        sent += SendInput(1, [up], Marshal.SizeOf<INPUT>());
        return sent == 2 ? $"{key} sent to {proc}" : $"SendInput failed ({Marshal.GetLastWin32Error()})";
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
