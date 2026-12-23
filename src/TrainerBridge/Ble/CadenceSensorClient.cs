using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ble;

/// <summary>
/// The crank's turns from a device on the bike (<see cref="BridgeConfig.CadenceAddress"/>): a power meter's Cycling
/// Power measurement, or a speed and cadence sensor's CSC measurement. Read-only and shared: MyWhoosh may be
/// connected to it too.
/// </summary>
sealed class CadenceSensorClient : BleLink, ICadenceDevice
{
    readonly CrankCadence _cadence = new();
    GattDeviceService? _svc;
    GattCharacteristic? _measurement;
    bool _power;

    public CadenceSensorClient(string address) : base("cadence", address, waitForAdvertisement: true) { }

    /// <summary>False: the device is let go (<see cref="ICadenceDevice.ConnectWhen"/>).</summary>
    public Func<bool> ConnectWhen { get; set; } = () => true;
    protected override bool Wanted => ConnectWhen();

    public double? LastCadence => _cadence.Rpm;
    public DateTime LastDataUtc { get; private set; }

    /// <summary>True while the device delivered data in the last few seconds.</summary>
    public bool IsFresh => IsReady && (DateTime.UtcNow - LastDataUtc).TotalSeconds < 4;

    protected override async Task<bool> SetupAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        // a power meter's own crank data first, else a cadence sensor's
        _power = true;
        _svc = await BleUtil.GetServiceAsync(dev, Uuids.CyclingPowerService, ct, rounds: 1);
        if (_svc is null)
        {
            _power = false;
            _svc = await BleUtil.GetServiceAsync(dev, Uuids.CscService, ct);
        }
        if (_svc is null) { Log.Warn("cadence: the device has neither Cycling Power nor Cycling Speed and Cadence"); return false; }
        var ch = await BleUtil.GetCharacteristicsAsync(_svc, ct);
        if (!ch.TryGetValue(_power ? Uuids.CyclingPowerMeasurement : Uuids.CscMeasurement, out _measurement))
        {
            Log.Warn("cadence: no measurement");
            return false;
        }
        _measurement.ValueChanged += OnMeasurement;
        Log.Info($"cadence: from the {(_power ? "power meter's" : "cadence sensor's")} crank turns");
        return await BleUtil.SubscribeAsync(_measurement, ct);
    }

    protected override Task TeardownAsync(bool final)
    {
        if (_measurement is not null) _measurement.ValueChanged -= OnMeasurement;
        _measurement = null;
        _cadence.Reset();   // the counters after a reconnect are not compared with these
        _svc?.Dispose(); _svc = null;
        return Task.CompletedTask;
    }

    void OnMeasurement(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word
        try
        {
            var data = e.CharacteristicValue.ToArray();
            ushort? revs, time;
            if (_power)
            {
                var p = CyclingPowerMeasurement.Parse(data);
                (revs, time) = (p?.CrankRevs, p?.CrankEventTime);
            }
            else
            {
                var c = CscMeasurement.Parse(data);
                (revs, time) = (c?.CrankRevs, c?.CrankEventTime);
            }
            if (revs is { } r && time is { } t) _cadence.Feed(r, t, DateTime.UtcNow);
            LastDataUtc = DateTime.UtcNow;
        }
        catch (Exception ex) { Log.Warn($"cadence: measurement: {ex.Message}"); }
    }
}
