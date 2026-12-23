using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class ProtocolTests
{
    [Fact]
    public void IndoorBikeDataRoundTrip()
    {
        var d = new IndoorBikeData(31.25, 88.5, 215, null);
        var parsed = IndoorBikeData.Parse(d.Encode())!;
        Assert.Equal(31.25, parsed.SpeedKmh);
        Assert.Equal(88.5, parsed.CadenceRpm);
        Assert.Equal(215, parsed.PowerW);
    }

    [Fact]
    public void ParsesTrainerBikeDataWithResistance()
    {
        // flags 0x0064: speed, cadence, resistance, power
        byte[] b = [0x64, 0x00, 0xC4, 0x09, 0xA0, 0x00, 0x05, 0x00, 0xC8, 0x00];
        var d = IndoorBikeData.Parse(b)!;
        Assert.Equal(25.0, d.SpeedKmh);
        Assert.Equal(80.0, d.CadenceRpm);
        Assert.Equal(200, d.PowerW);
    }

    [Fact]
    public void SimulationEncodingMatchesTheProbe()
    {
        // ftmsprobe sent 11 00 00 00 00 28 33 for a flat simulation
        Assert.Equal(new byte[] { 0x11, 0, 0, 0, 0, 40, 51 }, SimParams.Flat.Encode());
        var s = SimParams.Parse(new byte[] { 0x00, 0x00, 0x2C, 0x01, 0x28, 0x33 });
        Assert.Equal(3.0, s.GradePercent);
        Assert.Equal(0.004, s.Crr, 6);
        Assert.Equal(0.51, s.CwKgPerM, 6);
        var neg = SimParams.Parse(new byte[] { 0x00, 0x00, 0x38, 0xFF, 0x28, 0x33 });
        Assert.Equal(-2.0, neg.GradePercent);
    }

    [Fact]
    public void ControlPointBuilders()
    {
        Assert.Equal(new byte[] { 0x05, 0xFA, 0x00 }, Ftms.SetTargetPower(250));
        Assert.Equal(new byte[] { 0x80, 0x05, 0x01 }, Ftms.Response(0x05, FtmsResult.Success));
        Assert.Equal("SetTargetPower 250 W", Ftms.Describe(Ftms.SetTargetPower(250)));
    }

    [Fact]
    public void ClickButtonFrames()
    {
        // all released
        Assert.Equal(ClickButtons.None, ZwiftClick.Pressed(ZwiftClick.ButtonMap([0x23, 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F])!.Value));
        // B (bit 0x20 cleared)
        Assert.Equal(ClickButtons.B, ZwiftClick.Pressed(ZwiftClick.ButtonMap([0x23, 0x08, 0xDF, 0xFF, 0xFF, 0xFF, 0x0F])!.Value));
        // "+" with either published bit (0x1000 or 0x2000)
        Assert.Equal(ClickButtons.Plus, ZwiftClick.Pressed(ZwiftClick.ButtonMap([0x23, 0x08, 0xFF, 0xDF, 0xFF, 0xFF, 0x0F])!.Value));
        Assert.Equal(ClickButtons.Plus, ZwiftClick.Pressed(ZwiftClick.ButtonMap([0x23, 0x08, 0xFF, 0xBF, 0xFF, 0xFF, 0x0F])!.Value));
        // other opcodes are not button frames
        Assert.Null(ZwiftClick.ButtonMap([0x19, 0x10, 0x50]));
        Assert.Equal(80, ZwiftClick.Battery([0x19, 0x10, 0x50]));
        Assert.True(ZwiftClick.IsHandshakeReply([0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x03]));
    }

    [Fact]
    public void ClickEdgesFireOncePerPress()
    {
        var e = new ClickEdgeDetector();
        Assert.Equal(ClickButtons.Plus, e.Feed(ClickButtons.Plus));
        Assert.Equal(ClickButtons.None, e.Feed(ClickButtons.Plus)); // repeated frame while held
        Assert.Equal(ClickButtons.None, e.Feed(ClickButtons.None));
        Assert.Equal(ClickButtons.Plus, e.Feed(ClickButtons.Plus));
        Assert.Equal(ClickButtons.B, e.Feed(ClickButtons.Plus | ClickButtons.B));
        Assert.Equal(ClickButtons.None, e.Feed(ClickButtons.B));
        Assert.Equal(ClickButtons.Plus, e.Released);
        Assert.Equal(ClickButtons.B, e.Reset());
    }

    [Fact]
    public void CyclingPowerAndCadence()
    {
        var b = CyclingPowerMeasurement.Encode(230, 100, 2048);
        var m = CyclingPowerMeasurement.Parse(b)!.Value;
        Assert.Equal(230, m.PowerW);
        Assert.Equal((ushort)100, m.CrankRevs);
        var c = new CrankCadence();
        var t0 = DateTime.UtcNow;
        c.Feed(100, 0, t0);
        c.Feed(101, 683, t0.AddSeconds(0.67)); // one revolution in 0.667 s = 90 rpm
        Assert.InRange(c.Rpm!.Value, 89, 91);
    }

    [Fact]
    public void ADualSidedMetersBalance()
    {
        // flags 0x23: balance, its reference is the left pedal, crank data; 200 W, 47 % (in half percents), 100 revs at 2048
        var m = CyclingPowerMeasurement.Parse([0x23, 0x00, 200, 0, 94, 100, 0, 0x00, 0x08])!.Value;
        Assert.Equal((200, 47.0, true), (m.PowerW, m.BalancePercent!.Value, m.BalanceIsLeft));
        Assert.Equal(94.0, m.LeftW!.Value, 3);
        Assert.Equal(((ushort)100, (ushort)2048), (m.CrankRevs!.Value, m.CrankEventTime!.Value));
        // the meter does not say whose share it is
        Assert.False(CyclingPowerMeasurement.Parse([0x01, 0x00, 200, 0, 94])!.Value.BalanceIsLeft);
        // a single-sided one sends none
        Assert.Null(CyclingPowerMeasurement.Parse([0x20, 0x00, 200, 0, 100, 0, 0x00, 0x08])!.Value.LeftW);
    }

    [Fact]
    public void ACadenceSensorsCrankTurns()
    {
        // crank data only: flags 0x02, 16-bit revolutions, 16-bit event time (1/1024 s)
        Assert.Equal(new CscMeasurement(100, 2048), CscMeasurement.Parse([0x02, 100, 0, 0x00, 0x08]));
        // wheel data first (32-bit revolutions, 16-bit time), then the crank's
        Assert.Equal(new CscMeasurement(0x0201, 0x0403), CscMeasurement.Parse([0x03, 9, 9, 9, 9, 9, 9, 0x01, 0x02, 0x03, 0x04]));
        Assert.Equal(new CscMeasurement(null, null), CscMeasurement.Parse([0x01, 9, 9, 9, 9, 9, 9]));   // a speed sensor
        Assert.Null(CscMeasurement.Parse([]));
    }

    /// <summary>A power meter or cadence sensor on the bike, as the engine sees it.</summary>
    sealed class FakeCadence(bool ready, double? rpm, bool fresh) : TrainerBridge.Core.Platform.ICadenceDevice
    {
        public bool IsReady => ready;
        public double? LastCadence => rpm;
        public bool IsFresh => fresh;
        public Func<bool> ConnectWhen { get; set; } = () => true;
        public event Action<bool>? ReadyChanged { add { } remove { } }
        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void TheBikesCadenceDeviceIsUsedWhileItCounts()
    {
        Assert.Null(BridgeEngine.DeviceCadence(null));                                  // none: the trainer's
        Assert.Null(BridgeEngine.DeviceCadence(new FakeCadence(false, 90, false)));     // not connected: the trainer's
        Assert.Null(BridgeEngine.DeviceCadence(new FakeCadence(true, null, true)));     // no crank turns from it yet
        Assert.Equal(88, BridgeEngine.DeviceCadence(new FakeCadence(true, 88, true)));
        Assert.Equal(0, BridgeEngine.DeviceCadence(new FakeCadence(true, 88, false)));  // quiet: the cranks stopped
    }

    [Fact]
    public void ACadenceAfterAGapOrACounterThatJumpedIsNoSpike()
    {
        var c = new CrankCadence();
        var t0 = DateTime.UtcNow;
        c.Feed(100, 0, t0);
        c.Feed(101, 683, t0.AddSeconds(0.67));
        // the meter was away 70 s while the rider pedalled at 90 rpm: 105 turns in what the 16-bit time calls 6 s
        c.Feed(206, unchecked((ushort)(683 + 70 * 1024)), t0.AddSeconds(70.67));
        Assert.Equal(0, c.Rpm);                                // not about 1000 rpm
        c.Feed(207, unchecked((ushort)(683 + 70 * 1024 + 683)), t0.AddSeconds(71.34));
        Assert.InRange(c.Rpm!.Value, 89, 91);
        // the meter rebooted: its counters start again near 0
        c.Feed(3, 500, t0.AddSeconds(72));
        Assert.InRange(c.Rpm!.Value, 0, CrankCadence.MaxRpm);
        c.Reset();
        Assert.Null(c.Rpm);
    }

    [Fact]
    public async Task AGarbledClickFrameIsDroppedNotLoopedOn()
    {
        // field 2, length-delimited, with a length of 2^32 - 6: once moved the reader 6 bytes back, for ever
        byte[] back = [0x12, 0xFA, 0xFF, 0xFF, 0xFF, 0x0F];
        Assert.Null(await Task.Run(() => Protobuf.Varint(back, 1)).WaitAsync(TimeSpan.FromSeconds(10)));   // times out if it loops
        // a ten-byte length: negative as a long, which once passed the bounds check
        byte[] huge = [0x12, 0xF6, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01];
        Assert.Null(Protobuf.Bytes(huge, 2));
        Assert.Null(Protobuf.Varint(huge, 1));
        Assert.Null(ZwiftClick.ButtonMap([ZwiftClick.OpControllerNotification, 0x12, 0xF0, 0xFF, 0xFF, 0xFF, 0x0F]));
        Assert.Null(Protobuf.Varint([0x09, 0x01], 2));         // a 64-bit field cut short
        Assert.Null(Protobuf.Varint([0x0D, 0x01, 0x02], 2));   // a 32-bit field cut short
    }

    [Fact]
    public void CrankSynthCountsRevolutions()
    {
        var s = new CrankSynth();
        for (int i = 0; i < 40; i++) s.Advance(90, 0.25); // 10 s at 90 rpm
        Assert.Equal(15, s.Revs);
        Assert.InRange(s.EventTime1024 / 1024.0, 9.3, 10.0);
    }
}

public class StateTests
{
    [Fact]
    public void StateRoundTripAndFreshness()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tb-state-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(BridgeState.Load(path));
            new BridgeState { Gear = 17, ErgIntensity = 90 }.Save(path);
            var s = BridgeState.Load(path)!;
            Assert.Equal(17, s.Gear);
            Assert.Equal(90, s.ErgIntensity);
            Assert.True(s.IsFresh(TimeSpan.FromMinutes(1)));
            s.SavedUtc = DateTime.UtcNow.AddHours(-3);
            Assert.False(s.IsFresh(TimeSpan.FromHours(2)));
        }
        finally { File.Delete(path); }
    }
}
