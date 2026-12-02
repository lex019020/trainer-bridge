using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>FLAT's own gears: from easy spinning to a sprint around the cruising gear, and going between SIM and FLAT.</summary>
public class FlatGearsTests
{
    static readonly BridgeConfig Cfg = new();

    static double FlatWatts(double ratio, double rpm) =>
        Physics.Power(Physics.Speed(rpm, ratio, Cfg.WheelCircumferenceM), 0, 75, Cfg.Crr, Cfg.CdA);

    [Fact]
    public void TheFlatRoadTableGoesFromEasySpinningToASprintInSmallSteps()
    {
        var t = GearTable.FlatRoad;
        Assert.Equal(30, t.Length);
        Assert.Equal(1.60, t[0]);
        Assert.Equal(5.00, t[^1]);
        Assert.InRange(GearTable.StepPercent(t), 3.9, 4.1);
        Assert.InRange(FlatWatts(t[0], 90), 35, 60);                          // recovery
        Assert.True(FlatWatts(t[^1], 90) > 900);                              // a sprint at 90 rpm
        Assert.Equal(11, GearTable.Nearest(t, 2.34));                         // the cruising gear (2.34 at 90 rpm) sits low in the middle
        // on the Fine table it is gear 24: the 23 below are of no use on a flat road
        Assert.Equal(24, GearTable.Nearest(GearTable.For(GearPreset.Fine, 0, 0, 0), 2.34));
        Assert.InRange(GearInfo.FlatStepPercent(t, 75, Cfg), 8, 13);          // about +10 % power a step
    }

    [Fact]
    public void TheConfigFillsTheFlatGears()
    {
        var cfg = new BridgeConfig { Gears = GearPreset.Fine };
        cfg.Validate();
        Assert.Equal(FlatGearPreset.FlatRoad, cfg.FlatGears);
        Assert.Same(GearTable.FlatRoad, cfg.FlatGearRatios);

        cfg.FlatGears = FlatGearPreset.Same;
        cfg.ApplyGears();
        Assert.Same(cfg.GearRatios, cfg.FlatGearRatios);                      // the same array: no table change in FLAT

        cfg.FlatGears = FlatGearPreset.Custom;
        cfg.FlatGearEasiest = 1.8;
        cfg.FlatGearHardest = 4.4;
        cfg.FlatGearCount = 20;
        cfg.ApplyGears();
        Assert.Equal(GearTable.Even(1.8, 4.4, 20), cfg.FlatGearRatios);

        var odd = new BridgeConfig { FlatGears = FlatGearPreset.Custom, FlatGearEasiest = 0.01, FlatGearHardest = 0.02, FlatGearCount = 900 };
        odd.Validate();
        Assert.True(odd.FlatGearRatios[0] >= GearTable.MinRatio && odd.FlatGearRatios.Length <= GearTable.MaxCount);
    }

    [Fact]
    public void GoingToFlatAndBackLandsInTheSameGear()
    {
        var sim = GearTable.For(GearPreset.Fine, 0, 0, 0);
        for (int gear = 1; gear <= sim.Length; gear++)
        {
            var box = new GearBox(sim, gear);
            box.Replace(GearTable.FlatRoad);
            box.Replace(sim);
            Assert.Equal(gear, box.Gear);
        }
        // a shift in FLAT is what counts when going back
        var b = new GearBox(sim, 24);
        b.Replace(GearTable.FlatRoad);
        Assert.Equal(11, b.Gear);
        for (int i = 0; i < 6; i++) b.Up();
        b.Replace(sim);
        Assert.Equal(GearTable.Nearest(sim, GearTable.FlatRoad[16]), b.Gear);
        Assert.True(b.Uses(sim));
        Assert.False(b.Uses(GearTable.FlatRoad));
    }

    [Fact]
    public void TheFlatDescriptionSaysWhichGearsRideAndHowHardTheTopIs()
    {
        string flat = GearInfo.DescribeFlat(GearTable.FlatRoad, 75, Cfg);
        Assert.StartsWith("30 gears 1.60–5.00, steps of 4 %.", flat);
        Assert.Contains("gears 4–19 for 60–300 W", flat);
        Assert.Contains("W in gear 30", flat);
        string fine = GearInfo.DescribeFlat(GearTable.For(GearPreset.Fine, 0, 0, 0), 75, Cfg);
        Assert.Contains("gears 20–29 for 60–300 W", fine);
    }
}
