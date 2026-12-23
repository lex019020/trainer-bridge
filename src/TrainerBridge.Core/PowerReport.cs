using System.Globalization;
using System.Text;

namespace TrainerBridge.Core;

/// <summary>A stretch of a ride: each source's mean watts (<see cref="RidePower.Sources"/>) over the seconds in it where all of them were pedalled.</summary>
public sealed record PowerBlock(double FromMin, IReadOnlyList<double> W, double Cadence, int Seconds);

/// <summary>B = Scale × A + OffsetW over the ride's minutes, A's minutes between <see cref="MinW"/> and <see cref="MaxW"/>.</summary>
public sealed record PowerFit(double Scale, double OffsetW, double MinW, double MaxW);

/// <summary>Two of a ride's power sources against each other, over the seconds where both were pedalled.</summary>
/// <param name="MinGapW">The smallest A − B of the ride's blocks (<paramref name="MaxGapW"/>: the largest): how much it wanders.</param>
/// <param name="DriftWPerHour">How A − B changes per hour at the same power; null for a short ride, or one whose power went up (or down) with the time.</param>
/// <param name="Fit">Null when A's minutes stayed too close together to tell an offset from a scale.</param>
public sealed record PowerPair(string A, string B, int Seconds, double AW, double BW, double MinGapW, double MaxGapW,
    double? DriftWPerHour, PowerFit? Fit)
{
    public double GapW => AW - BW;
    public double Ratio => BW / AW;
}

/// <summary>One ride of a ride CSV with a power meter's column: its power sources against each other.</summary>
/// <param name="LeftShare">The left pedal's share of a dual-sided meter's power, by the meter's name.</param>
public sealed record RidePower(DateTime Start, DateTime End, IReadOnlyList<string> Sources, IReadOnlyList<PowerBlock> Blocks,
    IReadOnlyList<PowerPair> Pairs, IReadOnlyDictionary<string, double> LeftShare)
{
    public PowerPair? Pair(string a, string b) => Pairs.FirstOrDefault(p => p.A == a && p.B == b);
}

