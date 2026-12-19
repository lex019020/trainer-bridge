using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Ble;

/// <summary>Crank cadence from a Cycling Power meter (0x1818) or CSC sensor (0x1816) over CoreBluetooth.</summary>
sealed class MacCadenceDevice : ICadenceDevice, IMacBleConsumer
{
    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly CrankCadence _cadence = new();

    volatile bool _ready;
    volatile bool _disposed;
    bool _subscribed;

    public MacCadenceDevice(MacBleCentral ble, string address)
    {
        _ble = ble;
        PeripheralId = BleUuid.ParsePeripheralId(address);
        _delegate = new PeripheralDelegate(this);
    }

    public string Label => "cadence";
    public Guid? PeripheralId { get; }
    public bool Wanted => !_disposed && PeripheralId is not null;

    public bool IsReady => _ready;
    public event Action<bool>? ReadyChanged;

    public double? LastCadence => _cadence.Rpm;
    public DateTime LastDataUtc { get; private set; }
    public bool IsFresh => _ready && (DateTime.UtcNow - LastDataUtc).TotalSeconds < 4;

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
        Log.Info($"cadence: connected ({peripheral.Name ?? PeripheralId.ToString()})");
        _subscribed = false;
        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([
            BleUuid.ToCbuuid(Uuids.CyclingPowerService),
            BleUuid.ToCbuuid(Uuids.CscService),
        ]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnBluetoothUnavailable() => ResetLink();

    void ResetLink()
    {
        _subscribed = false;
        _cadence.Reset();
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
        CBService? power = null, csc = null;
        foreach (var s in peripheral.Services)
        {
            var g = BleUuid.ToGuid(s.UUID);
            if (g == Uuids.CyclingPowerService) power = s;
            else if (g == Uuids.CscService) csc = s;
        }
        if (power is not null)
            peripheral.DiscoverCharacteristics([BleUuid.ToCbuuid(Uuids.CyclingPowerMeasurement)], power);
        else if (csc is not null)
            peripheral.DiscoverCharacteristics([BleUuid.ToCbuuid(Uuids.CscMeasurement)], csc);
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (error is not null || service.Characteristics is null || _subscribed) return;
        foreach (var c in service.Characteristics)
        {
            var g = BleUuid.ToGuid(c.UUID);
            if (g == Uuids.CyclingPowerMeasurement || g == Uuids.CscMeasurement)
            {
                _subscribed = true;
                peripheral.SetNotifyValue(true, c);
                SetReady(true);
                break;
            }
        }
    }

    void OnUpdatedValue(CBCharacteristic characteristic, NSError? error)
    {
        if (error is not null) return;
        var b = BleUuid.ToBytes(characteristic.Value);
        var g = BleUuid.ToGuid(characteristic.UUID);
        ushort? revs = null, time = null;
        if (g == Uuids.CyclingPowerMeasurement && CyclingPowerMeasurement.Parse(b) is { } p)
            (revs, time) = (p.CrankRevs, p.CrankEventTime);
        else if (g == Uuids.CscMeasurement && CscMeasurement.Parse(b) is { } c)
            (revs, time) = (c.CrankRevs, c.CrankEventTime);

        if (revs is { } r && time is { } t) _cadence.Feed(r, t, DateTime.UtcNow);
        LastDataUtc = DateTime.UtcNow;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _ble.Unregister(this);
        ResetLink();
        return ValueTask.CompletedTask;
    }

    sealed class PeripheralDelegate(MacCadenceDevice owner) : CBPeripheralDelegate
    {
        public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnDiscoveredService(peripheral, error); } catch (Exception ex) { Log.Warn($"cadence: {ex.Message}"); }
        }
        public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
        {
            try { owner.OnDiscoveredCharacteristics(peripheral, service, error); } catch (Exception ex) { Log.Warn($"cadence: {ex.Message}"); }
        }
        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(characteristic, error); } catch (Exception ex) { Log.Warn($"cadence: {ex.Message}"); }
        }
    }
}
