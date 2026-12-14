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
                "30.0", 90, t, m?.ToString(CultureInfo.InvariantCulture) ?? "", m is null ? "" : "90");
        }
    }

    static IReadOnlyList<RidePower> Analyse(params IEnumerable<string>[] parts) =>
        PowerReport.Analyse(new[] { RideCsv.Header }.Concat(parts.SelectMany(p => p)), Day);

    [Fact]
    public void AnOffsetIsToldFromAScale()
    {
        // steps 100-300 W, 5 min each, the meter 15 W under the trainer at every step
        var s = Enumerable.Range(0, 5).SelectMany(k => Enumerable.Repeat((100 + 50 * k, (int?)(85 + 50 * k)), 300));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        Assert.NotNull(ride.Fit);
        Assert.Equal(1.0, ride.Fit!.Scale, 3);
        Assert.Equal(-15, ride.Fit.OffsetW, 1);
        Assert.Equal(15, ride.TrainerW - ride.MeterW, 1);
        // per block the ratio grows with the power: an offset, not a percentage
        Assert.True(ride.Blocks[0].Ratio < ride.Blocks[^1].Ratio);
        Assert.Contains("offset of -15.0 W", PowerReport.Format(ride));
    }

    [Fact]
    public void DriftIsTheRatiosLineOverTheRide()
    {
        // 150 W on the trainer for an hour, the meter from 95 % of it to 89 %: -6 % per hour
        var s = Enumerable.Range(0, 3600).Select(i => (150, (int?)Math.Round(150 * (0.95 - 0.06 * i / 3600.0))));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        Assert.Equal(12, ride.Blocks.Count);
        Assert.Equal(-0.06, ride.DriftPerHour!.Value, 2);
        Assert.Null(ride.Fit);   // 150 W throughout: no offset or scale to tell
        Assert.Contains("too even", PowerReport.Format(ride));
    }

    [Fact]
    public void CoastingAndStopsDoNotCount()
    {
        // 10 min at 150/135 with a minute of coasting (trainer 0, meter 0) and a minute with no meter at all
        var s = Enumerable.Repeat((150, (int?)135), 240).Concat(Enumerable.Repeat((0, (int?)0), 60))
            .Concat(Enumerable.Repeat((150, (int?)null), 60)).Concat(Enumerable.Repeat((150, (int?)135), 240));
        var ride = Assert.Single(Analyse(Rows(new TimeSpan(10, 0, 0), s)));
        Assert.Equal(480, ride.Seconds);
        Assert.Equal(0.9, ride.Ratio, 3);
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
        Assert.Equal(0.95, rides[1].Ratio, 3);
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
