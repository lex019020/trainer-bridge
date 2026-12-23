using System.Globalization;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class PowerReportTests
{
    static readonly DateTime Day = new(2026, 12, 14);

    /// <summary>Ride CSV rows a second apart from <paramref name="start"/>: (trainer W, meter W or null) per second.</summary>
    static IEnumerable<string> Rows(TimeSpan start, IEnumerable<(int Trainer, int? Meter)> seconds)
    {
        int i = 0;
        foreach (var (t, m) in seconds)
        {
            var at = start + TimeSpan.FromSeconds(i++);
            yield return string.Join(",", $"{at.Hours:00}:{at.Minutes:00}:{at.Seconds:00}", "Flat", 12, "2.40", "0.00", "sim", "0.00", "0.0040", "0.01", "",
                "30.0", 90, t, m?.ToString(CultureInfo.InvariantCulture) ?? "", m is null ? "" : "90", "", "", "", "");
        }
    }

    /// <summary>The same with power pedals as the second meter: (trainer, left-only crank, pedals, the left pedal's own watts).</summary>
    static IEnumerable<string> Three(IEnumerable<(int Trainer, int Crank, int Pedals, int Left)> seconds) =>
        seconds.Select((s, i) => string.Join(",", new DateTime(2026, 12, 14, 10, 0, 0).AddSeconds(i).ToString("HH:mm:ss"), "Flat", 12, "2.40", "0.00", "sim", "0.00",
            "0.0040", "0.01", "", "30.0", 90, s.Trainer, s.Crank, 90, "", s.Pedals, 90, s.Left));

    static IReadOnlyList<RidePower> Analyse(params IEnumerable<string>[] parts) =>
        PowerReport.Analyse(new[] { RideCsv.Header }.Concat(parts.SelectMany(p => p)), Day);

    [Fact]
    public void AnOffsetIsToldFromAScale()
    {
        // steps 100-300 W, 5 min each, the meter 15 W under the trainer at every step
        var s = Enumerable.Range(0, 5).SelectMany(k => Enumerable.Repeat((100 + 50 * k, (int?)(85 + 50 * k)), 300));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        var pair = Assert.Single(ride.Pairs);
        Assert.Equal((PowerReport.Trainer, PowerReport.Meter), (pair.A, pair.B));
        Assert.Equal(1.0, pair.Fit!.Scale, 3);
        Assert.Equal(-15, pair.Fit.OffsetW, 1);
        Assert.Equal(15, pair.GapW, 1);
        Assert.Null(pair.DriftWPerHour);   // the power only went up with the time: a scale would look like a drift
        Assert.Contains("meter = 1.000 x trainer -15.0 W", PowerReport.Format(ride));
    }

    [Fact]
    public void DriftIsInWattsPerHour()
    {
        // 150 W on the trainer for an hour, the gap from 8 to 17 W
        var s = Enumerable.Range(0, 3600).Select(i => (150, (int?)Math.Round(142 - 9 * i / 3600.0)));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        Assert.Equal(12, ride.Blocks.Count);
        var pair = Assert.Single(ride.Pairs);
        Assert.InRange(pair.DriftWPerHour!.Value, 8.7, 9.3);
        Assert.InRange(pair.MinGapW, 8, 9);
        Assert.InRange(pair.MaxGapW, 16, 17);
        Assert.Null(pair.Fit);   // 150 W throughout: no offset or scale to tell
        Assert.Contains("too even", PowerReport.Format(ride));
    }

    [Fact]
    public void AWorkoutsStepsAreNoDrift()
    {
        // as on 2026-12-16: 205 W intervals, then an easy end; the meter 10 % under, so the gap in watts changes at each step
        int[] steps = [150, 205, 205, 113, 205, 205, 113, 113];
        var s = steps.SelectMany(w => Enumerable.Repeat((w, (int?)Math.Round(w * 0.9)), 300));
        var pair = Assert.Single(Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s))).Pairs);
        Assert.InRange(pair.DriftWPerHour!.Value, -0.6, 0.6);
        Assert.InRange(pair.Fit!.Scale, 0.89, 0.91);
        // the same steps with the gap also growing by 4 W an hour
        var g = steps.SelectMany(w => Enumerable.Repeat(w, 300)).Select((w, i) => (w, (int?)Math.Round(w - 10 - 4 * i / 3600.0)));
        Assert.InRange(Assert.Single(Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), g))).Pairs).DriftWPerHour!.Value, 3.3, 4.7);
    }

    [Fact]
    public void PedalsNextToTheCrankTellItsErrorFromTheLegsBalance()
    {
        // 200 W by the pedals, 94 W of it left (47 %); the left-only crank doubles its own 94 W; the trainer 5 W under the pedals
        var ride = Assert.Single(Analyse(Three(Enumerable.Repeat((195, 188, 200, 94), 1800))));
        Assert.Equal([PowerReport.Trainer, PowerReport.Meter, PowerReport.Meter2, "meter2 left x2"], ride.Sources);
        Assert.Equal([195, 188, 200, 188], ride.Blocks[0].W);
        Assert.Equal(4, ride.Pairs.Count);
        Assert.Equal(7, ride.Pair("trainer", "meter")!.GapW, 3);
        Assert.Equal(-5, ride.Pair("trainer", "meter2")!.GapW, 3);
        Assert.Equal(-12, ride.Pair("meter", "meter2")!.GapW, 3);
        Assert.Equal(0, ride.Pair("meter", "meter2 left x2")!.GapW, 3);   // the crank is right: the 12 W are the legs'
        Assert.Equal(0.47, ride.LeftShare["meter2"], 3);
        Assert.Contains("meter2: left 47.0 % / right 53.0 %", PowerReport.Format(ride));
    }

    [Fact]
    public void ARideWithThePedalsAloneIsReportedToo()
    {
        var rows = Three(Enumerable.Repeat((195, 0, 200, 94), 1800)).Select(r => { var p = r.Split(','); p[13] = p[14] = ""; return string.Join(",", p); });
        var ride = Assert.Single(Analyse(rows));
        Assert.Equal(("trainer", "meter2"), (Assert.Single(ride.Pairs).A, ride.Pairs[0].B));
    }

    [Fact]
    public void ACsvFromBeforeTheSecondMeterStillReads()
    {
        var before = "time,mode,gear,ratio,app_grade,cmd,grade,crr,cw,watts_or_level,speed_kmh,cadence,power,meter_power,meter_cadence";
        var rows = Enumerable.Range(0, 1200).Select(i => $"10:{i / 60:00}:{i % 60:00},Flat,12,2.40,0.00,sim,0.00,0.0040,0.01,,30.0,90,150,135,90");
        Assert.Equal(15, Assert.Single(Assert.Single(PowerReport.Analyse(new[] { before }.Concat(rows), Day)).Pairs).GapW, 3);
    }

    [Fact]
    public void CoastingAndStopsDoNotCount()
    {
        // 10 min at 150/135 with a minute of coasting (trainer 0, meter 0) and a minute with no meter at all
        var s = Enumerable.Repeat((150, (int?)135), 240).Concat(Enumerable.Repeat((0, (int?)0), 60))
            .Concat(Enumerable.Repeat((150, (int?)null), 60)).Concat(Enumerable.Repeat((150, (int?)135), 240));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        Assert.Equal(480, ride.Pairs[0].Seconds);
        Assert.Equal(0.9, ride.Pairs[0].Ratio, 3);
    }

    [Fact]
    public void APauseBeginsAnotherRideAndMidnightIsTheNextDay()
    {
        var a = Rows(new TimeSpan(23, 50, 0), Enumerable.Repeat((150, (int?)135), 900));   // to 00:05 the next day
        var b = Rows(new TimeSpan(1, 0, 0), Enumerable.Repeat((200, (int?)190), 600));
        var rides = Analyse(a, b);
        Assert.Equal(2, rides.Count);
        Assert.Equal(new DateTime(2026, 12, 14, 23, 50, 0), rides[0].Start);
        Assert.Equal(new DateTime(2026, 12, 15, 0, 4, 59), rides[0].End);
        Assert.Equal(new DateTime(2026, 12, 15, 1, 0, 0), rides[1].Start);
        Assert.Equal(0.95, rides[1].Pairs[0].Ratio, 3);
    }

    [Fact]
    public void ARideCountsFromItsFirstPedalStrokeAndEndsInALongPause()
    {
        // 2 min in the menus, 10 min ridden, 8 min in the menus (rows go on, nobody pedals), 10 min ridden again
        var s = Enumerable.Repeat((0, (int?)0), 120).Concat(Enumerable.Repeat((150, (int?)135), 600))
            .Concat(Enumerable.Repeat((0, (int?)0), 480)).Concat(Enumerable.Repeat((160, (int?)150), 600));
        var rides = Analyse(Rows(new TimeSpan(12, 0, 0), s));
        Assert.Equal(2, rides.Count);
        Assert.Equal(new DateTime(2026, 12, 14, 12, 2, 0), rides[0].Start);
        Assert.Equal(new DateTime(2026, 12, 14, 12, 11, 59), rides[0].End);
        Assert.Equal(new DateTime(2026, 12, 14, 12, 20, 0), rides[1].Start);
        Assert.Equal(0, rides[1].Blocks[0].FromMin);
    }

    [Fact]
    public void AnOldCsvWithoutTheMeterHasNoRides()
    {
        var old = "time,mode,gear,ratio,app_grade,cmd,grade,crr,cw,watts_or_level,speed_kmh,cadence,power";
        var rows = Enumerable.Range(0, 600).Select(i => $"10:{i / 60:00}:{i % 60:00},Flat,12,2.40,0.00,sim,0.00,0.0040,0.01,,30.0,90,150");
        Assert.Empty(PowerReport.Analyse(new[] { old }.Concat(rows), Day));
    }

    [Fact]
    public void ANewHeaderNeverJoinsAnOldFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-ridecsv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var now = new DateTime(2026, 12, 14, 10, 0, 0);
            var day = Path.Combine(dir, "ride-2026-12-14.csv");
            Assert.Equal(day, RideCsv.PathFor(dir, now));                  // none yet
            File.WriteAllText(day, "");
            Assert.Equal(day, RideCsv.PathFor(dir, now));                  // empty: written from the start
            File.WriteAllText(day, RideCsv.Header + "\n10:00:00,...\n");
            Assert.Equal(day, RideCsv.PathFor(dir, now));                  // these columns: appended to
            File.WriteAllText(day, "time,mode,gear,ratio,app_grade,cmd,grade,crr,cw,watts_or_level,speed_kmh,cadence,power\n");
            Assert.Equal(Path.Combine(dir, "ride-2026-12-14-2.csv"), RideCsv.PathFor(dir, now));   // older columns
        }
        finally { Directory.Delete(dir, true); }
    }
}
