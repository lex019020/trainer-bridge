using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;

namespace TrainerBridge.Ble;

/// <summary>
/// One BLE peripheral with automatic reconnection: connect, let the subclass set up services, wait until the
/// link is lost, tear down, wait, repeat. Short disconnects are tolerated: Windows reconnects by itself
/// (GattSession.MaintainConnection), and the D500 drops the first connection about 2 s after it is made.
/// </summary>
abstract class BleLink : IAsyncDisposable
{
    protected readonly string Label;
    readonly ulong _address;
    readonly bool _waitForAdvertisement;
    BluetoothLEDevice? _dev;
    GattSession? _session;
    TaskCompletionSource<string> _lost = NewLost();
    readonly SemaphoreSlim _setupLock = new(1, 1);
    int _ready;
    int _generation;
    bool _droppedWhileReady;
    /// <summary>The disconnect grace running now: every change of the connection ends it, so it fires only after a drop that lasted.</summary>
    CancellationTokenSource? _grace;

    protected BleLink(string label, string address, bool waitForAdvertisement)
    {
        Label = label;
        _address = BleUtil.ParseAddress(address);
        _waitForAdvertisement = waitForAdvertisement;
    }

    public bool IsReady => Volatile.Read(ref _ready) == 1;
    /// <summary>Set up and connected right now (a sleeping Click stays set up but is not connected).</summary>
    public bool IsConnected => IsReady && _dev?.ConnectionStatus == BluetoothConnectionStatus.Connected;
    public string? DeviceName { get; private set; }
    public event Action<bool>? ReadyChanged;

    /// <summary>How long the device may stay disconnected before the link is rebuilt.</summary>
    protected virtual TimeSpan DisconnectGrace => TimeSpan.FromSeconds(8);

    /// <summary>If set, the link is rebuilt when <see cref="LastActivityUtc"/> is older than this.</summary>
    protected virtual TimeSpan? ActivityTimeout => null;
    protected virtual DateTime LastActivityUtc => DateTime.UtcNow;

    /// <summary>
    /// False: the device is not needed now. The link is let go (the device can fall asleep) and not made again until
    /// this says true; then the bridge waits for the device to advertise (a press wakes a Click).
    /// </summary>
    protected virtual bool Wanted => true;
    const string NotNeeded = "not needed now";

    /// <summary>Sets up services, subscriptions and handshakes on a freshly connected device. False = try again later.</summary>
    protected abstract Task<bool> SetupAsync(BluetoothLEDevice dev, CancellationToken ct);

    /// <summary>Drops references to services and characteristics of the old connection.</summary>
    protected abstract Task TeardownAsync(bool final);

    /// <summary>Called after the link became ready (for example to re-send the last trainer command).</summary>
    protected virtual Task OnReadyAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Marks the link lost; the loop reconnects.</summary>
    protected void SignalLost(string reason) => _lost.TrySetResult(reason);

    static TaskCompletionSource<string> NewLost() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Connects once (no retries). Used by the test commands.</summary>
    public async Task<bool> ConnectOnceAsync(CancellationToken ct)
    {
        _lost = NewLost();
        Interlocked.Increment(ref _generation);
        _dev = await BluetoothLEDevice.FromBluetoothAddressAsync(_address).AsTask(ct);
        if (_dev is null) { Log.Info($"{Label}: not found (is it awake and advertising?)"); return false; }
        DeviceName = _dev.Name;
        _dev.ConnectionStatusChanged += OnConnectionStatusChanged;
        try
        {
            _session = await GattSession.FromDeviceIdAsync(_dev.BluetoothDeviceId).AsTask(ct);
            _session.MaintainConnection = true;
        }
        catch (Exception ex) { Log.Warn($"{Label}: GattSession: {ex.Message}"); }
        Log.Info($"{Label}: {_dev.Name} [{FormatAddress(_address)}] status {_dev.ConnectionStatus}");
        await _setupLock.WaitAsync(ct);
        try { if (!await SetupAsync(_dev, ct)) return false; }
        finally { _setupLock.Release(); }
        _droppedWhileReady = false;
        Volatile.Write(ref _ready, 1);
        ReadyChanged?.Invoke(true);
        await OnReadyAsync(ct);
        return true;
    }

