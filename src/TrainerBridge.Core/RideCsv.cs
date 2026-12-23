namespace TrainerBridge.Core;

/// <summary>The ride CSV (<c>logs\ride-YYYY-MM-DD.csv</c>, a row per second while MyWhoosh controls the ride).</summary>
public static class RideCsv
{
    /// <summary>
    /// The columns. <c>power</c> is the trainer's; <c>meter_power</c> is the power meter's mean since the row before
    /// (so a stretch of rows averages to its true mean), <c>meter_cadence</c> its crank's, <c>meter_left</c> the left
    /// pedal's own watts (only a dual-sided meter tells them); <c>meter2_*</c> the same of the second power meter
    /// (<see cref="BridgeConfig.SecondPowerMeterAddress"/>). Empty while the meter sends nothing.
    /// </summary>
    public const string Header = "time,mode,gear,ratio,app_grade,cmd,grade,crr,cw,watts_or_level,speed_kmh,cadence,power,meter_power,meter_cadence,meter_left,meter2_power,meter2_cadence,meter2_left";

    /// <summary>
    /// The file for the rows from <paramref name="now"/> on: the day's file, or, when that one has other columns (written
    /// by an older bridge), the first of <c>ride-YYYY-MM-DD-2.csv</c>, <c>-3</c>... that is new or has these columns.
    /// </summary>
    public static string PathFor(string directory, DateTime now)
    {
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(directory, $"ride-{now:yyyy-MM-dd}{(n == 1 ? "" : $"-{n}")}.csv");
            if (!File.Exists(path) || FirstLine(path) is null or Header) return path;
        }
    }

    static string? FirstLine(string path)
    {
        try
        {
            using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return r.ReadLine();
        }
        catch (IOException) { return Header; }   // unreadable now: appended to as before
    }
}
