using System.Globalization;
using System.Text;

namespace TrainerBridge.Core;

/// <summary>A stretch of a ride: the means of the seconds in it where both the trainer and the power meter were pedalled.</summary>
public sealed record PowerBlock(double FromMin, double TrainerW, double MeterW, double Cadence, int Seconds)
{
    public double Ratio => MeterW / TrainerW;
    public double DiffW => TrainerW - MeterW;
}

/// <summary>meter = Scale × trainer + OffsetW over the ride's minutes, the trainer's minutes spanning <see cref="SpanW"/>.</summary>
public sealed record PowerFit(double Scale, double OffsetW, double MinW, double MaxW)
{
    public double SpanW => MaxW - MinW;
}

/// <summary>One ride of a ride CSV with a power meter's column: the trainer's power against the meter's.</summary>
/// <param name="DriftPerHour">How meter / trainer changes per hour (from the blocks); null for a short ride.</param>
/// <param name="Fit">Null when the trainer's minutes stayed too close together to tell an offset from a scale.</param>
public sealed record RidePower(DateTime Start, DateTime End, int Seconds, double TrainerW, double MeterW,
    IReadOnlyList<PowerBlock> Blocks, double? DriftPerHour, PowerFit? Fit)
{
    public double Ratio => MeterW / TrainerW;
}

/// <summary>
/// The trainer's power against a power meter's, from the ride CSV (<see cref="RideCsv"/>; <c>TrainerBridge
/// power-report</c>): ride by ride, in blocks of minutes from the ride's start, how the trainer drifts as it warms up
/// and whether the gap is an offset (watts) or a scale (percent). Only the seconds where both were above
/// <c>minW</c> count (no coasting, no stops).
/// </summary>
public static class PowerReport
{
    /// <summary>No row for longer than this begins another ride.</summary>
    public const int RideGapS = 120;
    /// <summary>
    /// No pedalling for longer than this (the menus between two of MyWhoosh's rides, a break) begins another ride too: the
    /// trainer cools down. A ride's minutes count from its first pedal stroke.
    /// </summary>
    public const int PauseS = 300;
    /// <summary>The trainer's minutes must span this much for the offset/scale fit.</summary>
    public const double FitSpanW = 60;

    readonly record struct Row(DateTime At, int Trainer, int? Meter, double? Cadence);

