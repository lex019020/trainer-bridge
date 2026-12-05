using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class GearsTests
{
    [Fact]
    public void ARestoredGearOfAnotherTableKeepsItsRatio()
    {
        // SIM: Climbing (up to 3.50); the rider was in FLAT gear 27 of FlatRoad, about 4.44, when the bridge restarted
        var climbing = GearTable.For(GearPreset.Climbing, 0, 0, 0);
        double flat27 = GearTable.FlatRoad[26];
        var box = new GearBox(climbing, 1);
        box.SetRatio(flat27);
        Assert.Equal(climbing.Length, box.Gear);               // the nearest SIM gear for now...
        box.Replace(GearTable.FlatRoad);
        Assert.Equal(27, box.Gear);                            // ...and FLAT 27 again, not about 21
        Assert.Equal(flat27, box.Chosen);
    }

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
        double p = m.RawPower(90, Cfg.GearRatios[Cfg.FirstGear - 1], SimParams.Flat);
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

public class TrainerSimGearsTests
{
    static readonly BridgeConfig Cfg = new() { RiderMassKg = 75, TrainerSimMassKg = 85, TrainerCwFactor = 0.26, TrainerGearRatio = 2.6, CdA = 0.4 };

    /// <summary>Power the D500 produces for given parameters at its wheel speed (model fitted on a ride).</summary>
    static double TrainerPower(double speed, SimParams p)
    {
        double theta = Math.Atan(p.GradePercent / 100);
        return (Cfg.TrainerSimMassKg * Physics.G * (p.Crr * Math.Cos(theta) + Math.Sin(theta)) + Cfg.TrainerCwFactor * p.CwKgPerM * speed * speed) * speed;
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(4.0)]
    [InlineData(-2.0)]
    public void TrainerPowerMatchesTheVirtualBike(double grade)
    {
        var app = SimParams.Flat with { GradePercent = grade };
        foreach (var ratio in GearTable.Default)
        foreach (var cadence in new[] { 60.0, 90.0, 110.0 })
        {
            double trainerSpeed = Physics.Speed(cadence, Cfg.TrainerGearRatio, Cfg.WheelCircumferenceM);
            double want = Physics.Power(Physics.Speed(cadence, ratio, Cfg.WheelCircumferenceM), grade, Cfg.RiderMassKg, app.Crr, Cfg.CdA);
            var p = TrainerSimGears.For(app, ratio, trainerSpeed, Cfg);
            if (p.GradePercent is <= -19.9 or >= 39.9) continue; // clamped: beyond what a trainer can do
            double got = TrainerPower(trainerSpeed, p);
            // grade goes out in steps of 0.1 %: about 0.8 N
            Assert.True(Math.Abs(got - want) <= Math.Max(8, Math.Abs(want) * 0.05),
                $"ratio {ratio} cadence {cadence} grade {grade}: trainer {got:0} W, virtual {want:0} W ({p})");
        }
    }

    [Fact]
    public void ShiftingUpOnTheFlatIsClearlyHarder()
    {
        double v = 30 / 3.6; // trainer wheel speed
        var g12 = TrainerSimGears.For(SimParams.Flat, GearTable.Default[11], v, Cfg);
        var g16 = TrainerSimGears.For(SimParams.Flat, GearTable.Default[15], v, Cfg);
        Assert.InRange(TrainerPower(v, g12), 110, 180);  // about 28 km/h virtual
        Assert.InRange(TrainerPower(v, g16), 260, 380);  // about 37 km/h virtual
        Assert.Equal(TrainerSimGears.SentCw, g12.CwKgPerM);
    }

    [Fact]
    public void TablesAreMadeFromThreeNumbersAndThePresets()
    {
        var even = GearTable.Even(0.5, 3.5, 24);
        Assert.Equal(24, even.Length);
        Assert.Equal(0.5, even[0]);
        Assert.Equal(3.5, even[^1]);
        Assert.InRange(GearTable.StepPercent(even), 8.7, 8.9);               // equal steps of 8.8 %
        for (int i = 1; i < even.Length; i++) Assert.InRange(even[i] / even[i - 1], 1.086, 1.090);
        Assert.Same(GearTable.Default, GearTable.For(GearPreset.Zwift, 1, 2, 3));
        Assert.Equal(30, GearTable.For(GearPreset.Fine, 0, 0, 0).Length);
        Assert.Equal(GearTable.Even(0.6, 4, 20), GearTable.For(GearPreset.Custom, 0.6, 4, 20));
        Assert.Equal(24, GearTable.CountFor(0.5, 3.5, 8.8));
        Assert.Equal(30, GearTable.CountFor(0.5, 3.5, 6.9));
        // out of range numbers are held in
        var odd = GearTable.Even(0.01, 0.02, 500);
        Assert.Equal(60, odd.Length);
        Assert.True(odd[0] >= GearTable.MinRatio && odd[^1] > odd[0]);
    }

    [Fact]
    public void TheGearNearestARatioIsFoundOnALogScale()
    {
        Assert.Equal(12, GearTable.Nearest(GearTable.Default, 2.40));
        Assert.Equal(1, GearTable.Nearest(GearTable.Default, 0.3));
        Assert.Equal(24, GearTable.Nearest(GearTable.Default, 9));
        var climbing = GearTable.For(GearPreset.Climbing, 0, 0, 0);
        Assert.Equal(20, GearTable.Nearest(climbing, 2.40));                  // 2.50: the flat gear there
        // a table change keeps the ratio ridden
        var box = new GearBox(GearTable.Default, 12);
        box.Replace(climbing);
        Assert.Equal(24, box.Count);
        Assert.Equal(20, box.Gear);
        box.Replace(GearTable.Default);
        Assert.Equal(12, box.Gear);
    }

    [Fact]
    public void TheConfigFillsTheRatiosFromTheGearsUnlessItHasItsOwnList()
    {
        var cfg = new BridgeConfig { Gears = GearPreset.Climbing };
        cfg.Validate();
        Assert.False(cfg.OwnRatios);
        Assert.Equal(GearTable.For(GearPreset.Climbing, 0, 0, 0), cfg.GearRatios);
        Assert.Equal(0, cfg.StartGear);
        Assert.Equal(20, cfg.FirstGear);                                       // nearest 2.40 when no start gear is set
        cfg.Gears = GearPreset.Zwift;
        cfg.ApplyGears();
        Assert.Equal(12, cfg.FirstGear);

        var own = new BridgeConfig { Gears = GearPreset.Climbing, GearRatios = [1.0, 2.0, 3.0], StartGear = 9 };
        own.Validate();
        Assert.True(own.OwnRatios);
        Assert.Equal([1.0, 2.0, 3.0], own.GearRatios);
        Assert.Equal(3, own.StartGear);                                        // held in the list
    }

    [Fact]
    public void WhatATableMeansIsWorkedOutForTheRider()
    {
        var cfg = new BridgeConfig();
        // the user's rides: gear 1 (0.75) on 12 % at ~150 W gave ~57-62 rpm; 0.50 gives ~93
        Assert.InRange(GearInfo.ClimbRpm(0.75, 12, 150, 75, cfg), 58, 66);
        Assert.InRange(GearInfo.ClimbRpm(0.50, 12, 150, 75, cfg), 88, 99);
        Assert.InRange(GearInfo.SpeedKmh(3.5, 95, cfg), 40, 44);
        Assert.InRange(GearInfo.FlatStepPercent(GearTable.Default, 75, cfg), 18, 30);   // the logs: +22 % a step
        Assert.True(GearInfo.FlatStepPercent(GearTable.For(GearPreset.Fine, 0, 0, 0), 75, cfg) < GearInfo.FlatStepPercent(GearTable.Default, 75, cfg));
        Assert.Contains("24 gears 0.50–3.50", GearInfo.Describe(GearTable.For(GearPreset.Climbing, 0, 0, 0), 75, cfg));
    }

    [Fact]
    public void ASmoothShiftSettlesInAboutTwoTimeConstants()
    {
        var s = new ShiftSmoother();
        Assert.Equal(2.40, s.Advance(2.40, 0.25, 1));                         // the first value: at once
        double after = s.Advance(2.61, 0.25, 1);
        Assert.InRange(after, 2.43, 2.46);                                     // a quarter of a second: ~22 % of the way
        for (int i = 0; i < 7; i++) s.Advance(2.61, 0.25, 1);
        Assert.InRange(s.Now, 2.57, 2.61);                                     // 2 s: ~86 %
        for (int i = 0; i < 20; i++) s.Advance(2.61, 0.25, 1);
        Assert.Equal(2.61, s.Now);                                             // there (snapped)
        Assert.Equal(2.82, s.Advance(2.82, 0.25, 0));                          // off: at once
    }
}