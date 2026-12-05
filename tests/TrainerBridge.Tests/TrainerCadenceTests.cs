using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>The trainer's cadence checked against its speed: the D500 gets it wrong for seconds when an ERG interval ends.</summary>
public class TrainerCadenceTests
{
    static readonly DateTime T0 = new(2026, 12, 2, 15, 34, 0, DateTimeKind.Utc);

    /// <summary>Steady riding: 103 rpm at 32.9 km/h and 208 W (the bike's gear about 2.53), long enough to learn it.</summary>
    static TrainerCadence Learnt(out DateTime now)
    {
        var tc = new TrainerCadence(2.6, 2.105);
        now = T0;
        for (int i = 0; i < 20; i++, now = now.AddSeconds(1)) tc.Next(103, 32.9, 208, now);
        Assert.True(tc.Learnt);
        return tc;
    }

    [Fact]
    public void TheBikesGearIsLearntFromSteadyRiding()
    {
        var tc = Learnt(out _);
        Assert.InRange(tc.GearRatio(2.105), 2.50, 2.56);   // the settings said 2.6
    }

    [Fact]
    public void AnErgIntervalEndingKeepsTheCadenceTheSpeedGives()
    {
        var tc = Learnt(out var start);
        // the ride log of 2026-12-02 15:34:45, ERG 208 → 113 W: seconds from the drop, speed, the trainer's cadence, power
        (int s, double kmh, double rpm, int w)[] rows =
        [
            (0, 33.0, 108, 208), (1, 32.6, 110, 168), (2, 32.2, 141, 105), (4, 30.4, 172, 36), (5, 29.2, 172, 29),
            (6, 29.9, 160, 54), (7, 30.1, 187, 56), (8, 29.9, 184, 85), (9, 29.6, 183, 92), (10, 28.8, 183, 105),
            (11, 28.2, 136, 108), (12, 27.7, 66, 111), (13, 27.1, 66, 111), (15, 25.3, 66, 64), (16, 23.5, 0, 0),
            (17, 22.7, 0, 38), (18, 23.3, 0, 38), (19, 25.2, 0, 146), (20, 26.0, 0, 74), (21, 26.1, 0, 107),
            (22, 25.8, 3, 109), (23, 25.4, 77, 112), (24, 25.1, 78, 111),
        ];
        var sent = rows.Select(r => tc.Next(r.rpm, r.kmh, r.w, start.AddSeconds(r.s))).ToArray();
        // the rider kept turning at 80–105 rpm: not 187, not 0
        Assert.All(sent, c => Assert.InRange(c, 70, 112));
        Assert.True(tc.Replacing is false);                    // and the trainer's own figure is back once it fits
        Assert.Equal(78, sent[^1]);
    }

    [Fact]
    public void UntilTheGearIsLearntTheTrainersFigureGoesOn()
    {
        var tc = new TrainerCadence(2.6, 2.105);
        Assert.Equal(172, tc.Next(172, 30.4, 36, T0));
        Assert.False(tc.Replacing);
    }

    [Fact]
    public void CoastingIsZeroAfterAShortHold()
    {
        var tc = Learnt(out var now);
        Assert.Equal(103, tc.Next(0, 32.0, 0, now), 0);        // the D500's 0 while the flywheel turns: held
        Assert.Equal(0, tc.Next(0, 30.0, 0, now.AddSeconds(5)));
    }

    [Fact]
    public void StoppingThePedalsIsZeroWithinSeconds()
    {
        var tc = Learnt(out var start);
        // the ride log of 2026-11-25: the rider stops pushing at 28.9 km/h and coasts; the flywheel slows down
        (int s, double kmh, double rpm, int w)[] rows =
        [
            (0, 28.9, 95, 180), (1, 25.3, 95, 0), (2, 24.4, 0, 0), (3, 23.3, 0, 0), (4, 22.8, 0, 0), (5, 21.8, 0, 0),
        ];
        var sent = rows.Select(r => tc.Next(r.rpm, r.kmh, r.w, start.AddSeconds(r.s))).ToArray();
        Assert.Equal(new double[] { 95, 95, 95, 0, 0, 0 }, sent);           // not 95 until 5 s after the trainer's last figure
    }

    [Fact]
    public void ANewGearOnTheBikeIsBelievedAfterAWhile()
    {
        var tc = Learnt(out var now);
        // shifted on the bike: 90 rpm now gives 37 km/h (gear about 3.25, far from 2.53)
        for (int i = 0; i < 20; i++, now = now.AddSeconds(1)) tc.Next(90, 37, 220, now);
        Assert.InRange(tc.GearRatio(2.105), 3.2, 3.3);
        Assert.Equal(90, tc.Next(90, 37, 220, now));
        Assert.False(tc.Replacing);
    }
}
