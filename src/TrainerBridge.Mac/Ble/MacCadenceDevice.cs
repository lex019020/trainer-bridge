using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Ble;

/// <summary>Crank cadence from a Cycling Power meter (0x1818) or CSC sensor (0x1816) over CoreBluetooth.</summary>
sealed class MacCadenceDevice : ICadenceDevice, IMacBleConsumer
{
    static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(1);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(8);

    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly SerialEventDispatcher _events = new();
    readonly CrankCadence _cadence = new();

    CBPeripheral? _peripheral;
    TimeSpan _setupBackoff = MinBackoff;
    DateTime _setupStartedUtc = DateTime.UtcNow;

    volatile bool _ready;
    volatile bool _settingUp;
    volatile bool _disposed;
    /// <summary><see cref="ConnectWhen"/> as the loop saw it last: each change of it is acted on once.</summary>
    volatile bool _wanted = true;
    bool _subscribing;

    public MacCadenceDevice(MacBleCentral ble, string address)
    {
        _ble = ble;
        PeripheralId = BleUuid.ParsePeripheralId(address);
        _delegate = new PeripheralDelegate(this);
    }

    public string Label => "cadence";
    public Guid? PeripheralId { get; }
    public bool Wanted => !_disposed && PeripheralId is not null && _wanted;
    public Func<bool> ConnectWhen { get; set; } = () => true;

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
        _wanted = ConnectWhen();
        if (!_wanted) Log.Info($"{Label}: not needed now, left alone (it can sleep)");
        _ble.Register(this);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                if (ConnectWhen() is var wanted && wanted != _wanted)
                {
                    _wanted = wanted;
                    Log.Info(wanted ? $"{Label}: needed again" : $"{Label}: not needed now, left alone (it can sleep)");
                    if (wanted) _ble.EnsureConnected(this);
                    else
                    {
                        _ble.Dispatch(ResetLink);
                        _ble.Disconnect(this);
                    }
                }
                if (_settingUp && !_ready && DateTime.UtcNow - _setupStartedUtc > SetupTimeout)
                {
                    _ble.Dispatch(() =>
                    {
                        if (_settingUp && !_ready && !_disposed)
                            FailSetup($"GATT setup timed out after {SetupTimeout.TotalSeconds:0} s");
                    });
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { _ble.Unregister(this); }
    }

    public void OnConnected(CBPeripheral peripheral)
    {
        if (_disposed) return;
        Log.Info($"cadence: connected ({peripheral.Name ?? PeripheralId.ToString()})");
        _peripheral = peripheral;
        _subscribing = false;
        _setupStartedUtc = DateTime.UtcNow;
        _settingUp = true;
        SetReady(false);
        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([
            BleUuid.ToCbuuid(Uuids.CyclingPowerService),
            BleUuid.ToCbuuid(Uuids.CscService),
        ]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error) => ResetLink();
    public void OnBluetoothUnavailable() => ResetLink();

    void FailSetup(string reason)
    {
        if (_disposed) return;
        var delay = _setupBackoff;
        _setupBackoff = TimeSpan.FromSeconds(Math.Min(_setupBackoff.TotalSeconds * 2, MaxBackoff.TotalSeconds));
        Log.Warn($"cadence: {reason}; reconnecting in {delay.TotalSeconds:0} s");
        ResetLink();
        _ble.ForceReconnect(this, delay);
    }

    void ResetLink()
    {
        _settingUp = false;
        _subscribing = false;
        _cadence.Reset();
        SetReady(false);
    }

    void SetReady(bool value)
    {
        if (_ready == value) return;
        _ready = value;
        var handler = ReadyChanged;
        if (handler is not null)
            _events.Post(() =>
            {
                try { handler(value); }
                catch (Exception ex) { Log.Warn($"cadence: ReadyChanged: {ex.Message}"); }
            });
    }

    void OnDiscoveredService(CBPeripheral peripheral, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (error is not null || peripheral.Services is null)
        {
            FailSetup($"discover services failed ({error?.LocalizedDescription ?? "none"})");
            return;
        }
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
        else
            FailSetup("Cycling Power (0x1818) or CSC (0x1816) service not found");
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (error is not null || service.Characteristics is null)
        {
            FailSetup($"discover characteristics failed ({error?.LocalizedDescription ?? "none"})");
            return;
        }
        if (_subscribing) return;
        foreach (var c in service.Characteristics)
        {
            var g = BleUuid.ToGuid(c.UUID);
            if (g == Uuids.CyclingPowerMeasurement || g == Uuids.CscMeasurement)
            {
                _subscribing = true;
                peripheral.SetNotifyValue(true, c);
                return;
            }
        }
        FailSetup("Cycling Power or CSC measurement characteristic missing");
    }

    void OnUpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        var g = BleUuid.ToGuid(characteristic.UUID);
        if (g != Uuids.CyclingPowerMeasurement && g != Uuids.CscMeasurement) return;
        if (error is not null || !characteristic.IsNotifying)
        {
            FailSetup($"notify failed on {BleUuid.Short(characteristic.UUID)}: {error?.LocalizedDescription ?? "not active"}");
            return;
        }
        _settingUp = false;
        _setupBackoff = MinBackoff;
        SetReady(true);
    }

    void OnUpdatedValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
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
        _ble.Dispatch(() =>
        {
            if (_peripheral is { } p) p.WeakDelegate = null;
            _peripheral = null;
        });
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
        public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedNotificationState(peripheral, characteristic, error); } catch (Exception ex) { Log.Warn($"cadence: {ex.Message}"); }
        }
        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(peripheral, characteristic, error); } catch (Exception ex) { Log.Warn($"cadence: {ex.Message}"); }
        }
    }
}