    void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        var status = sender.ConnectionStatus;
        Log.Info($"{Label}: connection {status}");
        int gen = Volatile.Read(ref _generation);
        // Before, each drop started a timer of its own that looked only at the state when it fired: a drop, a reconnect
        // and a drop 7 s later rebuilt the link after 1 s, and a Click (24 h of grace) piled up a timer per nap
        // (review 2026-12-04).
        var grace = status == BluetoothConnectionStatus.Connected ? null : new CancellationTokenSource();
        if (Interlocked.Exchange(ref _grace, grace) is { } before) { before.Cancel(); before.Dispose(); }
        if (status == BluetoothConnectionStatus.Connected)
        {
            // Windows restored the link by itself, but an unbonded device forgets its subscriptions: set up again.
            if (_droppedWhileReady && IsReady) _ = Task.Run(() => ResetupAsync(sender, gen));
            return;
        }
        if (IsReady) _droppedWhileReady = true;
        _ = Task.Delay(DisconnectGrace, grace!.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            if (gen == Volatile.Read(ref _generation) && _dev?.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                SignalLost($"disconnected for {DisconnectGrace.TotalSeconds:0} s");
        }, TaskScheduler.Default);
    }

    async Task ResetupAsync(BluetoothLEDevice dev, int gen)
    {
        await _setupLock.WaitAsync();
        try
        {
            // two quick reconnects queue two of these: the second has nothing left to do
            if (gen != Volatile.Read(ref _generation) || !IsReady || !_droppedWhileReady) return;
            _droppedWhileReady = false;
            Log.Info($"{Label}: link restored, subscribing again");
            await TeardownAsync(final: false);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (!await SetupAsync(dev, cts.Token)) { SignalLost("set-up after reconnect failed"); return; }
            await OnReadyAsync(cts.Token);
        }
        catch (Exception ex) { Log.Warn($"{Label}: set-up after reconnect: {ex.Message}"); SignalLost("set-up after reconnect failed"); }
        finally { _setupLock.Release(); }
    }

    /// <summary>Keeps the device connected until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (_address == 0)
        {
            Log.Warn($"{Label}: no address in config.json (find it with: TrainerBridge.exe scan)");
            return;
        }
        var delay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Wanted)
                {
                    Log.Info($"{Label}: {NotNeeded}, left alone (it can sleep)");
                    while (!Wanted) await Task.Delay(1000, ct);
                    Log.Info($"{Label}: needed again");
                }
                if (_waitForAdvertisement && !await WaitAvailableAsync(ct)) continue;
                if (await ConnectOnceAsync(ct))
                {
                    delay = TimeSpan.FromSeconds(1);
                    var reason = await WaitLostAsync(ct);
                    if (reason != NotNeeded) Log.Warn($"{Label}: link lost ({reason}), reconnecting");
                }
                else if (_waitForAdvertisement) delay = TimeSpan.FromMilliseconds(300); // retry while it still advertises
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Log.Error($"{Label}: connect failed", ex); }
            await DropAsync(final: false);
            try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 8));
        }
    }

    /// <summary>
    /// Waits until the device advertises. A device that is connected at the system level does not advertise
    /// (a connection Windows completed after the bridge gave up on it, or one another app such as MyWhoosh holds);
    /// Windows lets several apps share it, so the bridge then attaches to that connection instead of waiting forever.
    /// </summary>
    /// <returns>False when the device stopped being needed meanwhile.</returns>
    async Task<bool> WaitAvailableAsync(CancellationToken ct)
    {
        bool announce = true;
        while (true)
        {
            if (await AdvertisementHub.WaitSeenAsync(_address, Label, TimeSpan.FromSeconds(5), announce, ct)) return true;
            if (!Wanted) return false;
            announce = false;
            using var probe = await BluetoothLEDevice.FromBluetoothAddressAsync(_address).AsTask(ct);
            if (probe?.ConnectionStatus == BluetoothConnectionStatus.Connected)
            {
                Log.Warn($"{Label}: connected at the system level without the bridge (left-over connection or another app), attaching");
                return true;
            }
        }
    }

    async Task<string> WaitLostAsync(CancellationToken ct)
    {
        while (true)
        {
            var done = await Task.WhenAny(_lost.Task, Task.Delay(2000, ct));
            ct.ThrowIfCancellationRequested();
            if (done == _lost.Task) return await _lost.Task;
            if (!Wanted) return NotNeeded;
            if (ActivityTimeout is { } t && DateTime.UtcNow - LastActivityUtc > t) return $"no data for {t.TotalSeconds:0} s";
        }
    }

    async Task DropAsync(bool final)
    {
        Interlocked.Increment(ref _generation);
        if (Interlocked.Exchange(ref _ready, 0) == 1) ReadyChanged?.Invoke(false);
        await _setupLock.WaitAsync();
        try { await TeardownAsync(final); } catch (Exception ex) { Log.Warn($"{Label}: teardown: {ex.Message}"); }
        finally { _setupLock.Release(); }
        if (_dev is not null) _dev.ConnectionStatusChanged -= OnConnectionStatusChanged;
        // Stop Windows from reconnecting the old session in the background: when a sleeping Click woke up, that
        // stale session raced with the new one and the first connection attempt failed.
        try { if (_session is not null) _session.MaintainConnection = false; } catch { }
        _session?.Dispose(); _session = null;
        _dev?.Dispose(); _dev = null;
        if (!final)
        {
            // Release WinRT objects (characteristics) of the old connection now rather than at some later GC.
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    public virtual async ValueTask DisposeAsync() => await DropAsync(final: true);

    static string FormatAddress(ulong a) => string.Join(":", Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xFF).ToString("X2")));
}
