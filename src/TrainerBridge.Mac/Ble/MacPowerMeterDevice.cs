using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Ble;

/// <summary>Bike Cycling Power meter (service 0x1818, measurement 0x2A63) over CoreBluetooth.</summary>
sealed class MacPowerMeterDevice : IPowerMeterDevice, IMacBleConsumer
{
    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly CrankCadence _cadence = new();
    readonly PowerAverage _average = new();

    volatile bool _ready;
    volatile bool _disposed;

    public MacPowerMeterDevice(MacBleCentral ble, string address)
    {
        _ble = ble;
        PeripheralId = BleUuid.ParsePeripheralId(address);
        _delegate = new PeripheralDelegate(this);
    }

    public string Label => "meter";
    public Guid? PeripheralId { get; }
    public bool Wanted => !_disposed && PeripheralId is not null;

    public bool IsReady => _ready;
    public event Action<bool>? ReadyChanged;

    public int? LastPowerW { get; private set; }
    public double? LastCadence => _cadence.Rpm;
    public DateTime LastDataUtc { get; private set; }
    public bool IsFresh => _ready && (DateTime.UtcNow - LastDataUtc).TotalSeconds < 4;
    public int? AveragePowerW(double seconds) => _average.Over(seconds, DateTime.UtcNow);

    public async Task RunAsync(CancellationToken ct)
    {
        if (PeripheralId is null)
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return;
        }
        _ble.Register(this);
        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) { }
        finally { _ble.Unregister(this); }
    }

    public void OnConnected(CBPeripheral peripheral)
    {
        Log.Info($"meter: connected ({peripheral.Name ?? PeripheralId.ToString()})");
        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([BleUuid.ToCbuuid(Uuids.CyclingPowerService)]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnBluetoothUnavailable() => ResetLink();

    void ResetLink()
    {
        _cadence.Reset();
        _average.Clear();
        SetReady(false);
    }

    void SetReady(bool value)
    {
        if (_ready == value) return;
        _ready = value;
        try { ReadyChanged?.Invoke(value); } catch { }
    }

    void OnDiscoveredService(CBPeripheral peripheral, NSError? error)
    {
        if (error is not null || peripheral.Services is null) return;
        foreach (var s in peripheral.Services)
            if (BleUuid.ToGuid(s.UUID) == Uuids.CyclingPowerService)
                peripheral.DiscoverCharacteristics([BleUuid.ToCbuuid(Uuids.CyclingPowerMeasurement)], s);
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (error is not null || service.Characteristics is null) return;
        foreach (var c in service.Characteristics)
        {
            if (BleUuid.ToGuid(c.UUID) == Uuids.CyclingPowerMeasurement)
            {
                peripheral.SetNotifyValue(true, c);
                SetReady(true);
            }
        }
    }

    void OnUpdatedValue(CBCharacteristic characteristic, NSError? error)
    {
        if (error is not null || BleUuid.ToGuid(characteristic.UUID) != Uuids.CyclingPowerMeasurement) return;
        var b = BleUuid.ToBytes(characteristic.Value);
        if (CyclingPowerMeasurement.Parse(b) is not { } m) return;
        var now = DateTime.UtcNow;
        if (m.CrankRevs is { } r && m.CrankEventTime is { } t) _cadence.Feed(r, t, now);
        LastPowerW = m.PowerW;
        _average.Add(m.PowerW, now);
        LastDataUtc = now;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _ble.Unregister(this);
        ResetLink();
        return ValueTask.CompletedTask;
    }

    sealed class PeripheralDelegate(MacPowerMeterDevice owner) : CBPeripheralDelegate
    {
        public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnDiscoveredService(peripheral, error); } catch (Exception ex) { Log.Warn($"meter: {ex.Message}"); }
        }
        public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
        {
            try { owner.OnDiscoveredCharacteristics(peripheral, service, error); } catch (Exception ex) { Log.Warn($"meter: {ex.Message}"); }
        }
        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(characteristic, error); } catch (Exception ex) { Log.Warn($"meter: {ex.Message}"); }
        }
    }
}
