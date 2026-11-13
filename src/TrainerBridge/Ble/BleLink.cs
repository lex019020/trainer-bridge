using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;

namespace TrainerBridge.Ble;

/// <summary>
/// One BLE peripheral with automatic reconnection: connect, let the subclass set up services, wait until the
/// link is lost (disconnect or the subclass gives up on it), tear down, wait, repeat.
/// </summary>
abstract class BleLink : IAsyncDisposable
{
    protected readonly string Label;
    readonly ulong _address;
    readonly bool _waitForAdvertisement;
    BluetoothLEDevice? _dev;
    GattSession? _session;
    TaskCompletionSource<string> _lost = NewLost();
    int _ready;

    protected BleLink(string label, string address, bool waitForAdvertisement)
    {
        Label = label;
        _address = BleUtil.ParseAddress(address);
        _waitForAdvertisement = waitForAdvertisement;
    }

    public bool IsReady => Volatile.Read(ref _ready) == 1;
    public string? DeviceName { get; private set; }
    public event Action<bool>? ReadyChanged;

    protected BluetoothLEDevice? Device => _dev;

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
        if (!await SetupAsync(_dev, ct)) return false;
        Volatile.Write(ref _ready, 1);
        ReadyChanged?.Invoke(true);
        await OnReadyAsync(ct);
        return true;
    }

    void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        var status = sender.ConnectionStatus;
        Log.Info($"{Label}: connection {status}");
        if (status == BluetoothConnectionStatus.Disconnected) SignalLost("disconnected");
    }

    /// <summary>Keeps the device connected until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_waitForAdvertisement) await WaitForAdvertisementAsync(TimeSpan.FromSeconds(20), ct);
                if (await ConnectOnceAsync(ct))
                {
                    delay = TimeSpan.FromSeconds(1);
                    var reason = await _lost.Task.WaitAsync(ct);
                    Log.Warn($"{Label}: link lost ({reason}), reconnecting");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Log.Error($"{Label}: connect failed", ex); }
            await DropAsync(final: false);
            try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 8));
        }
    }

    async Task WaitForAdvertisementAsync(TimeSpan timeout, CancellationToken ct)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
        watcher.Received += (_, e) => { if (e.BluetoothAddress == _address) seen.TrySetResult(); };
        try
        {
            watcher.Start();
            await seen.Task.WaitAsync(timeout, ct);
            Log.Info($"{Label}: advertising");
        }
        catch (TimeoutException) { }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"{Label}: scan: {ex.Message}"); }
        finally { try { watcher.Stop(); } catch { } }
    }

    async Task DropAsync(bool final)
    {
        if (Interlocked.Exchange(ref _ready, 0) == 1) ReadyChanged?.Invoke(false);
        try { await TeardownAsync(final); } catch (Exception ex) { Log.Warn($"{Label}: teardown: {ex.Message}"); }
        if (_dev is not null) _dev.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _session?.Dispose(); _session = null;
        _dev?.Dispose(); _dev = null;
    }

    public virtual async ValueTask DisposeAsync() => await DropAsync(final: true);

    static string FormatAddress(ulong a) => string.Join(":", Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xFF).ToString("X2")));
}
