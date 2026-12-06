using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class PowerMatchTests
{
    const double Dt = 0.25;

    static void Ride(PowerMatch m, double seconds, int trainerW, int meterW)
    {
        for (double t = 0; t < seconds; t += Dt) m.Add(Dt, trainerW, meterW);
    }

    [Fact]
    public void OneUntilBothHaveBeenPedalledFor15Seconds()
    {
        var m = new PowerMatch();
        Ride(m, 10, 160, 144);
        Assert.False(m.Learned);
        Assert.Equal(1, m.Ratio);
        Assert.Equal(150, m.Scale(150));
        Ride(m, 6, 160, 144);
        Assert.True(m.Learned);
        Assert.Equal(1.11, m.Ratio);
        Assert.Equal(167, m.Scale(150));
    }

    [Fact]
    public void CoastsAndStopsAreLeftOut()
    {
        var m = new PowerMatch();
        Ride(m, 20, 160, 144);
        Ride(m, 30, 0, 0);
        Ride(m, 30, 45, 20);       // spinning out: neither figure worth comparing
        Ride(m, 30, 160, 0);       // the meter between strokes
        Assert.Equal(1.11, m.Ratio);
    }

    [Fact]
    public void ALaterRatioTakesOverWithinAFewMinutes()
    {
        var m = new PowerMatch();
        Ride(m, 120, 160, 144);
        Ride(m, 240, 156, 150);
        Assert.Equal(1.04, m.Ratio);
    }

    [Fact]
    public void KeptWithinBounds()
    {
        var m = new PowerMatch();
        Ride(m, 30, 300, 100);
        Assert.Equal(PowerMatch.MaxRatio, m.Ratio);
        m.Clear();
        Assert.False(m.Learned);
        Ride(m, 30, 100, 300);
        Assert.Equal(PowerMatch.MinRatio, m.Ratio);
    }

    [Fact]
    public void InErgTheMeterReadsTheTarget()
    {
        // a crank reading 11 % under the trainer (the laptop, 2026-12-06): learned in FLAT, then the own ERG at 150 W
        const double under = 1.11;
        var m = new PowerMatch();
        Ride(m, 60, 165, (int)Math.Round(165 / under));
        int meterW = 0;
        for (double t = 0; t < 300; t += Dt)
        {
            int trainerW = m.Scale(150);          // the trainer holds what it is told, by its own reading
            meterW = (int)Math.Round(trainerW / under);
            m.Add(Dt, trainerW, meterW);
        }
        Assert.InRange(meterW, 149, 151);
        Assert.Equal(1.11, m.Ratio);              // scaling the target does not move the ratio it is scaled by
    }
}
