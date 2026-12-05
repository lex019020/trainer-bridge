using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class ConfigTests
{
    [Fact]
    public void HandEditedValuesThatWouldThrowAreBroughtBackInRange()
    {
        var cfg = new BridgeConfig
        {
            ErgIntensityMin = 150, ErgIntensityMax = 50,     // Math.Clamp(min > max) threw at start
            MaxPowerRateWps = -5,                             // ... and on every tick
            MenuHoldMs = -1,                                  // Task.Delay(-1) waits for ever
            TrainerGearRatio = 0, TrainerSimMassKg = 0,       // divisions by zero
            DirConPort = 70000, ControlPort = 0,
            ClickKeepAliveSeconds = 600,                      // the puck sleeps first
            ClickJunction = null!, ClickKeys = null!,         // "null" in config.json
            GearRatios = [3.0, 0, 1.5, 1.5, -2, 2.2],
        };
        cfg.Validate();
        Assert.True(cfg.ErgIntensityMin <= 100 && 100 <= cfg.ErgIntensityMax);
        Assert.True(cfg.MaxPowerRateWps > 0);
        Assert.True(cfg.MenuHoldMs > 0);
        Assert.True(cfg.TrainerGearRatio > 0 && cfg.TrainerSimMassKg > 0);
        Assert.InRange(cfg.DirConPort, 0, 65535);
        Assert.InRange(cfg.ControlPort, 1, 65535);
        Assert.InRange(cfg.ClickKeepAliveSeconds, 15, 60);
        Assert.Equal("Left", cfg.ClickJunction["Z"]);
        Assert.NotNull(cfg.ClickKeys);
        Assert.Equal([1.5, 2.2, 3.0], cfg.GearRatios);     // in order, once each, none zero or less
    }

    [Fact]
    public void TheDefaultsPassUnchanged()
    {
        var cfg = new BridgeConfig();
        cfg.Validate();
        var fresh = new BridgeConfig();
        Assert.Equal(fresh.ErgIntensityMin, cfg.ErgIntensityMin);
        Assert.Equal(fresh.ErgIntensityMax, cfg.ErgIntensityMax);
        Assert.Equal(fresh.MaxPowerRateWps, cfg.MaxPowerRateWps);
        Assert.Equal(fresh.MenuHoldMs, cfg.MenuHoldMs);
        Assert.Equal(fresh.TrainerGearRatio, cfg.TrainerGearRatio);
        Assert.Equal(fresh.ClickKeepAliveSeconds, cfg.ClickKeepAliveSeconds);
        Assert.Equal(fresh.DirConPort, cfg.DirConPort);
        Assert.Equal(fresh.ControlPort, cfg.ControlPort);
        Assert.Equal(GearTable.Default, cfg.GearRatios);
    }
}
