using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using TrainerBridge.Core;
using TrainerBridge.Core.Updates;

namespace TrainerBridge.Update;

/// <summary>
/// Updates from GitHub's releases: looks for a newer one, downloads its zip, checks its SHA-256 against the one GitHub
/// gives, checks the new exe runs and says its version, then puts it in place of this one (a running exe can be
/// renamed: the old one becomes TrainerBridge.exe.old, removed at the next start) and starts it; the caller then exits,
/// which releases the trainer, and the new one, started with "run --wait", takes over. Only the self-contained
/// single-file build (the release zip) updates itself; a build of many files (a developer's deploy) only hears of it.
/// </summary>
sealed class Updater : IDisposable
{
    readonly BridgeConfig _cfg;
    readonly HttpClient _http;
    static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("no process path");

    public Updater(BridgeConfig cfg)
    {
        _cfg = cfg;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TrainerBridge", Program.Version));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>The release found newer than this build (null: none, or not looked yet).</summary>
    public Release? Available { get; private set; }

    /// <summary>This build is the single self-contained exe, which can replace itself.</summary>
#pragma warning disable IL3000 // the empty Location is exactly how a single-file app is told apart
    public static bool CanInstall => string.IsNullOrEmpty(typeof(Updater).Assembly.Location);
#pragma warning restore IL3000

    /// <summary>Asks GitHub for the latest release; the newer one, or null.</summary>
    public async Task<Release?> CheckAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync(ReleaseCheck.LatestUrl(_cfg.UpdateRepository), ct);
        if (!resp.IsSuccessStatusCode)
        {
            Log.Info($"update: GitHub answered {(int)resp.StatusCode}");
            return null;
        }
        var release = ReleaseCheck.Parse(await resp.Content.ReadAsStringAsync(ct));
        Available = release is not null && ReleaseCheck.IsNewer(release, Program.Version) ? release : null;
        Log.Info(Available is { } r ? $"update: {r.Version} is out (this is {Program.Version})" : $"update: {Program.Version} is the latest");
        return Available;
    }

    /// <summary>Downloads, checks and puts the new exe in place, then starts it. Null when the caller should exit now, else what went wrong.</summary>
    public async Task<string?> InstallAsync(Release r, CancellationToken ct, bool start = true)
    {
        if (!CanInstall) return "this build is not the single-file one from a release";
        if (r.Sha256 is null) return "GitHub gives no checksum for the download";
        string dir = Path.Combine(Path.GetTempPath(), "TrainerBridge-update");
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, r.AssetName);
            Log.Info($"update: downloading {r.AssetUrl}");
            using (var resp = await _http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var file = File.Create(zip);
                await resp.Content.CopyToAsync(file, ct);
            }
            var info = new FileInfo(zip);
            if (r.Size > 0 && info.Length != r.Size) return $"the download has {info.Length} bytes, GitHub says {r.Size}";
            string sha;
            await using (var f = File.OpenRead(zip)) sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
            if (sha != r.Sha256) return "the download's checksum does not match GitHub's";
            string fresh = Path.Combine(dir, "TrainerBridge.exe");
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.GetEntry("TrainerBridge.exe") ?? archive.Entries.FirstOrDefault(e => e.Name.Equals("TrainerBridge.exe", StringComparison.OrdinalIgnoreCase));
                if (entry is null) return "the zip has no TrainerBridge.exe";
                entry.ExtractToFile(fresh, overwrite: true);
            }
            string said = await VersionOf(fresh, ct);
            if (!said.Contains(r.Version.ToString(3))) return $"the new exe says \"{said}\", expected {r.Version.ToString(3)}";

            string exe = Exe, old = exe + ".old";
            File.Move(exe, old, overwrite: true);
            try { File.Copy(fresh, exe); }
            catch
            {
                File.Move(old, exe, overwrite: true);
                throw;
            }
            Log.Info($"update: {r.Version} is in place{(start ? ", restarting" : "")}");
            if (start) Process.Start(new ProcessStartInfo(exe, "run --wait --updated") { UseShellExecute = false })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"update: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>What "TrainerBridge.exe --version" prints (within 20 s).</summary>
    static async Task<string> VersionOf(string exe, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, "--version")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("the new exe did not start");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        string output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
        await p.WaitForExitAsync(timeout.Token);
        return output.Trim();
    }

    /// <summary>At start: the exe an update left behind goes.</summary>
    public static void CleanUp()
    {
        try
        {
            string old = Exe + ".old";
            for (int i = 0; i < 10 && File.Exists(old); i++)
            {
                try { File.Delete(old); }
                catch (IOException) { Thread.Sleep(500); }
                catch (UnauthorizedAccessException) { Thread.Sleep(500); }
            }
        }
        catch (Exception ex) { Log.Warn($"update: clean-up: {ex.Message}"); }
    }

    public void Dispose() => _http.Dispose();
}
