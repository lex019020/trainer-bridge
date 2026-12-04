using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Platform;

/// <summary>
/// The Zwift app on Windows, driven through its launcher, its log and its window only (no fixed pixels: its look changes
/// between versions). The launcher (signed in already) shows LET'S GO, found by its words (OCR) and clicked; the game
/// logs to <c>%LOCALAPPDATA%\Zwift\Logs\Log.txt</c> (<see cref="ZwiftLog"/>), so the bridge sees when it has connected
/// the left Click; a WM_CLOSE closes it (on its home and pairing screens it asks nothing), its window hidden at once
/// (quitting takes it about 8 s more: it signs out and lets the puck go). The launcher hands the game
/// the user's sign-in on its command line: the bridge never starts the game itself and never reads that.
/// </summary>
sealed class WinZwift(IScreen screen, IPointer pointer, ITextReader? text, string launcher) : IZwiftApp
{
    const string Game = "ZwiftApp";
    static readonly TimeSpan StartFor = TimeSpan.FromMinutes(2), PairFor = TimeSpan.FromMinutes(3), CloseFor = TimeSpan.FromSeconds(30);
    /// <summary>
    /// After "Comms established" (the game has enabled the puck by then: its battery and input requests follow in the same
    /// second), a moment for the rest of that exchange before the game is closed. Was 8 s until 2026-12-04.
    /// </summary>
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    /// <summary>How often the game's log is looked at while the bridge waits for it (only what was added is read).</summary>
    static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(500);
    /// <summary>No screen in the log that looks for devices by then (another version names them otherwise): ask for the press anyway.</summary>
    static readonly TimeSpan PressAnywayAfter = TimeSpan.FromSeconds(90);
    /// <summary>The largest picture the OCR is given at once (Windows.Media.Ocr has a limit; larger screens go in tiles).</summary>
    const int OcrTile = 2600;

    readonly Dictionary<string, (DateTime Written, long Length, DateTime? Paired)> _logs = [];
    /// <summary>PairAsync got the game going (else CloseAsync closes the launcher's window, if it shows).</summary>
    volatile bool _started;

    string Launcher => FindLauncher(launcher) ?? LauncherPath(launcher);

    /// <summary>The Zwift launcher as configured, or where Zwift installs it by default (whether or not it is there).</summary>
    public static string LauncherPath(string? configured) => string.IsNullOrWhiteSpace(configured)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Zwift", ZwiftInstall.LauncherName)
        : configured;

    /// <summary>
    /// The Zwift launcher on this computer (<see cref="ZwiftInstall"/>): the configured path, the installed Zwift app as
    /// Windows lists it, or one of the usual folders; null when none is there.
    /// </summary>
    public static string? FindLauncher(string? configured) =>
        ZwiftInstall.Find(configured, InstalledPrograms(),
            ZwiftInstall.UsualFolders(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FixedDrives()),
            File.Exists);

    /// <summary>The installed programs named Zwift that Windows lists (the uninstall entries: all users and this one, 64- and 32-bit).</summary>
    static IEnumerable<ZwiftInstall.Listed> InstalledPrograms()
    {
        const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                var found = new List<ZwiftInstall.Listed>();
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var list = root.OpenSubKey(Uninstall);
                    if (list is null) continue;
                    foreach (var name in list.GetSubKeyNames())
                    {
                        using var app = list.OpenSubKey(name);
                        if (app?.GetValue("DisplayName") is not string shown || !shown.Contains("Zwift", StringComparison.OrdinalIgnoreCase)) continue;
                        found.Add(new(shown, app.GetValue("Publisher") as string, app.GetValue("InstallLocation") as string,
                            app.GetValue("DisplayIcon") as string));
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                foreach (var f in found) yield return f;
            }
    }

