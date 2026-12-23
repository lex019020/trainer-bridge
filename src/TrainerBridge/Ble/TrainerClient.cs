using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ble;

/// <summary>
/// FTMS smart trainer over WinRT: exclusive access, control point with responses, Indoor Bike Data.
/// The command loop takes control when there is a desired command and gives it back (FTMS Reset) when it is cleared.
/// </summary>
sealed class TrainerClient : BleLink, ITrainerDevice
{
    readonly SemaphoreSlim _cpLock = new(1, 1);
    readonly SemaphoreSlim _wake = new(0);
    GattDeviceService? _svc;
    Dictionary<Guid, GattCharacteristic> _ch = new();
    GattCharacteristic? _cp;
    TaskCompletionSource<FtmsResult>? _pending;
    byte _pendingOp;
    volatile TrainerCommand? _desired;
    TrainerCommand? _applied;
    DateTime _lastPowerLog;
    int _lastLoggedWatts = int.MinValue;

    public TrainerClient(string address) : base("trainer", address, waitForAdvertisement: false) { }

    DateTime _lastActivity = DateTime.UtcNow;
    // The trainer sends Indoor Bike Data four times a second even when nobody pedals.
    protected override TimeSpan? ActivityTimeout => TimeSpan.FromSeconds(10);
    protected override DateTime LastActivityUtc => _lastActivity;

    public event Action<IndoorBikeData>? Data;
    public IndoorBikeData? LastData { get; private set; }
    public DateTime LastDataUtc { get; private set; }
    public bool HasControl { get; private set; }
    public TrainerCommand? Desired => _desired;

