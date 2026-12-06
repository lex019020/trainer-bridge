namespace TrainerBridge.Core;

/// <summary>What the left Click's frames say about its Zwift unlock on the current connection.</summary>
public enum ClickUnlock
{
    /// <summary>Not decided yet (or no challenge was seen): the RESET keep-alive stays as before.</summary>
    Unknown,
    /// <summary>The Zwift app has enabled it: it does not lock, and connected it does not sleep, so it needs no RESET.</summary>
    Enabled,
    /// <summary>Not enabled: it stops sending presses about 50 s after connecting unless a RESET comes first.</summary>
    NotEnabled,
}

/// <summary>
/// Tells from the left Click's own frames whether the Zwift app has enabled it. The Zwift app does that just by pairing
/// it, and the puck keeps it for about a day, through reconnects and RESETs. Seen on the laptop (firmware 1.0.1): a few
/// seconds after the handshake the puck sends its unlock challenge (<c>FF 03</c>, about +4 s). Not enabled, it sends it
/// again about 16 s later (about +20 s) and about 50 s after connecting it simply stops sending presses (no lock frame
/// at all); enabled, it sends the first one only by then. So a challenge in the repeat window (or a second one) before
/// <see cref="DecideAt"/> means not enabled; an early challenge and nothing else by then means enabled; no challenge at
/// all stays unknown (the first one can be missed while the link is set up, and a reconnect without a reboot brings
/// none), unless a pairing the bridge trusts vouches for the puck: then it is enabled (2026-12-06: the bridge's own
/// Zwift step paired it, the bridge's next connection brought no challenge, and the RESET for "unknown" was needless;
/// after it, one challenge and no repeat said enabled). A challenge from <see cref="DecideAt"/> on says nothing: an enabled puck sends one now and then too (seen
/// about 90 s after a reboot, and 37 s into a reconnect without one) and goes on sending presses. A button frame after
/// <see cref="LockAfter"/> proves it enabled, whatever came before; a lock frame (<see cref="ZwiftClick.IsLock"/>,
/// other firmware) proves it not.
/// </summary>
public sealed class LeftUnlockCheck
{
    /// <summary>A challenge this soon after the handshake is the first one; a later one is the repeat.</summary>
    public static readonly TimeSpan FirstBefore = TimeSpan.FromSeconds(12);
    /// <summary>
    /// No repeat by then (after an early challenge): enabled. Comes before the left's RESET (40 s). A challenge from
    /// then on is not counted.
    /// </summary>
    public static readonly TimeSpan DecideAt = TimeSpan.FromSeconds(30);
    /// <summary>A not enabled puck stops sending button frames about 48–52 s after connecting: one after this proves it enabled.</summary>
    public static readonly TimeSpan LockAfter = TimeSpan.FromSeconds(55);

    readonly object _gate = new();
    DateTime _start = DateTime.MinValue;
    int _challenges;
    bool _early, _repeat, _framesAfterLock, _lock;

    /// <summary>The handshake went out on a new connection (after a RESET too): everything is looked at anew.</summary>
    public void Start(DateTime now)
    {
        lock (_gate)
        {
            _start = now;
            _challenges = 0;
            _early = _repeat = _framesAfterLock = _lock = false;
        }
    }

    /// <summary>An unlock challenge (<c>FF 03</c>) arrived.</summary>
    public void Challenge(DateTime now)
    {
        lock (_gate)
        {
            if (_start == DateTime.MinValue) return;
            var up = now - _start;
            if (up >= DecideAt) return; // an enabled puck sends a late one now and then too
            _challenges++;
            if (_challenges == 1 && up < FirstBefore) _early = true;
            else _repeat = true;
        }
    }

    /// <summary>A button frame arrived (a press or a release).</summary>
    public void ButtonFrame(DateTime now)
    {
        lock (_gate)
        {
            if (_start != DateTime.MinValue && now - _start >= LockAfter) _framesAfterLock = true;
        }
    }

    /// <summary>A lock frame arrived (firmware that sends one).</summary>
    public void Lock()
    {
        lock (_gate) _lock = true;
    }

    /// <summary>Seconds since the handshake (0 before the first one).</summary>
    public TimeSpan Up(DateTime now)
    {
        lock (_gate) return _start == DateTime.MinValue ? TimeSpan.Zero : now - _start;
    }

