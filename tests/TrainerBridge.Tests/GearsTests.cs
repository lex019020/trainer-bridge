using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class GearsTests
{
    static readonly BridgeConfig Cfg = new() { RiderMassKg = 75 };

    [Fact]
    public void FirstAndLastGearDifferClearlyOnTheFlatAt90Rpm()
    {
        var m = new GearPowerModel(Cfg);
        double low = m.RawPower(90, Cfg.GearRatios[0], SimParams.Flat);
        double high = m.RawPower(90, Cfg.GearRatios[^1], SimParams.Flat);
        Assert.InRange(low, 5, 60);       // gear 1: about 8.5 km/h, almost no load
        Assert.True(high > 400, $"gear 24: {high:0} W");
        Assert.True(high / low > 20);
    }

    [Fact]
    public void StartGearOnTheFlatIsAnEasyRide()
    {
        var m = new GearPowerModel(Cfg);
        double p = m.RawPower(90, Cfg.GearRatios[Cfg.StartGear - 1], SimParams.Flat);
        Assert.InRange(p, 90, 200); // gear 12 at 90 rpm is about 27 km/h
    }

    [Fact]
    public void EveryGearUpNeedsMorePower()
    {
        var m = new GearPowerModel(Cfg);
        var climb = SimParams.Flat with { GradePercent = 5 };
        double prev = 0;
        foreach (var r in Cfg.GearRatios)
        {
            double p = m.RawPower(80, r, climb);
            Assert.True(p > prev);
            prev = p;
        }
    }

    [Fact]
    public void ClimbNeedsMoreThanFlatAndDescentLess()
    {
        var m = new GearPowerModel(Cfg);
        double ratio = Cfg.GearRatios[11];
        double flat = m.RawPower(85, ratio, SimParams.Flat);
        Assert.True(m.RawPower(85, ratio, SimParams.Flat with { GradePercent = 6 }) > flat * 2);
        Assert.True(m.RawPower(85, ratio, SimParams.Flat with { GradePercent = -4 }) < flat);
    }

    [Fact]
    public void KnownPhysicsValue()
    {
        // 75 kg, flat, crr 0.004, CdA 0.4, 10 m/s: rolling 2.94 N + aero 24.5 N = 27.4 N -> 274 W
        double p = Physics.Power(10, 0, 75, 0.004, 0.4);
        Assert.InRange(p, 270, 278);
    }

    [Fact]
    public void ModelClampsAndRateLimitsButJumpsOnGearChange()
    {
        var cfg = new BridgeConfig { MaxPowerRateWps = 100 };
        var m = new GearPowerModel(cfg);
        int first = m.Update(90, cfg.GearRatios[11], SimParams.Flat, 0.25);
        // a big gear jump is applied at once
        m.OnGearChanged();
        int jumped = m.Update(90, cfg.GearRatios[20], SimParams.Flat, 0.25);
        Assert.True(jumped > first + 150, $"{first} -> {jumped}");
        // a cadence change without a gear change is rate limited (100 W/s * 0.25 s)
        int next = m.Update(30, cfg.GearRatios[20], SimParams.Flat, 0.25);
        Assert.InRange(jumped - next, 0, 26);
        // never above the maximum
        m.OnGearChanged();
        Assert.Equal(cfg.MaxPowerW, m.Update(120, cfg.GearRatios[^1], SimParams.Flat with { GradePercent = 15 }, 0.25));
    }

    [Fact]
    public void GearBoxStaysInRange()
    {
        var g = new GearBox(GearTable.Default, 23);
        Assert.True(g.Up());
        Assert.False(g.Up());
        Assert.Equal(24, g.Gear);
        g.Set(1);
        Assert.False(g.Down());
        Assert.Equal(1, g.Gear);
    }
}
