using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Tests;

public class CadenceChoiceTests
{
    const string Crank = "AA:BB:CC:00:00:01", Sensor = "AA:BB:CC:00:00:02";

    static Dictionary<string, object?> Choose(BridgeConfig cfg, string cadence, bool meter) =>
        CadenceChoice.PowerFor(cfg, cadence, meter).ToDictionary(kv => kv.Key, kv => kv.Value);

    [Fact]
    public void APowerMeterForTheCadenceSendsItsPowerThroughTheBridge()
    {
        var v = Choose(new BridgeConfig(), Crank, meter: true);
        Assert.Equal(Crank, v["PowerMeterAddress"]);
        Assert.Equal(PowerSource.Auto, v["PowerSource"]);
    }

    [Fact]
    public void ThePowerMeterOnlyAlreadyStays()
    {
        var v = Choose(new BridgeConfig { PowerSource = PowerSource.Meter }, Crank, meter: true);
        Assert.Equal(Crank, v["PowerMeterAddress"]);
        Assert.False(v.ContainsKey("PowerSource"));
    }

    [Fact]
    public void TheSavedPowerMeterAsleepDuringTheScanStillCounts()
    {
        var v = Choose(new BridgeConfig { PowerMeterAddress = Crank }, Crank.ToLowerInvariant(), meter: false);
        Assert.Equal(PowerSource.Auto, v["PowerSource"]);
    }

    [Fact]
    public void ACadenceSensorChangesNothing() =>
        Assert.Empty(Choose(new BridgeConfig(), Sensor, meter: false));

    [Fact]
    public void TheTrainersCadenceAgainGivesThePowerMeterBackToMyWhoosh()
    {
        var cfg = new BridgeConfig { PowerMeterAddress = Crank, CadenceAddress = Crank, PowerSource = PowerSource.Auto };
        Assert.Equal(PowerSource.Trainer, Choose(cfg, "", meter: false)["PowerSource"]);
        // the same one kept: nothing changes
        Assert.False(Choose(cfg, Crank, meter: true).ContainsKey("PowerSource"));
    }

    [Fact]
    public void PowerThroughTheBridgeChosenOnItsOwnStays()
    {
        // the power meter's power by PowerSource alone, the cadence the trainer's: still so
        var cfg = new BridgeConfig { PowerMeterAddress = Crank, PowerSource = PowerSource.Auto };
        Assert.Empty(Choose(cfg, "", meter: false));
        Assert.Empty(Choose(cfg, Sensor, meter: false));
    }
}
