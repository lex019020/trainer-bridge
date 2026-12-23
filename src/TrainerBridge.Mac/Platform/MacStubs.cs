using System.Diagnostics;
using AppKit;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Platform;

/// <summary>
/// Detects whether MyWhoosh is running on macOS and starts it with <c>open -a</c>.
/// Safe to call from any thread (uses Process.GetProcesses and NSWorkspace).
/// </summary>
sealed class MacMyWhooshApp : IAppLauncher
{
    public bool IsRunning
    {
        get
        {
            try
            {
                foreach (var app in NSWorkspace.SharedWorkspace.RunningApplications)
                {
                    if (Matches(app.LocalizedName) || Matches(app.BundleIdentifier) || Matches(app.ExecutableUrl?.LastPathComponent))
                        return true;
                }
            }
            catch
            {
                // Fall back to BSD process list if NSWorkspace isn't reachable from a background thread.
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try { if (Matches(p.ProcessName)) return true; }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            }
            return false;
        }
    }

    public bool Launch()
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add("MyWhoosh");
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (Exception ex)
        {
            Log.Warn($"mac: could not launch MyWhoosh: {ex.Message}");
            return false;
        }
    }

    static bool Matches(string? text) =>
        !string.IsNullOrEmpty(text) && text.Contains("mywhoosh", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Milestone 1 placeholder until ScreenCaptureKit screen capture is added.</summary>
sealed class NullScreen : IScreen
{
    public (int Width, int Height) Size => (0, 0);

    public byte[] Capture(int x, int y, int width, int height, out int stride)
    {
        stride = 0;
        return [];
    }

    public string SaveJpeg(string dir, string tag) => "";
}

/// <summary>Milestone 1 placeholder until CGEvent pointer input is added.</summary>
sealed class NullPointer : IPointer
{
    public void Click(int x, int y) { }
    public void Wheel(int x, int y, int notches, bool horizontal = false) { }
    public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { }
}

/// <summary>Keyboard events are not used by MyWhoosh.</summary>
sealed class NullKeyboard : IKeyboard
{
    public string Down(string key) => $"mac: key down {key} ignored";
    public string Up(string key) => $"mac: key up {key} ignored";
}

/// <summary>
/// Milestone 1 placeholder: returns "?" while <see cref="NullScreen"/> is active so ScreenWatcher / MenuNavigator /
/// JunctionChooser do not try to inspect empty screenshots.
/// </summary>
sealed class NullForegroundApp : IForegroundApp
{
    public string ProcessName => "?";
}
