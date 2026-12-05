using System.Diagnostics;
using TrainerBridge.Core;

namespace TrainerBridge.Setup;

/// <summary>Opens a link, a settings page or a folder as Explorer would; a failure is only logged (the window carries on).</summary>
static class Shell
{
    public static void Open(string target, string arguments = "")
    {
        try { Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn($"setup: cannot open {target}{(arguments.Length > 0 ? " " + arguments : "")}: {ex.Message}"); }
    }
}