    /// <param name="vouched">
    /// A pairing the bridge trusts vouches for the puck (the Zwift app paired it lately, and it was not seen not enabled
    /// since): no challenge at all by <see cref="DecideAt"/> is enabled then, not unknown.
    /// </param>
    public ClickUnlock Verdict(DateTime now, bool vouched = false)
    {
        lock (_gate)
        {
            if (_start == DateTime.MinValue) return ClickUnlock.Unknown;
            if (_lock) return ClickUnlock.NotEnabled;
            // presses still coming after the time a not enabled puck stops: that is the proof, whatever the challenges said
            if (_framesAfterLock) return ClickUnlock.Enabled;
            if (_repeat) return ClickUnlock.NotEnabled;
            if (now - _start >= DecideAt && (_early || (vouched && _challenges == 0))) return ClickUnlock.Enabled;
            return ClickUnlock.Unknown;
        }
    }

    /// <summary>No challenge came on this connection (yet): an enabled verdict then rests on the pairing that vouched.</summary>
    public bool NoChallenge
    {
        get { lock (_gate) return _challenges == 0; }
    }

    /// <summary>The verdict in words, for the log and the status.</summary>
    public static string Describe(ClickUnlock u) => u switch
    {
        ClickUnlock.Enabled => "enabled",
        ClickUnlock.NotEnabled => "not enabled",
        _ => "unlock not known yet",
    };
}

/// <summary>The ways to enable the left Click (<see cref="BridgeConfig.ClickUnlockBy"/>) in words, for the settings window.</summary>
public static class ClickUnlockChoice
{
    /// <summary>Where to ask for an unlock helper (the bridge ships none).</summary>
    public const string HelperContact = "lex019020@proton.me";

    /// <summary>Shown above the choice while a left Click is set up.</summary>
    public const string Warning = "Without enabling the left Click, Trainer Bridge has to restart both Clicks: the left one every " +
        "40 s (it stops sending presses), the right one every 50 s (it falls asleep). A press in those few seconds is lost. " +
        "Enabled either way below and used together, neither needs a restart: both work without a break.";

    /// <summary>The choices in the order shown.</summary>
    public static readonly ClickUnlockMethod[] Order = [ClickUnlockMethod.Zwift, ClickUnlockMethod.Helper, ClickUnlockMethod.None];

    public static string Title(ClickUnlockMethod m) => m switch
    {
        ClickUnlockMethod.Zwift => "Zwift app (free account)",
        ClickUnlockMethod.Helper => "Unlock helper",
        _ => "Neither",
    };

    public static string Explain(ClickUnlockMethod m) => m switch
    {
        ClickUnlockMethod.Zwift => "Once a day, before MyWhoosh, Trainer Bridge starts the Zwift app, lets it pair the Click (press the " +
            "left Click when asked) and closes it: no restarts while both Clicks are in use. You need the Zwift app: start it once, " +
            "sign in (a free Zwift account is enough) and pair the trainer and both Clicks there, so that it finds them by itself later.",
        ClickUnlockMethod.Helper => "A small program that enables the Click without the Zwift app: no restarts while both Clicks are in use. It does not come with " +
            $"Trainer Bridge: ask the developer for it, {HelperContact}, and put it next to TrainerBridge.exe.",
        _ => "Trainer Bridge restarts both Clicks while MyWhoosh runs: the left one every 40 s, the right one every 50 s.",
    };
}

/// <summary>
/// Where the unlock helper (<see cref="ClickUnlockMethod.Helper"/>) is: dropping it next to TrainerBridge.exe is enough.
/// The bridge runs it as <c>&lt;helper&gt; sign &lt;challenge hex&gt;</c> in the helper's own folder.
/// </summary>
public static class UnlockHelperFile
{
    /// <summary>What it is called: click-unlock-helper.exe, or with more after the name (click-unlock-helper-2.exe, a
    /// browser's "click-unlock-helper (1).exe").</summary>
    public const string Name = "click-unlock-helper";
    static readonly string[] Kinds = [".exe", ".cmd", ".bat"];

    /// <summary>
    /// The configured path if that file exists, else the click-unlock-helper*.exe (or .cmd, .bat; the newest of several)
    /// in <paramref name="folder"/> (the bridge's), or null. Only that name counts: the bridge runs no other program it finds.
    /// </summary>
    public static string? Find(string? configured, string folder)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles(Name + "*")
                .Select(f => (File: f, Kind: Array.IndexOf(Kinds, f.Extension.ToLowerInvariant())))
                .Where(x => x.Kind >= 0)
                .OrderBy(x => x.Kind).ThenByDescending(x => x.File.LastWriteTimeUtc)
                .Select(x => x.File.FullName).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
