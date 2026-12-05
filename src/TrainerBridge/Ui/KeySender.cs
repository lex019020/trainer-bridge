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
        if (Parse(keyName) is not { } key) return $"unknown key '{keyName}'";
        var proc = ForegroundProcess();
        if (!proc.Contains("whoosh", StringComparison.OrdinalIgnoreCase)) return $"not sent: {proc} is in front, not MyWhoosh";
        return Send(key, up: false) ? $"down {key} ({proc})" : $"SendInput failed ({Marshal.GetLastWin32Error()})";
    }

    /// <summary>Key up; always sent, so a held key is never left down.</summary>
    public static string Up(string keyName)
    {
        if (Parse(keyName) is not { } key) return $"unknown key '{keyName}'";
        return Send(key, up: true) ? $"up {key}" : $"SendInput failed ({Marshal.GetLastWin32Error()})";
    }

    static readonly HashSet<string> Warned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One key by its name ("H", "Left", "D1"; any case), or null. Enum.TryParse alone also takes numbers ("65") and
    /// lists of flags ("Control, A"), and the modifier bits would be cut off silently by the 16-bit key code.
    /// </summary>
    internal static Keys? Parse(string keyName)
    {
        bool name = keyName.Length > 0 && char.IsLetter(keyName[0]) && keyName.All(char.IsLetterOrDigit);
        if (name && Enum.TryParse<Keys>(keyName, ignoreCase: true, out var key) && Enum.IsDefined(key) && (int)key is > 0 and <= 0xFE)
            return key;
        // (a setting, pressed again and again: said once)
        lock (Warned)
            if (Warned.Add(keyName)) Log.Warn($"keys: '{keyName}' is not a key name (like H, Left or D1): not sent");
        return null;
    }

    static string ForegroundProcess()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        // gone meanwhile: no such id, or it exited between the lookup and its name
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return "?"; }
    }

    static bool Send(Keys key, bool up)
    {
        ushort vk = (ushort)key;
        ushort scan = (ushort)MapVirtualKey(vk, 0); // MAPVK_VK_TO_VSC
        uint flags = (IsExtended(key) ? 0x0001u : 0) | (up ? 0x0002u : 0); // KEYEVENTF_EXTENDEDKEY, KEYEVENTF_KEYUP
        var input = new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };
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

    // INPUT is a type and a union whose largest member is the mouse one; sequential layout puts the union where Windows
    // expects it (after 4 bytes in a 32-bit process, 8 in a 64-bit one) and pads INPUT to the right size.
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] MOUSEINPUT mi;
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
