using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class PowerAverageTests
{
    static readonly DateTime T0 = new(2026, 12, 6, 12, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void NothingBeforeTheFirstReading()
    {
        var a = new PowerAverage();
        Assert.Null(a.Over(3, T0));
        a.Add(130, T0);
        a.Clear();
        Assert.Null(a.Over(3, T0.AddSeconds(1)));
    }

    [Fact]
    public void ASingleSidedCranksSwingsAreEvenedOut()
    {
        // a left crank under ERG at 137 W: a dip every few strokes (as on the laptop, 2026-12-06)
        int[] w = [132, 138, 137, 119, 131, 137, 117, 136, 138, 137, 120, 136];
        var a = new PowerAverage();
        for (int i = 0; i < w.Length; i++) a.Add(w[i], T0.AddSeconds(0.5 * i));
        var now = T0.AddSeconds(0.5 * w.Length);
        // the last 6 readings, each standing 0.5 s
        Assert.Equal((int)Math.Round(w[^6..].Average()), a.Over(3, now));
        Assert.InRange(a.Over(3, now)!.Value, 128, 134);
    }

    [Fact]
    public void ZeroSecondsIsTheLastReading()
    {
        var a = new PowerAverage();
        a.Add(200, T0);
        a.Add(100, T0.AddSeconds(1));
        Assert.Equal(100, a.Over(0, T0.AddSeconds(1.5)));
    }

    [Fact]
    public void EachReadingCountsForAsLongAsItStood()
    {
        var a = new PowerAverage();
        a.Add(100, T0);
        a.Add(200, T0.AddSeconds(2.5));
        // the window from 0.5 s: 100 W for 2 s, 200 W for 1 s
        Assert.Equal(133, a.Over(3, T0.AddSeconds(3.5)));
        // a reading just in: still the one before for most of the window
        a.Add(400, T0.AddSeconds(3.5));
        Assert.Equal(133, a.Over(3, T0.AddSeconds(3.5)));
    }

    [Fact]
    public void ACoastAfterAnEffortFallsToZeroWithinTheWindow()
    {
        var a = new PowerAverage();
        for (int i = 0; i < 10; i++) a.Add(300, T0.AddSeconds(i));
        for (int i = 10; i < 14; i++) a.Add(0, T0.AddSeconds(i));
        Assert.Equal(0, a.Over(3, T0.AddSeconds(14)));
    }

    [Fact]
    public void OldReadingsGoButTheLongestWindowStillHasThem()
    {
        var a = new PowerAverage();
        for (int i = 0; i <= 60; i++) a.Add(i < 55 ? 100 : 200, T0.AddSeconds(i));
        // the last 10 s: 100 W for 5 s, 200 W for 5 s; a longer window is cut to 10 s
        Assert.Equal(150, a.Over(PowerAverage.MaxSeconds, T0.AddSeconds(60)));
        Assert.Equal(150, a.Over(30, T0.AddSeconds(60)));
        Assert.Equal(200, a.Over(5, T0.AddSeconds(60)));
    }
}