    public static IReadOnlyList<RidePower> Analyse(IEnumerable<string> lines, DateTime day, double blockMin = 5, int minW = 50)
    {
        var rides = new List<List<Row>>();
        Dictionary<string, int>? col = null;
        DateTime? last = null, pedalled = null;
        var date = day.Date;
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p.Length > 0 && p[0] == "time")
            {
                col = p.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i);
                continue;
            }
            if (col is null || !col.TryGetValue("power", out var iPower) || p.Length <= iPower) continue;
            if (!TimeSpan.TryParseExact(p[0], @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var t)) continue;
            if (!int.TryParse(p[iPower], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tw)) continue;
            var at = date + t;
            // one file goes on past midnight: the time going back by over an hour is the next day
            if (last is { } l && at < l - TimeSpan.FromHours(1)) { date = date.AddDays(1); at = date + t; }
            if (last is null || (at - last.Value).TotalSeconds > RideGapS) { rides.Add([]); pedalled = null; }
            last = at;
            if (tw >= minW)
            {
                if (pedalled is { } pd && (at - pd).TotalSeconds > PauseS) rides.Add([]);
                pedalled = at;
            }
            if (rides[^1].Count == 0 && tw < minW) continue;   // a ride begins with its first pedal stroke
            int? meter = Field(p, col, "meter_power") is { } m && int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mw) ? mw : null;
            double? cadence = (Field(p, col, "meter_cadence") is { Length: > 0 } mc ? mc : Field(p, col, "cadence")) is { } c
                && double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var rpm) ? rpm : null;
            rides[^1].Add(new Row(at, tw, meter, cadence));
        }
        return rides.Where(r => r.Count > 0).Select(r => Ride(r, blockMin, minW)).OfType<RidePower>().ToList();
    }

    static string? Field(string[] p, Dictionary<string, int> col, string name) =>
        col.TryGetValue(name, out var i) && i < p.Length ? p[i] : null;

    static RidePower? Ride(List<Row> rows, double blockMin, int minW)
    {
        var start = rows[0].At;
        var both = rows.Where(r => r.Meter >= minW && r.Trainer >= minW).ToList();
        if (both.Count < 120) return null;   // no meter in this ride (or two minutes of it at most)
        double Min(Row r) => (r.At - start).TotalMinutes;

        var blocks = new List<PowerBlock>();
        foreach (var g in both.GroupBy(r => (int)(Min(r) / blockMin)).OrderBy(g => g.Key))
        {
            if (g.Count() < blockMin * 60 * 0.3) continue;   // mostly coasting or stopped
            blocks.Add(new PowerBlock(g.Key * blockMin, g.Average(r => r.Trainer), g.Average(r => r.Meter!.Value),
                g.Where(r => r.Cadence is not null).Select(r => r.Cadence!.Value).DefaultIfEmpty(0).Average(), g.Count()));
        }

        double? drift = null;
        if (blocks.Count >= 3 && blocks[^1].FromMin - blocks[0].FromMin >= 20)
            drift = Slope(blocks.Select(b => ((b.FromMin + blockMin / 2) / 60, b.Ratio, (double)b.Seconds)).ToList()).Slope;

        var minutes = both.GroupBy(r => (int)Min(r)).Where(g => g.Count() >= 40)
            .Select(g => (Trainer: g.Average(r => r.Trainer), Meter: g.Average(r => r.Meter!.Value))).ToList();
        PowerFit? fit = null;
        if (minutes.Count >= 5 && minutes.Max(m => m.Trainer) - minutes.Min(m => m.Trainer) >= FitSpanW)
        {
            var (scale, offset) = Slope(minutes.Select(m => (m.Trainer, m.Meter, 1.0)).ToList());
            fit = new PowerFit(scale, offset, minutes.Min(m => m.Trainer), minutes.Max(m => m.Trainer));
        }
        return new RidePower(start, rows.Last(r => r.Trainer >= minW).At, both.Count, both.Average(r => r.Trainer), both.Average(r => r.Meter!.Value), blocks, drift, fit);
    }

    /// <summary>Weighted least squares y = Slope × x + Intercept.</summary>
    static (double Slope, double Intercept) Slope(List<(double X, double Y, double W)> pts)
    {
        double w = pts.Sum(p => p.W), mx = pts.Sum(p => p.W * p.X) / w, my = pts.Sum(p => p.W * p.Y) / w;
        double sxx = pts.Sum(p => p.W * (p.X - mx) * (p.X - mx)), sxy = pts.Sum(p => p.W * (p.X - mx) * (p.Y - my));
        double slope = sxx > 0 ? sxy / sxx : 0;
        return (slope, my - slope * mx);
    }

    public static string Format(RidePower r, double blockMin = 5)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(c, "ride {0:yyyy-MM-dd HH:mm}-{1:HH:mm} ({2:0} min): trainer {3:0.0} W, meter {4:0.0} W: meter/trainer {5:0.000}, trainer - meter {6:+0.0;-0.0} W ({7} s pedalled)",
            r.Start, r.End, (r.End - r.Start).TotalMinutes, r.TrainerW, r.MeterW, r.Ratio, r.TrainerW - r.MeterW, r.Seconds));
        sb.AppendLine("    min  trainer    meter  meter/trainer  trainer-meter  cadence      s");
        foreach (var b in r.Blocks)
            sb.AppendLine(string.Format(c, "  {0,5:0}  {1,7:0.0}  {2,7:0.0}  {3,13:0.000}  {4,13:+0.0;-0.0}  {5,7:0}  {6,5}", b.FromMin, b.TrainerW, b.MeterW, b.Ratio, b.DiffW, b.Cadence, b.Seconds));
        sb.AppendLine(r.DriftPerHour is { } d
            ? string.Format(c, "drift: meter/trainer {0:+0.0;-0.0} % per hour (a line through the {1}-min blocks)", d * 100, blockMin)
            : "drift: the ride is too short to tell (3 blocks over 20 min at least)");
        sb.AppendLine(r.Fit is { } f
            ? string.Format(c, "fit over the minutes: meter = {0:0.000} x trainer {1:+0.0;-0.0} W (trainer {2:0}-{3:0} W): a scale of {4:+0.0;-0.0} % and an offset of {1:+0.0;-0.0} W",
                f.Scale, f.OffsetW, f.MinW, f.MaxW, (f.Scale - 1) * 100)
            : string.Format(c, "fit: the trainer's minutes spanned less than {0:0} W: too even to tell an offset from a scale (ride some steps or sprints)", FitSpanW));
        return sb.ToString();
    }
}