/// <summary>
/// The trainer's power against one or two power meters', from the ride CSV (<see cref="RideCsv"/>; <c>TrainerBridge
/// power-report</c>): ride by ride, in blocks of minutes from the ride's start, how the gaps change as the trainer warms
/// up and whether they are an offset (watts) or a scale (percent). Only the seconds where the sources compared were all
/// above <c>minW</c> count (no coasting, no stops). A dual-sided meter also gives "left x2", what a left-only meter in its
/// place would show: against a left-only crank it tells the crank's own error from the legs' balance.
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
    /// <summary>A's minutes must span this much for the offset/scale fit.</summary>
    public const double FitSpanW = 60;
    /// <summary>A source with fewer seconds pedalled in a ride than this is left out of it.</summary>
    const int MinSeconds = 120;

    public const string Trainer = "trainer", Meter = "meter", Meter2 = "meter2", LeftX2 = " left x2";

    static readonly string[] Names = [Trainer, Meter, Meter2, Meter + LeftX2, Meter2 + LeftX2];

    /// <param name="W">Watts by <see cref="Names"/>; null: nothing from that source in this second.</param>
    readonly record struct Row(DateTime At, double?[] W, double? Cadence);

    public static IReadOnlyList<RidePower> Analyse(IEnumerable<string> lines, DateTime day, double blockMin = 5, int minW = 50)
    {
        var rides = new List<List<Row>>();
        Dictionary<string, int>? col = null;
        DateTime? last = null, pedalled = null;
        var date = day.Date;
        foreach (var line in lines)
        {
            var p = line.Split(',');
            if (p[0] == "time")
            {
                col = p.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i);
                continue;
            }
            if (col is null || Number(p, col, "power") is not { } tw) continue;
            if (!TimeSpan.TryParseExact(p[0], @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var t)) continue;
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
            rides[^1].Add(new Row(at,
                [tw, Number(p, col, "meter_power"), Number(p, col, "meter2_power"), 2 * Number(p, col, "meter_left"), 2 * Number(p, col, "meter2_left")],
                Number(p, col, "meter_cadence") ?? Number(p, col, "meter2_cadence") ?? Number(p, col, "cadence")));
        }
        return rides.Where(r => r.Count > 0).Select(r => Ride(r, blockMin, minW)).OfType<RidePower>().ToList();
    }

    static double? Number(string[] p, Dictionary<string, int> col, string name) =>
        col.TryGetValue(name, out var i) && i < p.Length && double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    static RidePower? Ride(List<Row> rows, double blockMin, int minW)
    {
        var start = rows[0].At;
        double Min(Row r) => (r.At - start).TotalMinutes;
        List<Row> Pedalled(params int[] sources) => rows.Where(r => sources.All(s => r.W[s] >= minW)).ToList();

        // the sources in this ride: a meter that was hardly there (or not at all) is left out
        var used = Enumerable.Range(0, Names.Length).Where(s => Pedalled(s).Count >= MinSeconds).ToArray();
        if (!used.Contains(0) || used.Length < 2) return null;

        var blocks = Blocks(Pedalled(used), used);
        var pairs = new List<PowerPair>();
        // the trainer and the meters against each other, then each meter against the left side of the other one
        foreach (var (a, b) in new[] { (0, 1), (0, 2), (1, 2), (1, 4), (2, 3) })
            if (used.Contains(a) && used.Contains(b) && Compare(a, b) is { } pair) pairs.Add(pair);
        if (pairs.Count == 0) return null;

        var share = new Dictionary<string, double>();
        foreach (var (meter, left) in new[] { (1, 3), (2, 4) })
            if (used.Contains(left) && rows.Where(r => r.W[meter] >= minW && r.W[left] is not null).ToList() is { Count: > 0 } both)
                share[Names[meter]] = both.Average(r => r.W[left]!.Value) / 2 / both.Average(r => r.W[meter]!.Value);
        return new RidePower(start, rows.Last(r => r.W[0] >= minW).At, used.Select(s => Names[s]).ToList(), blocks, pairs, share);

        List<PowerBlock> Blocks(List<Row> all, int[] sources) => all.GroupBy(r => (int)(Min(r) / blockMin)).OrderBy(g => g.Key)
            .Where(g => g.Count() >= blockMin * 60 * 0.3)   // else mostly coasting or stopped
            .Select(g => new PowerBlock(g.Key * blockMin, sources.Select(s => g.Average(r => r.W[s]!.Value)).ToList(),
                g.Where(r => r.Cadence is not null).Select(r => r.Cadence!.Value).DefaultIfEmpty(0).Average(), g.Count())).ToList();

        PowerPair? Compare(int a, int b)
        {
            var both = Pedalled(a, b);
            if (both.Count < MinSeconds) return null;
            double aw = both.Average(r => r.W[a]!.Value), bw = both.Average(r => r.W[b]!.Value);
            var gaps = Blocks(both, [a, b]).Select(x => x.W[0] - x.W[1]).DefaultIfEmpty(aw - bw).ToList();
            var minutes = both.GroupBy(r => (int)Min(r)).Where(g => g.Count() >= 40)
                .Select(g => (H: (g.Key + 0.5) / 60, A: g.Average(r => r.W[a]!.Value), B: g.Average(r => r.W[b]!.Value))).ToList();
            PowerFit? fit = null;
            double? drift = null;
            if (minutes.Count >= 5)
            {
                double lo = minutes.Min(m => m.A), hi = minutes.Max(m => m.A);
                bool steps = hi - lo >= FitSpanW;
                if (steps)
                {
                    var (scale, offset) = Line(minutes.Select(m => (m.A, m.B)).ToList());
                    fit = new PowerFit(scale, offset, lo, hi);
                }
                if (minutes.Count >= 10 && minutes[^1].H - minutes[0].H >= 20 / 60.0)
                    drift = Drift(minutes.Select(m => (m.H, m.A, m.A - m.B)).ToList(), steps);
            }
            return new PowerPair(Names[a], Names[b], both.Count, aw, bw, gaps.Min(), gaps.Max(), drift, fit);
        }
    }

    /// <summary>
    /// The gap's change per hour. A gap that depends on the power (a scale) changes with every step of a workout, and an
    /// offset is a different percentage at each: with steps in the ride both the hours and the gap are first taken at the
    /// same power (what is left of them after their own lines over the power).
    /// </summary>
    static double? Drift(List<(double H, double W, double Gap)> m, bool steps)
    {
        if (!steps) return Line(m.Select(x => (x.H, x.Gap)).ToList()).Slope;
        var (hs, hi) = Line(m.Select(x => (x.W, x.H)).ToList());
        var (gs, gi) = Line(m.Select(x => (x.W, x.Gap)).ToList());
        var rest = m.Select(x => (H: x.H - (hs * x.W + hi), Gap: x.Gap - (gs * x.W + gi))).ToList();
        double mean = m.Average(x => x.H), all = m.Sum(x => (x.H - mean) * (x.H - mean)), left = rest.Sum(x => x.H * x.H);
        return left < all * 0.2 ? null : rest.Sum(x => x.H * x.Gap) / left;   // null: the power went with the time, no telling which it was
    }

    /// <summary>Least squares y = Slope × x + Intercept.</summary>
    static (double Slope, double Intercept) Line(List<(double X, double Y)> pts)
    {
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxx = pts.Sum(p => (p.X - mx) * (p.X - mx)), sxy = pts.Sum(p => (p.X - mx) * (p.Y - my));
        double slope = sxx > 0 ? sxy / sxx : 0;
        return (slope, my - slope * mx);
    }

    public static string Format(RidePower r, double blockMin = 5)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(c, "ride {0:yyyy-MM-dd HH:mm}-{1:HH:mm} ({2:0} min), mean watts in {3:0.#}-min blocks", r.Start, r.End, (r.End - r.Start).TotalMinutes, blockMin));
        sb.AppendLine("    min" + string.Concat(r.Sources.Select(s => "  " + s.PadLeft(Math.Max(7, s.Length)))) + "  cadence      s");
        foreach (var b in r.Blocks)
            sb.AppendLine(string.Format(c, "  {0,5:0}", b.FromMin) +
                string.Concat(r.Sources.Zip(b.W, (s, w) => "  " + w.ToString("0.0", c).PadLeft(Math.Max(7, s.Length)))) +
                string.Format(c, "  {0,7:0}  {1,5}", b.Cadence, b.Seconds));
        foreach (var p in r.Pairs)
        {
            sb.AppendLine(string.Format(c, "{0} - {1}: {2:+0.0;-0.0;0.0} W ({3:0.0} against {4:0.0} W over {5} s; {1}/{0} {6:0.000}), its blocks {7:+0.0;-0.0;0.0} to {8:+0.0;-0.0;0.0} W",
                p.A, p.B, p.GapW, p.AW, p.BW, p.Seconds, p.Ratio, p.MinGapW, p.MaxGapW));
            sb.AppendLine(p.Fit is { } f
                ? string.Format(c, "    {0} = {1:0.000} x {2} {3:+0.0;-0.0;+0.0} W ({2} at {4:0}-{5:0} W)", p.B, f.Scale, p.A, f.OffsetW, f.MinW, f.MaxW)
                : string.Format(c, "    offset or scale: too even a ride to tell ({0}'s minutes within {1:0} W: ride some steps)", p.A, FitSpanW));
            sb.AppendLine(p.DriftWPerHour is { } d
                ? string.Format(c, "    drift: the gap changes by {0:+0.0;-0.0;0.0} W per hour at the same power", d)
                : "    drift: cannot tell (under 20 minutes, or the power went with the time)");
        }
        foreach (var (meter, share) in r.LeftShare)
            sb.AppendLine(string.Format(c, "{0}: left {1:0.0} % / right {2:0.0} %", meter, share * 100, (1 - share) * 100));
        return sb.ToString();
    }
}
