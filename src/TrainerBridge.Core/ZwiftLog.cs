using System.Globalization;
using System.Text.RegularExpressions;

namespace TrainerBridge.Core;

/// <summary>
/// What the Zwift app's own log says (Windows: <c>%LOCALAPPDATA%\Zwift\Logs\Log.txt</c>, a new file each run, the one
/// before kept as <c>Log (old 1).txt</c>). Each line starts with the local time (<c>[15:18:25]</c>), the first one
/// gives the date (<c>[15:15:15] Log Time: 15:15:15 2026-12-03</c>). The app names a Zwift Click by the last four hex
/// digits of its address (<c>Zwift Click 1234</c>) and logs <c>Comms established with Zwift Click 1234.</c> once it
/// has connected it, which is when it enables the puck; its screens show as
/// <c>[GameState] ZSF_PAIRING_SCREEN -&gt; ZSF_DROPIN_SCREEN</c>.
/// </summary>
public static partial class ZwiftLog
{
    [GeneratedRegex(@"^\[(\d{1,2}):(\d{2}):(\d{2})\]")]
    private static partial Regex TimeRx();
    [GeneratedRegex(@"Log Time: \d{1,2}:\d{2}:\d{2} (\d{4}-\d{2}-\d{2})")]
    private static partial Regex DateRx();
    [GeneratedRegex(@"\[GameState\] \S+ -> (\S+)")]
    private static partial Regex StateRx();

    /// <summary>"AA:BB:CC:DD:12:34" → "1234": how the Zwift app names that puck.</summary>
    public static string Suffix(string address)
    {
        var hex = new string((address ?? "").Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
        return hex.Length >= 4 ? hex[^4..] : hex;
    }

    /// <summary>When the log says the app last connected the Click named by <paramref name="suffix"/> (UTC), or null.</summary>
    public static DateTime? LastConnected(IEnumerable<string> lines, string suffix, TimeZoneInfo? zone = null)
    {
        if (string.IsNullOrEmpty(suffix)) return null;
        var needle = $"Comms established with Zwift Click {suffix}";
        DateTime? found = null;
        foreach (var (local, line) in Timed(lines))
            if (line.Contains(needle, StringComparison.OrdinalIgnoreCase)) found = local;
        return found is { } t ? ToUtc(t, zone ?? TimeZoneInfo.Local) : null;
    }

    /// <summary>
    /// The app is on a screen where it looks for devices: its pairing screen, or its home screen ("drop-in", where it
    /// reconnects the devices it remembers). Before that (sign-in, terms, loading) a press would wake the puck too early.
    /// </summary>
    public static bool LooksForDevices(string? state) => state is "ZSF_PAIRING_SCREEN" or "ZSF_DROPIN_SCREEN";

    /// <summary>
    /// The app's last screen in the log (<c>ZSF_DROPIN_SCREEN</c> and the like), or null. With <paramref name="sinceUtc"/>
    /// only screens logged from then on count: right after the start the file can still be the last run's.
    /// </summary>
    public static string? LastState(IEnumerable<string> lines, DateTime? sinceUtc = null, TimeZoneInfo? zone = null)
    {
        string? state = null;
        if (sinceUtc is not { } since)
        {
            foreach (var line in lines)
                if (StateRx().Match(line) is { Success: true } m) state = m.Groups[1].Value;
            return state;
        }
        foreach (var (local, line) in Timed(lines))
            if (StateRx().Match(line) is { Success: true } m && ToUtc(local, zone ?? TimeZoneInfo.Local) >= since - TimeSpan.FromSeconds(2))
                state = m.Groups[1].Value;
        return state;
    }

    /// <summary>The lines with their local date and time (from the "Log Time" line on; past midnight the date moves on).</summary>
    static IEnumerable<(DateTime Local, string Line)> Timed(IEnumerable<string> lines)
    {
        DateTime? day = null;
        TimeSpan prev = TimeSpan.Zero;
        foreach (var line in lines)
        {
            var tm = TimeRx().Match(line);
            if (!tm.Success) continue;
            var t = new TimeSpan(int.Parse(tm.Groups[1].Value), int.Parse(tm.Groups[2].Value), int.Parse(tm.Groups[3].Value));
            if (day is null)
            {
                var dm = DateRx().Match(line);
                if (!dm.Success || !DateTime.TryParseExact(dm.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    continue;
                day = d;
                prev = t;
            }
            if (t < prev - TimeSpan.FromHours(1)) day = day.Value.AddDays(1);
            prev = t;
            yield return (day.Value + t, line);
        }
    }

    static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        try { return TimeZoneInfo.ConvertTimeToUtc(t, zone); }
        catch (ArgumentException) { return TimeZoneInfo.ConvertTimeToUtc(t.AddHours(1), zone); }   // the hour skipped in spring
    }
}
