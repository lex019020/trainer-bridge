using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ble;

/// <summary>Bike power meter over the standard Cycling Power service (read-only, shared access).</summary>
sealed class PowerMeterClient : BleLink, IPowerMeterDevice
{
    readonly CrankCadence _cadence = new();
    readonly PowerAverage _average = new(), _left = new();
    bool _balanceTold;
    GattDeviceService? _svc;
    GattCharacteristic? _measurement;

    public PowerMeterClient(string address, string label = "meter") : base(label, address, waitForAdvertisement: true) { }

    /// <summary>False: the meter is let go (<see cref="ICadenceDevice.ConnectWhen"/>); the test commands always hold it.</summary>
    public Func<bool> ConnectWhen { get; set; } = () => true;
    protected override bool Wanted => ConnectWhen();

    public event Action<int, double?>? Data;
    public int? LastPowerW { get; private set; }
    public double? LastCadence => _cadence.Rpm;
    public DateTime LastDataUtc { get; private set; }
    public int? AveragePowerW(double seconds) => _average.Over(seconds, DateTime.UtcNow);
    public int? AverageLeftW(double seconds) => _left.Over(seconds, DateTime.UtcNow);

    /// <summary>True while the meter delivered data in the last few seconds.</summary>
    public bool IsFresh => IsReady && (DateTime.UtcNow - LastDataUtc).TotalSeconds < 4;

    protected override async Task<bool> SetupAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        _svc = await BleUtil.GetServiceAsync(dev, Uuids.CyclingPowerService, ct);
        if (_svc is null) return false;
        var ch = await BleUtil.GetCharacteristicsAsync(_svc, ct);
        if (!ch.TryGetValue(Uuids.CyclingPowerMeasurement, out _measurement)) { Log.Warn($"{Label}: no power measurement"); return false; }
        _measurement.ValueChanged += OnMeasurement;
        return await BleUtil.SubscribeAsync(_measurement, ct);
    }

    protected override Task TeardownAsync(bool final)
    {
        if (_measurement is not null) _measurement.ValueChanged -= OnMeasurement;
        _measurement = null;
        _cadence.Reset();   // the counters after a reconnect are not compared with these
        _average.Clear();
        _left.Clear();
        _svc?.Dispose(); _svc = null;
        return Task.CompletedTask;
    }

    void OnMeasurement(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word
        try
        {
            if (CyclingPowerMeasurement.Parse(e.CharacteristicValue.ToArray()) is not { } m) return;
            if (m.CrankRevs is { } r && m.CrankEventTime is { } t) _cadence.Feed(r, t, DateTime.UtcNow);
            var now = DateTime.UtcNow;
            LastPowerW = m.PowerW;
            _average.Add(m.PowerW, now);
            if (m.LeftW is { } left) _left.Add((int)Math.Round(left), now);
            if (!_balanceTold && m.BalancePercent is { } share && m.PowerW > 0)
            {
                _balanceTold = true;
                Log.Info($"{Label}: sends the legs' balance: {share:0.0} % ({(m.BalanceIsLeft ? "the left pedal's" : "it does not say whose: taken as the left pedal's")})");
            }
            LastDataUtc = now;
            Data?.Invoke(m.PowerW, _cadence.Rpm);
        }
        catch (Exception ex) { Log.Warn($"{Label}: measurement: {ex.Message}"); }
    }
}
