using Microsoft.Win32;
using TrainerBridge.Core;

namespace TrainerBridge.Setup;

/// <summary>Start at Windows sign-in (the current user's Run key) and shortcuts on the desktop and in the Start menu.</summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "TrainerBridge";
    const string ShortcutName = "Trainer Bridge.lnk";

    static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("no process path");

    public static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName);
    public static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);

    /// <summary>True when Windows starts this exe at sign-in.</summary>
    public static bool AtSignIn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string cmd && cmd.Contains(Exe, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunName, $"\"{Exe}\"");
            else if (key.GetValue(RunName) is not null) key.DeleteValue(RunName);
            Log.Info($"setup: start at sign-in {(value ? "on" : "off")}");
        }
    }

    public static bool HasShortcut(string path) => File.Exists(path);

    public static void SetShortcut(string path, bool on)
    {
        if (!on)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = Exe;
        link.WorkingDirectory = Path.GetDirectoryName(Exe);
        link.Description = "ERG and virtual gears for MyWhoosh";
        link.IconLocation = Exe + ",0";
        link.Save();
        Log.Info($"setup: shortcut {path}");
    }
}
