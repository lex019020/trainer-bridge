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
    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly SemaphoreSlim _cpLock = new(1, 1);
    readonly SemaphoreSlim _wake = new(0);

    CBPeripheral? _peripheral;
    CBCharacteristic? _cp;
    CBCharacteristic? _bikeData;
    CBCharacteristic? _status;

    TaskCompletionSource<FtmsResult?>? _pending;
    byte _pendingOp;

    volatile bool _ready;
    volatile bool _hasControl;
    volatile bool _wanted = true;
    volatile TrainerCommand? _desired;
    TrainerCommand? _applied;

    DateTime _lastActivityUtc = DateTime.UtcNow;
    DateTime _lastPowerLog;
    int _lastLoggedWatts = int.MinValue;
    bool _disposed;

    static readonly TimeSpan ActivityTimeout = TimeSpan.FromSeconds(10);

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
                // The trainer sends Indoor Bike Data ~4 Hz even at 0 rpm; >10 s of silence means a stalled link.
                if (_ready && DateTime.UtcNow - _lastActivityUtc > ActivityTimeout)
                {
                    Log.Warn($"trainer: no data for {ActivityTimeout.TotalSeconds:0} s — reconnecting");
                    _lastActivityUtc = DateTime.UtcNow;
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
        _wake.Release();
    }

    public async Task CommandLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { break; }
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
                    if (!await TakeControlAsync(ct)) { await Task.Delay(2000, ct); _wake.Release(); continue; }
                }
                if (cmd == _applied) continue;
                var r = await SendAsync(cmd.Encode(), ct);
                if (r == FtmsResult.ControlNotPermitted)
                {
                    Log.Warn("trainer: control not permitted, requesting again");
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
        await _cpLock.WaitAsync(ct);
        try
        {
            var p = _peripheral;
            var cp = _cp;
            if (p is null || cp is null || !_ready) return null;

            var tcs = new TaskCompletionSource<FtmsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingOp = command[0];
            _pending = tcs;

            var writeType = cp.Properties.HasFlag(CBCharacteristicProperties.Write)
                ? CBCharacteristicWriteType.WithResponse
                : CBCharacteristicWriteType.WithoutResponse;

            _ble.Dispatch(() =>
            {
                if (_peripheral == p && _cp == cp && _ready)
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
        if (!_ready || !_hasControl) return;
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
        Log.Info($"trainer: connected ({peripheral.Name ?? PeripheralId.ToString()})");
        _peripheral = peripheral;
        _cp = null;
        _bikeData = null;
        _status = null;
        _hasControl = false;
        _applied = null;
        SetReady(false);
        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([BleUuid.ToCbuuid(Uuids.FtmsService)]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error)
    {
        Log.Warn($"trainer: disconnected ({error?.LocalizedDescription ?? "clean"}) — reconnecting");
        ClearLink();
    }

    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error)
    {
        Log.Warn($"trainer: failed to connect ({error?.LocalizedDescription ?? "?"}) — retrying");
        ClearLink();
    }

    public void OnBluetoothUnavailable() => ClearLink();

    void ClearLink()
    {
        _hasControl = false;
        _applied = null;
        _cp = null;
        _bikeData = null;
        _status = null;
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
            _wake.Release();
        }
        try { ReadyChanged?.Invoke(value); }
        catch (Exception ex) { Log.Warn($"trainer: ReadyChanged: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ CBPeripheralDelegate handlers

    void OnDiscoveredService(CBPeripheral peripheral, NSError? error)
    {
        if (error is not null || peripheral.Services is null)
        {
            if (error is not null) Log.Warn($"trainer: discover services: {error.LocalizedDescription}");
            return;
        }
        foreach (var s in peripheral.Services)
        {
            if (BleUuid.ToGuid(s.UUID) == Uuids.FtmsService)
            {
                peripheral.DiscoverCharacteristics([
                    BleUuid.ToCbuuid(Uuids.IndoorBikeData),
                    BleUuid.ToCbuuid(Uuids.FtmsControlPoint),
                    BleUuid.ToCbuuid(Uuids.FitnessMachineStatus),
                ], s);
            }
        }
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (error is not null || service.Characteristics is null)
        {
            if (error is not null) Log.Warn($"trainer: discover characteristics: {error.LocalizedDescription}");
            return;
        }
        foreach (var c in service.Characteristics)
        {
            var g = BleUuid.ToGuid(c.UUID);
            if (g == Uuids.IndoorBikeData)
            {
                _bikeData = c;
                peripheral.SetNotifyValue(true, c);
            }
            else if (g == Uuids.FtmsControlPoint)
            {
                _cp = c;
                peripheral.SetNotifyValue(true, c);
            }
            else if (g == Uuids.FitnessMachineStatus)
            {
                _status = c;
                peripheral.SetNotifyValue(true, c);
            }
        }
        if (_bikeData is null || _cp is null)
        {
            Log.Warn("trainer: Indoor Bike Data or Control Point missing");
            return;
        }
        Log.Info("trainer: FTMS ready");
        SetReady(true);
    }

    void OnUpdatedValue(CBCharacteristic characteristic, NSError? error)
    {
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
                _hasControl = false;
                _applied = null;
                _wake.Release();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _wanted = false;
        _ble.Unregister(this);
        ClearLink();
        _cpLock.Dispose();
        _wake.Dispose();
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

        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(characteristic, error); }
            catch (Exception ex) { Log.Warn($"trainer: value callback: {ex.Message}"); }
        }

        public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            if (error is not null)
                Log.Warn($"trainer: notify error on {BleUuid.Short(characteristic.UUID)}: {error.LocalizedDescription}");
        }
    }
}
