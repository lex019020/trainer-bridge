using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Ble;

/// <summary>
/// FTMS smart trainer over CoreBluetooth: Indoor Bike Data (0x2AD2), Control Point (0x2AD9),
/// Fitness Machine Status (0x2ADA), with the same control loop and release semantics as Windows TrainerClient.
/// </summary>
sealed class MacTrainerDevice : ITrainerDevice, IMacBleConsumer
{
    static readonly TimeSpan ActivityTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(1);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(8);

    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly SerialEventDispatcher _events = new();
    readonly SemaphoreSlim _cpLock = new(1, 1);
    readonly SemaphoreSlim _wake = new(0);

    CBPeripheral? _peripheral;
    CBCharacteristic? _cp;
    CBCharacteristic? _bikeData;
    CBCharacteristic? _status;

    bool _bikeDataSubscribed;
    bool _cpSubscribed;
    bool _sharedNoteLogged;
    int _consecutiveWriteErrors;
    TimeSpan _setupBackoff = MinBackoff;

    TaskCompletionSource<FtmsResult?>? _pending;
    byte _pendingOp;

    volatile bool _ready;
    volatile bool _settingUp;
    volatile bool _hasControl;
    volatile bool _wanted = true;
    volatile bool _disposed;
    volatile TrainerCommand? _desired;
    TrainerCommand? _applied;

    DateTime _setupStartedUtc = DateTime.UtcNow;
    DateTime _lastActivityUtc = DateTime.UtcNow;
    DateTime _lastPowerLog;
    int _lastLoggedWatts = int.MinValue;

    public MacTrainerDevice(MacBleCentral ble, string address)
    {
        _ble = ble;
        PeripheralId = BleUuid.ParsePeripheralId(address);
        _delegate = new PeripheralDelegate(this);
    }

    public string Label => "trainer";
    public Guid? PeripheralId { get; }
    public bool Wanted => _wanted && !_disposed && PeripheralId is not null;

    public bool IsReady => _ready;
    public event Action<bool>? ReadyChanged;

    public IndoorBikeData? LastData { get; private set; }
    public DateTime LastDataUtc { get; private set; }
    public bool HasControl => _hasControl;
    public TrainerCommand? Desired => _desired;

    public async Task RunAsync(CancellationToken ct)
    {
        if (PeripheralId is null)
        {
            Log.Warn("trainer: no CoreBluetooth UUID in config.json (use Scan for Devices from the menu bar)");
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return;
        }

        _ble.Register(this);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                var now = DateTime.UtcNow;

                if (_settingUp && !_ready && now - _setupStartedUtc > SetupTimeout)
                {
                    _ble.Dispatch(() =>
                    {
                        if (_settingUp && !_ready && !_disposed)
                            FailSetup($"GATT setup timed out after {SetupTimeout.TotalSeconds:0} s");
                    });
                    continue;
                }

                // The trainer sends Indoor Bike Data ~4 Hz even at 0 rpm; >10 s of silence means a stalled link.
                if (_ready && now - _lastActivityUtc > ActivityTimeout)
                {
                    Log.Warn($"trainer: no data for {ActivityTimeout.TotalSeconds:0} s — reconnecting");
                    _lastActivityUtc = now;
                    _ble.ForceReconnect(this);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _wanted = false;
            _ble.Unregister(this);
        }
    }

    public void SetDesired(TrainerCommand? command)
    {
        if (command == _desired) return;
        _desired = command;
        SignalWake();
    }

    void SignalWake()
    {
        if (_disposed) return;
        try { _wake.Release(); }
        catch (ObjectDisposedException) { }
    }

