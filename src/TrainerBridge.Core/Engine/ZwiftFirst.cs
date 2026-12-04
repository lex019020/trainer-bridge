using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core;

/// <summary>
/// <see cref="ClickUnlockMethod.Zwift"/>: MyWhoosh started from the Click's offer goes through here. When the Zwift
/// app's last pairing of the left Click is old (<see cref="BridgeConfig.ZwiftUnlockHours"/>), or the bridge has seen
/// the left Click not enabled since, the Zwift app is started first: it pairs the Click (a press wakes it), which
/// enables it for about a day, and is closed again; then MyWhoosh starts. Meanwhile <see cref="IsRunning"/> is true (the
/// offer does not come back) and the bridge leaves the left Click alone (<see cref="Busy"/>): one app at a time.
/// Whether it worked shows on the next connection (<see cref="LeftUnlockCheck"/>); if not, the RESET keep-alive goes on.
/// </summary>
public sealed class ZwiftFirst(IAppLauncher myWhoosh, IZwiftApp zwift, string leftAddress, TimeSpan every,
    Func<DateTime> pairedUtc, Func<DateTime> notEnabledUtc, Action<DateTime> paired) : IAppLauncher
{
    readonly object _gate = new();
    volatile bool _busy;
    bool _warned;

    /// <summary>The Zwift app is being started, pairs the left Click, or is being closed.</summary>
    public bool Busy => _busy;
    /// <summary>
    /// The Zwift step began (<see cref="LaunchStage.Zwift"/>), the app looks for devices so the left Click is to be
    /// pressed now (<see cref="LaunchStage.ZwiftPress"/>), or the step ended (<see cref="LaunchStage.None"/>).
    /// </summary>
    public event Action<LaunchStage>? Changed;
    /// <summary>The running Zwift step (tests wait on it).</summary>
    internal Task? Running { get; private set; }

    public bool IsRunning => _busy || myWhoosh.IsRunning;

    /// <summary>The Zwift app's last pairing of the left Click: the bridge's own or the user's (from the app's log).</summary>
    public DateTime LastPairedUtc()
    {
        var own = pairedUtc();
        DateTime? logged = null;
        try { logged = zwift.LastPairedUtc(leftAddress); }
        catch (Exception ex) { Log.Warn($"zwift: {ex.Message}"); }
        return logged is { } l && l > own ? l : own;
    }

    /// <summary>The Zwift app should pair the left Click before MyWhoosh starts.</summary>
    public bool Due(DateTime now)
    {
        var last = LastPairedUtc();
        return now - last >= every || notEnabledUtc() > last;
    }

    /// <summary>Starts MyWhoosh, after the Zwift app when that is due (then in the background: returns at once).</summary>
    public bool Launch()
    {
        if (_busy) return true;
        if (!Due(DateTime.UtcNow) || !CanStart("before MyWhoosh")) return myWhoosh.Launch();
        Start(thenMyWhoosh: true);
        return true;
    }

    /// <summary>The control command: the Zwift app pairs the left Click now; MyWhoosh is not started.</summary>
    public string PairNow()
    {
        if (_busy) return "the Zwift app is pairing the left Click already";
        if (myWhoosh.IsRunning) return "not now: MyWhoosh runs";
        if (!CanStart("now")) return "not started: see the log";
        Start(thenMyWhoosh: false);
        return "the Zwift app is starting: press the left Click when the screen asks for it";
    }

    /// <summary>For the status.</summary>
    public string Describe(DateTime now)
    {
        if (_busy) return "the Zwift app is pairing the left Click";
        var last = LastPairedUtc();
        string when = last == DateTime.MinValue ? "never paired in the Zwift app" : $"paired in the Zwift app {Hours(now - last)} ago";
        return $"{when}; {(Due(now) ? "the Zwift app pairs it before MyWhoosh" : $"again after {every.TotalHours:0} h")}";
    }

    bool CanStart(string when)
    {
        if (!zwift.IsInstalled)
        {
            if (!_warned) Log.Warn("zwift: the Zwift launcher was not found (ClickUnlockBy Zwift; see ZwiftLauncher)");
            _warned = true;
            return false;
        }
        if (zwift.IsRunning) { Log.Info($"zwift: the Zwift app runs already: not started {when}"); return false; }
        return true;
    }

    void Start(bool thenMyWhoosh)
    {
        lock (_gate)
        {
            if (_busy) return;
            _busy = true;
        }
        var last = LastPairedUtc();
        Log.Info($"zwift: starting the Zwift app to enable the left Click ({(last == DateTime.MinValue ? "never paired" : $"last paired {Hours(DateTime.UtcNow - last)} ago")})");
        Changed?.Invoke(LaunchStage.Zwift);
        Running = Task.Run(async () =>
        {
            bool ok = false;
            try { ok = await zwift.PairAsync(leftAddress, () => Changed?.Invoke(LaunchStage.ZwiftPress), CancellationToken.None); }
            catch (Exception ex) { Log.Warn($"zwift: {ex.Message}"); }
            if (ok) paired(DateTime.UtcNow);
            Log.Info(ok ? "zwift: the Zwift app paired the left Click"
                : "zwift: the Zwift app did not pair the left Click (the RESET keep-alive goes on as needed)");
            _busy = false;
            Changed?.Invoke(LaunchStage.None);
            if (!thenMyWhoosh) return;
            Log.Info("launch offer: starting MyWhoosh");
            try { if (!myWhoosh.Launch()) Log.Warn("launch offer: MyWhoosh did not start"); }
            catch (Exception ex) { Log.Warn($"launch offer: {ex.Message}"); }
        });
    }

    static string Hours(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0.#} h" : $"{Math.Max(0, t.TotalMinutes):0} min";
}
