namespace TrainerBridge.Core;

/// <summary>
/// The ride's time on the cinema badge: since the ride started in MyWhoosh (stops included); a restart of the bridge
/// keeps it (state.json).
/// </summary>
public sealed class RideClock
{
    /// <summary>When the ride started; null: none seen yet.</summary>
    public DateTime? StartUtc { get; private set; }

    public void Start(DateTime utc) => StartUtc = utc;

    public TimeSpan Elapsed(DateTime utcNow) => StartUtc is { } s && utcNow > s ? utcNow - s : TimeSpan.Zero;

    /// <summary>"m:ss", or "h:mm:ss" from an hour on.</summary>
    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}

/// <summary>
/// Cinema mode: another app fills a screen in front of MyWhoosh (a film in VLC, a browser's full-screen video) while
/// MyWhoosh runs. The gear window then gives way to a small badge in the top left corner of that screen, and MyWhoosh's
/// sound goes off until the film leaves the front (<see cref="BridgeConfig.CinemaMode"/>,
/// <see cref="BridgeConfig.CinemaMute"/>). It switches with a little patience, so that alt-tab or a window flashing past
/// changes nothing.
/// </summary>
public sealed class Cinema
{
    /// <summary>How long a full-screen app must stay in front before cinema mode starts, and be gone before it ends.</summary>
    public static readonly TimeSpan EnterAfter = TimeSpan.FromSeconds(1), LeaveAfter = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Apps that fill the screen without being a film: MyWhoosh itself, the Zwift app (it pairs the left Click), the
    /// bridge, and Windows' own (the desktop, the lock screen, the Start menu, the search, the task view).
    /// </summary>
    static readonly string[] NotFilms =
    [
        "whoosh", "zwift", "TrainerBridge", "explorer", "LockApp", "ShellExperienceHost", "StartMenuExperienceHost",
        "SearchHost", "SearchApp", "SnippingTool", "ScreenClippingHost", "LogonUI", "Magnify",
    ];

    /// <summary>The app in front, filling its screen, counts as a film (any app but those in <see cref="NotFilms"/>).</summary>
    public static bool Counts(string processName) =>
        processName.Length > 0 && processName != "?"
        && !NotFilms.Any(n => processName.Contains(n, StringComparison.OrdinalIgnoreCase));

    DateTime? _since;

    /// <summary>Cinema mode is on.</summary>
    public bool On { get; private set; }

    /// <summary>
    /// What was seen now: <paramref name="film"/> = an app that <see cref="Counts"/> fills its screen in front, and
    /// MyWhoosh runs. Returns true when <see cref="On"/> changed.
    /// </summary>
    public bool Update(bool film, DateTime now)
    {
        if (film == On) { _since = null; return false; }
        _since ??= now;
        if (now - _since.Value < (film ? EnterAfter : LeaveAfter)) return false;
        On = film;
        _since = null;
        return true;
    }

    /// <summary>Off at once (the setting was switched off, MyWhoosh is closing).</summary>
    public bool Stop()
    {
        _since = null;
        if (!On) return false;
        On = false;
        return true;
    }
}