    protected override async Task<bool> SetupAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        _svc = await BleUtil.GetServiceAsync(dev, Uuids.FtmsService, ct, link: Link);
        if (_svc is null) return false;
        var open = await _svc.OpenAsync(GattSharingMode.Exclusive).AsTask(ct);
        if (open is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
        {
            if (open == GattOpenStatus.SharingViolation)
            {
                Log.Warn("trainer: FTMS is held by another app (MyWhoosh or BikeControl connected to the real trainer?)");
                return false;
            }
            Log.Warn($"trainer: exclusive open: {open}, trying shared");
            open = await _svc.OpenAsync(GattSharingMode.SharedReadAndWrite).AsTask(ct);
            if (open is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened)) { Log.Warn($"trainer: open: {open}"); return false; }
        }
        _ch = await BleUtil.GetCharacteristicsAsync(_svc, ct);
        if (!_ch.TryGetValue(Uuids.IndoorBikeData, out var bike) || !_ch.TryGetValue(Uuids.FtmsControlPoint, out _cp))
        {
            Log.Warn("trainer: Indoor Bike Data or Control Point missing");
            return false;
        }
        bike.ValueChanged += OnBikeData;
        _cp.ValueChanged += OnControlPoint;
        if (!await BleUtil.SubscribeAsync(bike, ct)) return false;
        if (!await BleUtil.SubscribeAsync(_cp, ct)) return false;
        if (_ch.TryGetValue(Uuids.FitnessMachineStatus, out var status))
        {
            status.ValueChanged += OnStatus;
            await BleUtil.SubscribeAsync(status, ct);
        }
        return true;
    }

    protected override Task OnReadyAsync(CancellationToken ct)
    {
        _applied = null; // re-send the current command on the new connection
        _lastActivity = DateTime.UtcNow;
        _wake.Release();
        return Task.CompletedTask;
    }

    protected override Task TeardownAsync(bool final)
    {
        HasControl = false;
        foreach (var c in _ch.Values)
        {
            c.ValueChanged -= OnBikeData;
            c.ValueChanged -= OnControlPoint;
            c.ValueChanged -= OnStatus;
        }
        _ch = new();
        _cp = null;
        _svc?.Dispose(); // releases the exclusive open
        _svc = null;
        return Task.CompletedTask;
    }

    async Task<bool> TakeControlAsync(CancellationToken ct)
    {
        var r = await SendAsync(Ftms.RequestControl(), ct);
        Log.Info($"trainer: request control -> {r?.ToString() ?? "no response"}");
        if (r != FtmsResult.Success) return false;
        var s = await SendAsync(Ftms.Start(), ct);
        Log.Info($"trainer: start -> {s?.ToString() ?? "no response"}");
        HasControl = true;
        return true;
    }

    public async Task<byte[]?> ReadAsync(Guid uuid, CancellationToken ct)
    {
        if (!_ch.TryGetValue(uuid, out var c)) return null;
        var r = await c.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct);
        return r.Status == GattCommunicationStatus.Success ? r.Value.ToArray() : null;
    }

    /// <summary>Sets what the trainer should do (null = give control back); the command loop sends it.</summary>
    public void SetDesired(TrainerCommand? command)
    {
        if (command == _desired) return;
        _desired = command;
        _wake.Release();
    }

    /// <summary>Sends the desired command whenever it changes or the trainer reconnects. Runs until cancelled.</summary>
    public async Task CommandLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { break; }
            while (_wake.CurrentCount > 0) _wake.Wait(0); // coalesce bursts
            if (!IsReady) continue;
            try
            {
                var cmd = _desired;
                if (cmd is null)
                {
                    if (HasControl) await ReleaseAsync();
                    continue;
                }
                if (!HasControl)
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
                if (r is FtmsResult.Success or FtmsResult.OpCodeNotSupported or FtmsResult.InvalidParameter) _applied = cmd;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Log.Error("trainer: command failed", ex); }
        }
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

    /// <summary>Writes to the control point and waits for its indication.</summary>
    public async Task<FtmsResult?> SendAsync(byte[] command, CancellationToken ct)
    {
        await _cpLock.WaitAsync(ct);
        try
        {
            var cp = _cp;
            if (cp is null) return null;
            var tcs = new TaskCompletionSource<FtmsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingOp = command[0];
            _pending = tcs;
            var w = await cp.WriteValueWithResultAsync(command.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask(ct);
            if (w.Status != GattCommunicationStatus.Success)
            {
                Log.Warn($"trainer: write [{Log.Hex(command)}]: {w.Status}{(w.ProtocolError is { } pe ? $" protocol error {pe}" : "")}");
                if (w.Status == GattCommunicationStatus.Unreachable) SignalLost("write unreachable");
                return null;
            }
            try { return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), ct); }
            catch (TimeoutException) { Log.Warn($"trainer: no response to [{Log.Hex(command)}]"); return null; }
        }
        finally
        {
            _pending = null;
            _cpLock.Release();
        }
    }

    /// <summary>Gives control back to the trainer (FTMS Reset).</summary>
    public async Task ReleaseAsync()
    {
        if (!IsReady || !HasControl) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            var r = await SendAsync(Ftms.Reset(), cts.Token);
            Log.Info($"trainer: reset (release control) -> {r?.ToString() ?? "no response"}");
            HasControl = false;
        }
        catch (Exception ex) { Log.Warn($"trainer: release: {ex.Message}"); }
    }

    void OnBikeData(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word (and the press with it)
        try { OnBikeDataCore(sender, e); }
        catch (Exception ex) { Log.Warn($"{Label}: bike data: {ex.Message}"); }
    }

    void OnBikeDataCore(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var d = IndoorBikeData.Parse(e.CharacteristicValue.ToArray());
        if (d is null) return;
        LastData = d;
        LastDataUtc = _lastActivity = DateTime.UtcNow;
        Data?.Invoke(d);
    }

    void OnControlPoint(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word (and the press with it)
        try { OnControlPointCore(sender, e); }
        catch (Exception ex) { Log.Warn($"{Label}: control point: {ex.Message}"); }
    }

    void OnControlPointCore(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var b = e.CharacteristicValue.ToArray();
        if (b.Length >= 3 && b[0] == (byte)FtmsOp.ResponseCode && _pending is { } p && b[1] == _pendingOp)
            p.TrySetResult((FtmsResult)b[2]);
        else
            Log.Info($"trainer: control point {Ftms.Describe(b)}");
    }

    void OnStatus(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word (and the press with it)
        try { OnStatusCore(sender, e); }
        catch (Exception ex) { Log.Warn($"{Label}: status: {ex.Message}"); }
    }

    void OnStatusCore(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var b = e.CharacteristicValue.ToArray();
        if (b.Length > 0 && b[0] is 0x08 or 0x12 or 0x07) return; // echoes of our own targets
        Log.Info($"trainer: status {Ftms.DescribeStatus(b)}");
        if (b.Length > 0 && b[0] == 0xFF)
        {
            HasControl = false;
            _applied = null;
            _wake.Release();
        }
    }
}
