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

    /// <summary>The release whose exe is downloaded and checked already (it waits for a moment with no ride).</summary>
    Version? _ready;

    /// <summary>
    /// Downloads and checks the new exe (once per release), then, when <paramref name="mayRestart"/> still says so,
    /// puts it in place and starts it. The download takes a while: a ride may have started meanwhile, and the restart
    /// would let go of the trainer in the middle of it (review 2026-12-04).
    /// </summary>
    public async Task<InstallResult> InstallAsync(Release r, Func<bool> mayRestart, CancellationToken ct, bool start = true)
    {
        if (!CanInstall) return InstallResult.Failed("this build is not the single-file one from a release");
        if (r.Sha256 is null) return InstallResult.Failed("GitHub gives no checksum for the download");
        string dir = Path.Combine(Path.GetTempPath(), "TrainerBridge-update");
        string fresh = Path.Combine(dir, "TrainerBridge.exe");
        try
        {
            if (_ready != r.Version || !File.Exists(fresh))
            {
                _ready = null;
                if (await PrepareAsync(r, dir, fresh, ct) is { } wrong) return InstallResult.Failed(wrong);
                _ready = r.Version;
            }
            if (!mayRestart())
            {
                Log.Info($"update: {r.Version} is ready; it goes in once no ride is on");
                return InstallResult.Later;
            }

            string exe = Exe, old = exe + ".old";
            File.Move(exe, old, overwrite: true);
            try { File.Copy(fresh, exe); }
            catch
            {
                File.Move(old, exe, overwrite: true);
                throw;
            }
            _ready = null;
            Log.Info($"update: {r.Version} is in place{(start ? ", restarting" : "")}");
            if (start) Process.Start(new ProcessStartInfo(exe, "run --wait --updated") { UseShellExecute = false })?.Dispose();
            return InstallResult.Restarting;
        }
        // a timeout is an OperationCanceledException too: only the caller's own cancelling passes through
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _ready = null;
            string why = ex is OperationCanceledException ? "the download took too long" : ex.Message;
            Log.Warn($"update: {why}");
            return InstallResult.Failed(why);
        }
    }

    /// <summary>Downloads the zip, checks its size and SHA-256, unpacks the exe and checks it says the version. Null when all is well.</summary>
    async Task<string?> PrepareAsync(Release r, string dir, string fresh, CancellationToken ct)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, r.AssetName);
        Log.Info($"update: downloading {r.AssetUrl}");
        // HttpClient.Timeout ends with the headers: the body gets a limit of its own
        using (var slow = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            slow.CancelAfter(TimeSpan.FromMinutes(10));
            using var resp = await _http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, slow.Token);
            resp.EnsureSuccessStatusCode();
            await using var file = File.Create(zip);
            await resp.Content.CopyToAsync(file, slow.Token);
        }
        var info = new FileInfo(zip);
        if (r.Size > 0 && info.Length != r.Size) return $"the download has {info.Length} bytes, GitHub says {r.Size}";
        string sha;
        await using (var f = File.OpenRead(zip)) sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
        if (sha != r.Sha256) return "the download's checksum does not match GitHub's";
        using (var archive = ZipFile.OpenRead(zip))
        {
            var entry = archive.GetEntry("TrainerBridge.exe") ?? archive.Entries.FirstOrDefault(e => e.Name.Equals("TrainerBridge.exe", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return "the zip has no TrainerBridge.exe";
            entry.ExtractToFile(fresh, overwrite: true);
        }
        string said = await VersionOf(fresh, ct);
        // "TrainerBridge 0.4.1+abc": the version itself, so that 0.4.10 is not taken for 0.4.1
        var version = ReleaseCheck.ParseVersion(said.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "");
        if (version != r.Version) return $"the new exe says \"{said}\", expected {r.Version.ToString(3)}";
        return null;
    }

    /// <summary>What "TrainerBridge.exe --version" prints (within 20 s; a new exe that hangs is ended).</summary>
    static async Task<string> VersionOf(string exe, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, "--version")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("the new exe did not start");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            string output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return output.Trim();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException("the new exe did not say its version within 20 s");
        }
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

/// <summary>What became of an install: the caller exits now, the new exe waits for a moment with no ride, or it failed.</summary>
readonly record struct InstallResult(InstallOutcome Outcome, string? Error = null)
{
    public static readonly InstallResult Restarting = new(InstallOutcome.Restarting);
    public static readonly InstallResult Later = new(InstallOutcome.Later);
    public static InstallResult Failed(string why) => new(InstallOutcome.Failed, why);
}

enum InstallOutcome { Restarting, Later, Failed }
