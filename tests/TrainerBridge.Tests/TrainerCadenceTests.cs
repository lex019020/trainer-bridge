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
        // (113 W: the trainer's target from the drop on; the power below 60 % of it at 4–7 s and 15–18 s is no coasting:
        // the speed rose again within 3 s)
        var sent = Ticks(tc, start, rows, 113).Select(t => t.Sent).ToArray();
        // the rider kept turning at 80–105 rpm: not 187, not 0
        Assert.All(sent, c => Assert.InRange(c, 70, 112));
        Assert.True(tc.Replacing is false);                    // and the trainer's own figure is back once it fits
        Assert.Equal(78, sent[^1]);
    }

    /// <summary>
    /// The rows fed as the engine does: every 250 ms the trainer's latest figures (a row holds until the next one).
    /// Returns what was sent at each tick, by seconds from the start.
    /// </summary>
    static List<(double S, double Sent)> Ticks(TrainerCadence tc, DateTime start, (int s, double kmh, double rpm, int w)[] rows, int? targetW, bool trust = false)
    {
        var sent = new List<(double, double)>();
        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            double until = i + 1 < rows.Length ? rows[i + 1].s : r.s + 1;
            for (double t = r.s; t < until - 1e-9; t += 0.25)
                sent.Add((t, tc.Next(r.rpm, r.kmh, r.w, start.AddSeconds(t), targetW, trust)));
        }
        return sent;
    }

    [Fact]
    public void StoppingThePedalsUnderErgIsZeroWithinSeconds()
    {
        var tc = Learnt(out var start);
        // the ride log of 2026-12-05 13:49:44, a sprint over (ERG 844 → 124 W) and the rider stops pedalling: the D500
        // says 92 rpm for 12 s and 0–63 W from the flywheel while it slows down; at 13:49:56 the rider pedals again
        (int s, double kmh, double rpm, int w)[] rows =
        [
            (0, 28.5, 93, 794), (1, 30.4, 92, 524), (2, 30.6, 92, 31), (3, 29.1, 92, 0), (4, 28.1, 92, 50),
            (6, 27.4, 92, 51), (7, 26.2, 92, 29), (8, 24.8, 92, 0), (9, 23.9, 92, 41), (10, 22.9, 92, 46),
            (11, 22.0, 92, 63), (12, 23.5, 92, 119), (13, 23.7, 92, 124), (14, 24.0, 92, 125), (15, 24.1, 49, 125),
            (16, 24.1, 74, 124), (17, 23.7, 75, 122),
        ];
        var sent = Ticks(tc, start, rows, 124);
        // 0 three seconds after the power fell (at 2 s), until the rider pedals again
        Assert.All(sent.Where(t => t.S is >= 5 and < 12), t => Assert.Equal(0, t.Sent));
        Assert.All(sent.Where(t => t.S < 4.75), t => Assert.True(t.Sent > 85));
        // then what the speed gives (the trainer's 92 and 49 are stale), and the trainer's own once it fits
        Assert.All(sent.Where(t => t.S >= 12), t => Assert.InRange(t.Sent, 70, 80));
        Assert.Equal(75, sent[^1].Sent);
        Assert.False(tc.Coasting);
    }

    [Fact]
    public void AShortDipAfterASprintIsNoCoasting()
    {
        var tc = Learnt(out var start);
        // the ride log of 2026-12-05 13:44:29 and 13:55:08 (ERG 124 W after sprints): the power falls to 10 → 0 W, or
        // 69 → 10 → 22 W, for two seconds while the rider pedals on, and the D500 says 0 rpm meanwhile
        (int s, double kmh, double rpm, int w)[] rows =
        [
            (0, 28.2, 95, 711), (1, 29.9, 94, 479), (2, 32.8, 94, 222), (3, 30.6, 94, 10), (4, 29.3, 94, 0),
            (5, 30.8, 0, 139), (7, 32.2, 0, 50), (8, 32.8, 0, 80), (9, 32.6, 0, 93), (10, 31.9, 0, 119),
            (11, 30.9, 27, 121), (12, 30.3, 74, 121), (13, 30.1, 100, 122),
            (20, 22.2, 0, 120), (21, 20.3, 0, 69), (22, 17.6, 0, 10), (23, 16.0, 0, 22), (24, 20.9, 0, 137),
        ];
        var sent = Ticks(tc, start, rows, 124);
        Assert.All(sent, t => Assert.True(t.Sent > 45, $"{t.Sent:0} rpm at {t.S} s"));
        Assert.All(sent.Where(t => t.S < 14), t => Assert.True(t.Sent > 90, $"{t.Sent:0} rpm at {t.S} s"));
    }

    [Fact]
    public void WithNoPowerTargetTheTrainersStaleFigureEndsWhenCoasting()
    {
        var tc = Learnt(out var start);
        // the gears, the trainer in its own simulation: no power target; the D500 repeats 92 rpm as the flywheel slows
        (int s, double kmh, double rpm, int w)[] rows =
            [(0, 30.0, 92, 150), (1, 29.0, 92, 10), (2, 28.0, 92, 0), (3, 27.0, 92, 0), (4, 26.0, 92, 0), (5, 25.0, 92, 0)];
        var sent = Ticks(tc, start, rows, null);
        Assert.Equal(92, sent.First(t => t.S == 3.75).Sent);
        Assert.All(sent.Where(t => t.S >= 4), t => Assert.Equal(0, t.Sent));
    }

    [Fact]
    public void InASprintTheTrainersFigureIsTrusted()
    {
        var tc = Learnt(out var now);
        // under the sprint's load the flywheel lags: 24.9 km/h gives 78 rpm while the rider turns 90
        Assert.Equal(90, tc.Next(90, 24.9, 700, now, 700, trustTrainer: true));
        Assert.False(tc.Replacing);
        Assert.Equal(78, tc.Next(90, 24.9, 700, now.AddSeconds(1), 700), 0);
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
