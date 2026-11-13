using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;

namespace TrainerBridge.Ble;

/// <summary>Zwift Click v2 right puck: handshake, button press events, reconnect when it wakes up again.</summary>
sealed class ClickClient : BleLink
{
    readonly ClickKeepAlive _keepAlive;
    readonly TimeSpan _keepAliveEvery;
    readonly bool _verbose;
    readonly ClickEdgeDetector _edges = new();
    GattDeviceService? _svc;
    GattDeviceService? _battery;
    Dictionary<Guid, GattCharacteristic> _ch = new();
    CancellationTokenSource? _keepAliveCts;
    uint? _lastMap;
    int _getPage;

    public ClickClient(string address, ClickKeepAlive keepAlive, int keepAliveSeconds, bool verbose)
        : base("click", address, waitForAdvertisement: true)
    {
        _keepAlive = keepAlive;
        _keepAliveEvery = TimeSpan.FromSeconds(Math.Max(5, keepAliveSeconds));
        _verbose = verbose;
    }

    public event Action<ClickButtons>? Pressed;
    public int? BatteryPercent { get; private set; }
    public DateTime LastFrameUtc { get; private set; }

    protected override async Task<bool> SetupAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        // A woken puck connects within a second; give up after 3 s and retry with a fresh device object
        // (the next attempt starts at once while it is still advertising). Live: the first attempt after the puck
        // wakes up often never connects, the next one does.
        using (var quick = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            quick.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                _svc = await BleUtil.GetServiceAsync(dev, ZwiftClick.Service, quick.Token, rounds: 1);
                if (_svc is null && dev.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    _svc = await BleUtil.GetServiceAsync(dev, ZwiftClick.ServiceAlt, quick.Token, rounds: 1);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Info("click: no connection within 3 s, retrying");
                return false;
            }
        }
        if (_svc is null) return false;
        _ch = await BleUtil.GetCharacteristicsAsync(_svc, ct);
        if (!_ch.TryGetValue(ZwiftClick.Async, out var async) || !_ch.TryGetValue(ZwiftClick.SyncTx, out var tx) || !_ch.TryGetValue(ZwiftClick.SyncRx, out var rx))
        {
            Log.Warn($"click: characteristics missing: {string.Join(", ", _ch.Keys.Select(BleUtil.Short))}");
            return false;
        }
        async.ValueChanged += OnFrame;
        tx.ValueChanged += OnFrame;
        if (!await BleUtil.SubscribeAsync(async, ct)) return false;
        if (!await BleUtil.SubscribeAsync(tx, ct)) return false;
        _edges.Reset();
        _lastMap = null;
        if (!await WriteAsync(rx, ZwiftClick.Handshake, ct)) return false;
        Log.Info("click: handshake sent");
        await ReadBatteryAsync(dev, ct);
        StartKeepAlive(dev);
        return true;
    }

    protected override Task TeardownAsync(bool final)
    {
        _keepAliveCts?.Cancel();
        _keepAliveCts = null;
        foreach (var c in _ch.Values) c.ValueChanged -= OnFrame;
        _ch = new();
        _svc?.Dispose(); _svc = null;
        _battery?.Dispose(); _battery = null;
        _edges.Reset();
        return Task.CompletedTask;
    }

    static async Task<bool> WriteAsync(GattCharacteristic c, byte[] data, CancellationToken ct)
    {
        var option = c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        var r = await c.WriteValueWithResultAsync(data.AsBuffer(), option).AsTask(ct);
        if (r.Status != GattCommunicationStatus.Success) Log.Warn($"click: write [{Log.Hex(data)}]: {r.Status}");
        return r.Status == GattCommunicationStatus.Success;
    }

    async Task ReadBatteryAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        try
        {
            _battery ??= await BleUtil.GetServiceAsync(dev, Uuids.Short(0x180F), ct);
            if (_battery is null) return;
            var cr = await _battery.GetCharacteristicsForUuidAsync(Uuids.Short(0x2A19), BluetoothCacheMode.Cached).AsTask(ct);
            if (cr.Status != GattCommunicationStatus.Success || cr.Characteristics.Count == 0) return;
            var r = await cr.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct);
            if (r.Status == GattCommunicationStatus.Success && r.Value.Length > 0)
            {
                BatteryPercent = r.Value.ToArray()[0];
                if (_verbose) Log.Info($"click: battery {BatteryPercent} %");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"click: battery: {ex.Message}"); }
    }

    void StartKeepAlive(BluetoothLEDevice dev)
    {
        if (_keepAlive == ClickKeepAlive.None) return;
        var cts = _keepAliveCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_keepAliveEvery, cts.Token);
                    switch (_keepAlive)
                    {
                        case ClickKeepAlive.Handshake when _ch.TryGetValue(ZwiftClick.SyncRx, out var rx):
                            await WriteAsync(rx, ZwiftClick.Handshake, cts.Token); break;
                        case ClickKeepAlive.Get when _ch.TryGetValue(ZwiftClick.SyncRx, out var rx2):
                            // read-only GET of a data page (cycles through page ids), plus the battery level
                            byte page = (byte)(_getPage++ % 8);
                            await WriteAsync(rx2, [0x00, 0x08, page], cts.Token);
                            await ReadBatteryAsync(dev, cts.Token);
                            break;
                        case ClickKeepAlive.BatteryRead:
                            await ReadBatteryAsync(dev, cts.Token); break;
                    }
                    if (_verbose) Log.Info($"click: keep-alive ({_keepAlive})");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Log.Warn($"click: keep-alive: {ex.Message}"); }
            }
        });
    }

    void OnFrame(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var b = e.CharacteristicValue.ToArray();
        LastFrameUtc = DateTime.UtcNow;
        if (ZwiftClick.ButtonMap(b) is { } map)
        {
            if (_verbose && map != _lastMap) Log.Info($"click: buttons 0x{map:X8} pressed [{ZwiftClick.Pressed(map)}] raw [{Log.Hex(b)}]");
            _lastMap = map;
            var rising = _edges.Feed(ZwiftClick.Pressed(map));
            if (rising != ClickButtons.None) Pressed?.Invoke(rising);
            return;
        }
        if (ZwiftClick.Battery(b) is { } pct) { BatteryPercent = pct; if (_verbose) Log.Info($"click: battery {pct} %"); return; }
        if (ZwiftClick.IsHandshakeReply(b)) { Log.Info($"click: handshake reply [{Log.Hex(b)}]"); return; }
        if (_verbose || (b.Length > 0 && b[0] != ZwiftClick.OpEmpty))
            Log.Info($"click: frame on {BleUtil.Short(sender.Uuid)} [{Log.Hex(b)}]");
    }
}