    static IEnumerable<string> FixedDrives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch (IOException) { yield break; }
        foreach (var d in drives)
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; } catch (IOException) { ok = false; }
            if (ok) yield return d.RootDirectory.FullName;
        }
    }

    /// <summary>winget, Windows' package manager (on Windows 10 and 11 through the Store's App Installer), or null.</summary>
    public static string? Winget()
    {
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : null;
    }

    /// <summary>
    /// Installs the Zwift app with winget (its package Zwift.Zwift fetches Zwift's own installer from Zwift's site), in a
    /// console window of its own, so that the rider sees it and answers its questions and Windows' permission prompt.
    /// </summary>
    public static void InstallWithWinget()
    {
        const string Command = "winget install --id Zwift.Zwift --exact";
        using var _ = Process.Start(new ProcessStartInfo("cmd.exe", $"/c title Installing Zwift & {Command} & echo. & pause") { UseShellExecute = true });
    }

    static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwift", "Logs");

    public bool IsInstalled => FindLauncher(launcher) is not null;

    public bool IsRunning
    {
        get
        {
            var found = Process.GetProcessesByName(Game);
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }
    }

    public DateTime? LastPairedUtc(string address)
    {
        if (!Directory.Exists(LogDir)) return null;
        var suffix = ZwiftLog.Suffix(address);
        DateTime? last = null;
        lock (_logs)
            foreach (var f in Directory.GetFiles(LogDir, "Log*.txt"))
            {
                var info = new FileInfo(f);
                // read again only when the file changed (the game's log can be a few MB after a ride)
                if (!_logs.TryGetValue(f, out var seen) || seen.Written != info.LastWriteTimeUtc || seen.Length != info.Length)
                    _logs[f] = seen = (info.LastWriteTimeUtc, info.Length, ZwiftLog.LastConnected(ReadShared(f), suffix));
                if (seen.Paired is { } t && (last is null || t > last)) last = t;
            }
        return last;
    }

    public async Task<bool> PairAsync(string address, Action pressNow, CancellationToken ct)
    {
        var suffix = ZwiftLog.Suffix(address);
        var since = DateTime.UtcNow;
        _started = false;
        _started = await StartAsync(ct);
        if (!_started) { Log.Warn($"zwift: the game did not start in {StartFor.TotalMinutes:0} min"); return false; }
        if (!await WaitConnectedAsync(suffix, since, pressNow, ct)) return false;
        await Task.Delay(Settle, ct);     // the puck and the game finish their exchange
        return true;
    }

    /// <summary>Starts the launcher and presses LET'S GO (UPDATE LATER first if it offers an update) until the game runs.</summary>
    async Task<bool> StartAsync(CancellationToken ct)
    {
        if (text is null) { Log.Warn("zwift: no OCR on this computer: LET'S GO cannot be found"); return false; }
        Log.Info("zwift: starting the launcher");
        using (Process.Start(new ProcessStartInfo(Launcher) { UseShellExecute = true })) { }
        var until = DateTime.UtcNow + StartFor;
        var clicked = DateTime.MinValue;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(2000, ct);
            if (IsRunning) { Log.Info("zwift: the game runs"); return true; }
            if (DateTime.UtcNow - clicked < TimeSpan.FromSeconds(15)) continue;  // after a click the game takes a while to show
            if (Find("LET'S GO") is { } go) { Click(go); clicked = DateTime.UtcNow; }
            else if (Find("UPDATE LATER") is { } later) { Click(later); clicked = DateTime.UtcNow - TimeSpan.FromSeconds(12); }
        }
        return false;
    }

    /// <summary>
    /// Waits until the game's log says it connected the puck (after <paramref name="sinceUtc"/>); calls
    /// <paramref name="pressNow"/> once the game is on a screen that looks for devices (or after a while anyway).
    /// </summary>
    async Task<bool> WaitConnectedAsync(string suffix, DateTime sinceUtc, Action pressNow, CancellationToken ct)
    {
        var log = new LogTail(Path.Combine(LogDir, "Log.txt"));
        var runs = DateTime.UtcNow;
        var until = runs + PairFor;
        var checkedRunning = runs;
        string? state = null;
        bool asked = false;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(LookEvery, ct);
            if (DateTime.UtcNow - checkedRunning >= TimeSpan.FromSeconds(2))   // (looking for the process takes a few ms)
            {
                checkedRunning = DateTime.UtcNow;
                if (!IsRunning) { Log.Warn("zwift: the game closed by itself"); return false; }
            }
            if (!log.Read() && asked) continue;   // nothing new (before the press: the 90 s may have passed)
            var lines = log.Lines;
            if (ZwiftLog.LastState(lines, sinceUtc) is { } now && now != state) Log.Info($"zwift: game screen {state = now}");
            if (!asked && (ZwiftLog.LooksForDevices(state) || DateTime.UtcNow - runs >= PressAnywayAfter))
            {
                asked = true;
                Log.Info(ZwiftLog.LooksForDevices(state) ? "zwift: the game looks for devices: press the left Click"
                    : $"zwift: no device screen in the game's log after {PressAnywayAfter.TotalSeconds:0} s: asking for the press anyway");
                pressNow();
            }
            if (ZwiftLog.LastConnected(lines, suffix) is { } t && t >= sinceUtc - TimeSpan.FromSeconds(2))
            {
                Log.Info($"zwift: the game connected Zwift Click {suffix}");
                return true;
            }
        }
        Log.Warn($"zwift: the game did not connect Zwift Click {suffix} in {PairFor.TotalMinutes:0} min (was it woken with a press?)");
        return false;
    }

    /// <summary>Closes the game (WM_CLOSE, its window hidden at once; ended after 30 s), or the launcher's window when the game never ran.</summary>
    public async Task CloseAsync()
    {
        if (!IsRunning)
        {
            if (!_started) PostClose("ZwiftLauncher");     // its window stays in the tray; nothing in front of MyWhoosh
            return;
        }
        Log.Info("zwift: closing the game");
        PostClose(Game, hide: true);
        var until = DateTime.UtcNow + CloseFor;
        while (DateTime.UtcNow < until && IsRunning) await Task.Delay(1000);
        if (!IsRunning) { Log.Info("zwift: the game closed"); return; }
        Log.Warn($"zwift: the game did not close in {CloseFor.TotalSeconds:0} s: ended");
        foreach (var p in Process.GetProcessesByName(Game))
        {
            try { p.Kill(); } catch (Exception ex) { Log.Warn($"zwift: {ex.Message}"); }
            p.Dispose();
        }
    }

    TextWord? Find(string phrase)
    {
        var (w, h) = screen.Size;
        for (int y = 0; y < h; y += OcrTile - 200)
            for (int x = 0; x < w; x += OcrTile - 200)
            {
                int tw = Math.Min(OcrTile, w - x), th = Math.Min(OcrTile, h - y);
                if (TextFind.Phrase(text!.Lines(x, y, tw, th), phrase) is { } found) return found;
                if (x + tw >= w) break;
            }
        return null;
    }

    void Click(TextWord at)
    {
        int cx = at.X + at.Width / 2, cy = at.Y + at.Height / 2;
        pointer.Click(cx, cy);
        Log.Info($"zwift: pressed {at.Text} at {cx},{cy}");
    }

    static List<string> ReadShared(string path)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            while (r.ReadLine() is { } line) lines.Add(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return lines;
    }

    /// <summary>
    /// WM_CLOSE to the visible top-level windows of a process (what the window's X does); <paramref name="hide"/>: and
    /// hides them, so that nothing of it stays in front while it quits.
    /// </summary>
    static void PostClose(string processName, bool hide = false)
    {
        var ids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName(processName)) { ids.Add((uint)p.Id); p.Dispose(); }
        if (ids.Count == 0) return;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (ids.Contains(pid) && IsWindowVisible(hwnd))
            {
                PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                if (hide) ShowWindowAsync(hwnd, SwHide);    // (queued after the WM_CLOSE: never waits on the game)
            }
            return true;
        }, IntPtr.Zero);
    }

    const uint WmClose = 0x0010;
    const int SwHide = 0;
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
}