    public async Task CommandLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            while (_wake.CurrentCount > 0) _wake.Wait(0);
            if (!_ready) continue;
            try
            {
                var cmd = _desired;
                if (cmd is null)
                {
                    if (_hasControl) await ReleaseAsync();
                    continue;
                }
                if (!_hasControl)
                {
                    _applied = null;
                    if (!await TakeControlAsync(ct)) { await Task.Delay(2000, ct); SignalWake(); continue; }
                }
                if (cmd == _applied) continue;
                var r = await SendAsync(cmd.Encode(), ct);
                if (r == FtmsResult.ControlNotPermitted)
                {
                    Log.Warn("trainer: control not permitted (another app such as MyWhoosh connected directly over Bluetooth?), requesting again");
                    if (await TakeControlAsync(ct)) r = await SendAsync(cmd.Encode(), ct);
                }
                LogCommand(cmd, r);
                if (r is FtmsResult.Success or FtmsResult.OpCodeNotSupported or FtmsResult.InvalidParameter)
                    _applied = cmd;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Log.Error("trainer: command failed", ex); }
        }
    }

    async Task<bool> TakeControlAsync(CancellationToken ct)
    {
        var r = await SendAsync(Ftms.RequestControl(), ct);
        Log.Info($"trainer: request control -> {r?.ToString() ?? "no response"}");
        if (r != FtmsResult.Success) return false;
        var s = await SendAsync(Ftms.Start(), ct);
        Log.Info($"trainer: start -> {s?.ToString() ?? "no response"}");
        _hasControl = true;
        return true;
    }

    public async Task<FtmsResult?> SendAsync(byte[] command, CancellationToken ct)
    {
        if (_disposed) return null;
        await _cpLock.WaitAsync(ct);
        try
        {
            var p = _peripheral;
            var cp = _cp;
            if (_disposed || p is null || cp is null || !_ready) return null;

            var tcs = new TaskCompletionSource<FtmsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingOp = command[0];
            _pending = tcs;

            var writeType = cp.Properties.HasFlag(CBCharacteristicProperties.Write)
                ? CBCharacteristicWriteType.WithResponse
                : CBCharacteristicWriteType.WithoutResponse;

            _ble.Dispatch(() =>
            {
                if (!_disposed && _peripheral == p && _cp == cp && _ready)
                    p.WriteValue(NSData.FromArray(command), cp, writeType);
                else
                    tcs.TrySetResult(null);
            });

            try { return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), ct); }
            catch (TimeoutException) { Log.Warn($"trainer: no response to [{Log.Hex(command)}]"); return null; }
        }
        finally
        {
            _pending = null;
            _cpLock.Release();
        }
    }

    public async Task ReleaseAsync()
    {
        if (_disposed || !_ready || !_hasControl) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            var r = await SendAsync(Ftms.Reset(), cts.Token);
            Log.Info($"trainer: reset (release control) -> {r?.ToString() ?? "no response"}");
            _hasControl = false;
        }
        catch (Exception ex) { Log.Warn($"trainer: release: {ex.Message}"); }
    }

    void LogCommand(TrainerCommand cmd, FtmsResult? r)
    {
        if (cmd is TrainerCommand.Power p && r == FtmsResult.Success)
        {
            if (Math.Abs(p.Watts - _lastLoggedWatts) < 10 && DateTime.UtcNow - _lastPowerLog < TimeSpan.FromSeconds(10)) return;
            _lastLoggedWatts = p.Watts;
            _lastPowerLog = DateTime.UtcNow;
        }
        else _lastLoggedWatts = int.MinValue;
        Log.Info($"trainer <- {Ftms.Describe(cmd.Encode())}: {r?.ToString() ?? "no response"}");
    }

    // ------------------------------------------------------------------ IMacBleConsumer (on BLE queue)

    public void OnConnected(CBPeripheral peripheral)
    {
        if (_disposed) return;
        Log.Info($"trainer: connected ({peripheral.Name ?? PeripheralId.ToString()})");
        _peripheral = peripheral;
        _cp = null;
        _bikeData = null;
        _status = null;
        _bikeDataSubscribed = false;
        _cpSubscribed = false;
        _consecutiveWriteErrors = 0;
        _hasControl = false;
        _applied = null;
        _setupStartedUtc = DateTime.UtcNow;
        _settingUp = true;
        SetReady(false);
        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([BleUuid.ToCbuuid(Uuids.FtmsService)]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error)
    {
        if (_disposed) return;
        Log.Warn($"trainer: disconnected ({error?.LocalizedDescription ?? "clean"}) — reconnecting");
        ClearLink();
    }

    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error)
    {
        if (_disposed) return;
        Log.Warn($"trainer: failed to connect ({error?.LocalizedDescription ?? "?"}) — retrying");
        ClearLink();
    }

    public void OnBluetoothUnavailable() => ClearLink();

    void FailSetup(string reason)
    {
        if (_disposed) return;
        var delay = _setupBackoff;
        _setupBackoff = TimeSpan.FromSeconds(Math.Min(_setupBackoff.TotalSeconds * 2, MaxBackoff.TotalSeconds));
        Log.Warn($"trainer: {reason}; reconnecting in {delay.TotalSeconds:0} s");
        ClearLink();
        _ble.ForceReconnect(this, delay);
    }

    void ClearLink()
    {
        _settingUp = false;
        _hasControl = false;
        _applied = null;
        _cp = null;
        _bikeData = null;
        _status = null;
        _bikeDataSubscribed = false;
        _cpSubscribed = false;
        _consecutiveWriteErrors = 0;
        _pending?.TrySetResult(null);
        SetReady(false);
    }

    void SetReady(bool value)
    {
        if (_ready == value) return;
        _ready = value;
        if (value)
        {
            _applied = null;
            _lastActivityUtc = DateTime.UtcNow;
            SignalWake();
        }
        var handler = ReadyChanged;
        if (handler is not null)
            _events.Post(() =>
            {
                try { handler(value); }
                catch (Exception ex) { Log.Warn($"trainer: ReadyChanged: {ex.Message}"); }
            });
    }

    // ------------------------------------------------------------------ CBPeripheralDelegate handlers (on BLE queue)

    void OnDiscoveredService(CBPeripheral peripheral, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (error is not null || peripheral.Services is null)
        {
            FailSetup($"discover services failed ({error?.LocalizedDescription ?? "no services"})");
            return;
        }
        CBService? ftms = null;
        foreach (var s in peripheral.Services)
        {
            if (BleUuid.ToGuid(s.UUID) == Uuids.FtmsService)
            {
                ftms = s;
                break;
            }
        }
        if (ftms is null)
        {
            FailSetup("FTMS service (0x1826) not found");
            return;
        }
        peripheral.DiscoverCharacteristics([
            BleUuid.ToCbuuid(Uuids.IndoorBikeData),
            BleUuid.ToCbuuid(Uuids.FtmsControlPoint),
            BleUuid.ToCbuuid(Uuids.FitnessMachineStatus),
        ], ftms);
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (error is not null || service.Characteristics is null)
        {
            FailSetup($"discover characteristics failed ({error?.LocalizedDescription ?? "none"})");
            return;
        }
        foreach (var c in service.Characteristics)
        {
            var g = BleUuid.ToGuid(c.UUID);
            if (g == Uuids.IndoorBikeData) _bikeData = c;
            else if (g == Uuids.FtmsControlPoint) _cp = c;
            else if (g == Uuids.FitnessMachineStatus) _status = c;
        }
        if (_bikeData is null || _cp is null)
        {
            FailSetup("Indoor Bike Data or Control Point missing");
            return;
        }

        // Wait for UpdatedNotificationState to confirm subscriptions before marking ready / writing Control Point.
        peripheral.SetNotifyValue(true, _bikeData);
        peripheral.SetNotifyValue(true, _cp);
        if (_status is not null) peripheral.SetNotifyValue(true, _status);
    }

    void OnUpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        var g = BleUuid.ToGuid(characteristic.UUID);
        if (error is not null || !characteristic.IsNotifying)
        {
            string why = error?.LocalizedDescription ?? "notifications not active";
            if (g == Uuids.IndoorBikeData || g == Uuids.FtmsControlPoint)
                FailSetup($"notify failed on {BleUuid.Short(characteristic.UUID)}: {why}");
            else
                Log.Warn($"trainer: optional notify failed on {BleUuid.Short(characteristic.UUID)}: {why}");
            return;
        }

        if (g == Uuids.IndoorBikeData) _bikeDataSubscribed = true;
        else if (g == Uuids.FtmsControlPoint) _cpSubscribed = true;

        if (!_ready && _bikeDataSubscribed && _cpSubscribed)
        {
            _settingUp = false;
            _setupBackoff = MinBackoff;
            Log.Info("trainer: FTMS ready");
            if (!_sharedNoteLogged)
            {
                _sharedNoteLogged = true;
                Log.Info("trainer: note — macOS CoreBluetooth cannot lock FTMS exclusively; ensure MyWhoosh is not paired to the trainer directly over Bluetooth");
            }
            SetReady(true);
        }
    }

    void OnWroteValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (BleUuid.ToGuid(characteristic.UUID) != Uuids.FtmsControlPoint) return;

        if (error is null)
        {
            _consecutiveWriteErrors = 0;
            return;
        }

        Log.Warn($"trainer: control point write error: {error.LocalizedDescription} ({error.Domain} {error.Code})");
        _pending?.TrySetResult(null);

        _consecutiveWriteErrors++;
        bool linkError = error.Domain == "CBErrorDomain" && error.Code is (int)CBError.NotConnected
            or (int)CBError.ConnectionFailed or (int)CBError.ConnectionTimeout or (int)CBError.PeripheralDisconnected;
        if (linkError || _consecutiveWriteErrors >= 3)
        {
            Log.Warn("trainer: control point write unreachable — reconnecting");
            ClearLink();
            _ble.ForceReconnect(this, MinBackoff);
        }
    }

    void OnUpdatedValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (_disposed || !ReferenceEquals(peripheral, _peripheral)) return;
        if (error is not null)
        {
            Log.Warn($"trainer: value error on {BleUuid.Short(characteristic.UUID)}: {error.LocalizedDescription}");
            return;
        }
        var b = BleUuid.ToBytes(characteristic.Value);
        var g = BleUuid.ToGuid(characteristic.UUID);
        if (g == Uuids.IndoorBikeData)
        {
            var d = IndoorBikeData.Parse(b);
            if (d is null) return;
            LastData = d;
            LastDataUtc = _lastActivityUtc = DateTime.UtcNow;
        }
        else if (g == Uuids.FtmsControlPoint)
        {
            if (b.Length >= 3 && b[0] == (byte)FtmsOp.ResponseCode && _pending is { } p && b[1] == _pendingOp)
                p.TrySetResult((FtmsResult)b[2]);
            else
                Log.Info($"trainer: control point {Ftms.Describe(b)}");
        }
        else if (g == Uuids.FitnessMachineStatus)
        {
            if (b.Length > 0 && b[0] is 0x08 or 0x12 or 0x07) return;
            Log.Info($"trainer: status {Ftms.DescribeStatus(b)}");
            if (b.Length > 0 && b[0] == 0xFF)
            {
                Log.Warn("trainer: control permission lost (on macOS another app such as MyWhoosh over Bluetooth may have taken FTMS control)");
                _hasControl = false;
                _applied = null;
                SignalWake();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _wanted = false;
        _ble.Dispatch(() =>
        {
            if (_peripheral is { } p) p.WeakDelegate = null;
            _peripheral = null;
        });
        _ble.Unregister(this);
        ClearLink();
        return ValueTask.CompletedTask;
    }

    sealed class PeripheralDelegate(MacTrainerDevice owner) : CBPeripheralDelegate
    {
        public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnDiscoveredService(peripheral, error); }
            catch (Exception ex) { Log.Warn($"trainer: service callback: {ex.Message}"); }
        }

        public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
        {
            try { owner.OnDiscoveredCharacteristics(peripheral, service, error); }
            catch (Exception ex) { Log.Warn($"trainer: char callback: {ex.Message}"); }
        }

        public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedNotificationState(peripheral, characteristic, error); }
            catch (Exception ex) { Log.Warn($"trainer: notify callback: {ex.Message}"); }
        }

        public override void WroteCharacteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnWroteValue(peripheral, characteristic, error); }
            catch (Exception ex) { Log.Warn($"trainer: write callback: {ex.Message}"); }
        }

        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(peripheral, characteristic, error); }
            catch (Exception ex) { Log.Warn($"trainer: value callback: {ex.Message}"); }
        }
    }
}
