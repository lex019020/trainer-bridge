using System.Globalization;
using System.Text.RegularExpressions;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core;

/// <summary>Who rides, as MyWhoosh shows it: the profile's name and weight.</summary>
public sealed record RiderInfo(string Name, double WeightKg);

/// <summary>
/// A rider the bridge has seen (kept in state.json): their weight in MyWhoosh, their last gear and the ride mode they
/// chose last in each of MyWhoosh's modes.
/// </summary>
public sealed class RiderState
{
    public string Name { get; set; } = "";
    public double WeightKg { get; set; }
    public int Gear { get; set; }
    /// <summary>The ratio of <see cref="Gear"/>: after a change of the gear table the gear nearest it is theirs (0: not saved yet).</summary>
    public double GearRatio { get; set; }
    public Dictionary<RideContext, RideMode> Modes { get; set; } = [];
    public DateTime SeenUtc { get; set; }
}

/// <summary>Where MyWhoosh shows the rider's name and weight, and reading them from OCR text.</summary>
public static partial class RiderText
{
    /// <summary>
    /// The name and weight regions at 1920×1080: the home screen (the name at the top left, the FTP / Weight / W/kg
    /// box) and the pause menu (the name, "Male | 180cm | 72kg" under it); null on other screens.
    /// </summary>
    public static (Area Name, Area Weight)? Regions(MenuScreen s) =>
        s == MenuScreens.Home ? (HomeName, HomeWeight)
        : s == MenuScreens.HomeNoEvent ? (HomeName, HomeWeight with { X = HomeWeight.X - MenuScreens.HomeEventWidth })
        : s == MenuScreens.Paused ? (new Area(436, 360, 1000, 54), new Area(436, 420, 560, 56))
        : null;

    static readonly Area HomeName = new(270, 34, 640, 56), HomeWeight = new(830, 188, 340, 74);

    [GeneratedRegex(@"(?<![\d.,])(\d{2,3}(?:[.,]\d{1,2})?)\s*(kg|kq|lbs?|ibs?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeightPattern();

    // the pause menu's "Male | 180cm | 72kg": OCR reads the bars as 1 (or I, l) and may drop the space after one
    [GeneratedRegex(@"cm\s*[|1Il!]?\s*(\d{2,3}(?:[.,]\d{1,2})?)\s*(kg|kq|lbs?|ibs?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AfterHeightPattern();

    /// <summary>The weight in kg ("72 kg", "72kg", "159 lbs"), null when there is none or it is not a person's weight.</summary>
    public static double? Weight(string text)
    {
        var m = AfterHeightPattern().Match(text) is { Success: true } afterHeight ? afterHeight : WeightPattern().Match(text);
        if (!m.Success) return null;
        double v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        if (!m.Groups[2].Value.StartsWith('k') && !m.Groups[2].Value.StartsWith('K')) v *= 0.45359237;
        return v is >= 25 and <= 250 ? Math.Round(v, 1) : null;
    }

    /// <summary>The name: the first line with letters, without stray marks at its ends; null when none.</summary>
    public static string? Name(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = string.Join(' ', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(" .,:;|'\"-_".ToCharArray());
            if (line.Count(char.IsLetter) >= 2 && line.Length <= 40) return line;
        }
        return null;
    }

    /// <summary>Letters and digits only, lower case: OCR reads the same name a little differently in places.</summary>
    public static string Key(string name) => new([.. name.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>The known rider with this name (a letter or two read differently still matches), or null.</summary>
    public static RiderState? Find(IEnumerable<RiderState> riders, string name)
    {
        string key = Key(name);
        RiderState? best = null;
        int bestDistance = int.MaxValue;
        foreach (var r in riders)
        {
            string k = Key(r.Name);
            int d = Distance(k, key);
            if (d <= Math.Max(1, Math.Min(k.Length, key.Length) / 6) && d < bestDistance) (best, bestDistance) = (r, d);
        }
        return best;
    }

    static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}

/// <summary>
/// Reads the rider's name and weight once per visit of the home screen or the pause menu (when it has settled; up to
/// three tries), in the background: <see cref="Seen"/> then tells the engine who rides.
/// </summary>
public sealed class RiderWatch(ITextReader text, Func<DateTime>? clock = null, bool background = true)
{
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(800);
    static readonly TimeSpan Retry = TimeSpan.FromSeconds(1.5);
    const int Tries = 3;

    readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    readonly Lock _gate = new();
    string? _screen;
    DateTime _since, _lastTry;
    int _tries;
    bool _done, _busy;

    public event Action<RiderInfo>? Seen;

    /// <summary>A look at the screen (the screen watcher's): starts a read when one is due.</summary>
    public void OnScreen(ScreenState st)
    {
        var menu = st.MyWhooshInFront ? st.Menu : null;
        if (menu is null || RiderText.Regions(menu.Screen) is not { } where)
        {
            lock (_gate) _screen = null;
            return;
        }
        int attempt;
        lock (_gate)
        {
            var now = _now();
            if (_screen != menu.Screen.Name)
            {
                (_screen, _since, _tries, _done) = (menu.Screen.Name, now, 0, false);
                return;
            }
            if (_done || _busy || _tries >= Tries || now - _since < Settle || now - _lastTry < Retry) return;
            attempt = ++_tries;
            _lastTry = now;
            _busy = true;
        }
        if (background) _ = Task.Run(() => Read(menu, where, attempt));
        else Read(menu, where, attempt);
    }

    void Read(MenuState menu, (Area Name, Area Weight) where, int attempt)
    {
        try
        {
            var n = where.Name.Scale(menu.ScaleX, menu.ScaleY);
            var w = where.Weight.Scale(menu.ScaleX, menu.ScaleY);
            string nameText = text.Read(n.X, n.Y, n.W, n.H), weightText = text.Read(w.X, w.Y, w.W, w.H);
            if (RiderText.Name(nameText) is not { } name || RiderText.Weight(weightText) is not { } kg)
            {
                if (attempt == Tries)
                    Log.Info($"rider: not read on {menu.Screen.Name}: name \"{nameText.Replace('\n', ' ')}\", weight \"{weightText.Replace('\n', ' ')}\"");
                return;
            }
            lock (_gate) _done = true;
            Seen?.Invoke(new RiderInfo(name, kg));
        }
        catch (Exception ex) { Log.Warn($"rider: {ex.Message}"); }
        finally { lock (_gate) _busy = false; }
    }
}
