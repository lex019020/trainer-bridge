using System.Buffers.Binary;
using CoreBluetooth;
using CoreFoundation;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Mac.Ble;

/// <summary>A BLE peripheral seen during a CoreBluetooth scan on macOS.</summary>
sealed record DiscoveredMacDevice(Guid Id, string Name, DeviceKind Kind, int Rssi)
{
    public string UuidString => Id.ToString().ToUpperInvariant();
}

/// <summary>Internal link between a device client (trainer, Click, meter, cadence) and the shared CBCentralManager.</summary>
interface IMacBleConsumer
{
    string Label { get; }
    Guid? PeripheralId { get; }
    bool Wanted { get; }
    void OnConnected(CBPeripheral peripheral);
    void OnDisconnected(CBPeripheral peripheral, NSError? error);
    void OnFailedToConnect(CBPeripheral peripheral, NSError? error);
    void OnBluetoothUnavailable();
}

/// <summary>
/// Shared CoreBluetooth central manager on a single serial DispatchQueue.
/// Preserves the macOS BLE practices proven on real hardware:
/// - retrievePeripherals by saved CoreBluetooth UUID (no continuous scanning, which starves macOS BLE);
/// - persistent pending connect (never cancelled while the consumer wants the link, so sleeping/rebooting Clicks
///   reconnect as soon as they wake);
/// - bounded discovery scan classifying FTMS 0x1826, Cycling Power 0x1818, CSC 0x1816, and Zwift 0x094A (0x0A/0x0B).
/// </summary>
sealed class MacBleCentral : IDisposable
{
    readonly DispatchQueue _queue = new("trainerbridge.ble");
    readonly CentralDelegate _delegate;
    readonly CBCentralManager _central;

    readonly object _gate = new();
    readonly List<IMacBleConsumer> _consumers = new();
    readonly Dictionary<Guid, CBPeripheral> _peripherals = new(); // strong refs required by CoreBluetooth
    readonly Dictionary<Guid, DiscoveredMacDevice> _scanResults = new();

    Action<DiscoveredMacDevice>? _scanCallback;
    CancellationTokenSource? _scanStopCts;
    bool _isScanning;
    bool _disposed;

    public MacBleCentral()
    {
        _delegate = new CentralDelegate(this);
        _central = new CBCentralManager(_delegate, _queue);
    }

    public CBManagerState State => _central.State;
    public bool IsScanning { get { lock (_gate) return _isScanning; } }

    public void Dispatch(Action action)
    {
        if (_disposed) return;
        _queue.DispatchAsync(() =>
        {
            if (_disposed) return;
            try { action(); }
            catch (Exception ex) { Log.Warn($"ble: {ex.Message}"); }
        });
    }

    public void Register(IMacBleConsumer consumer)
    {
        lock (_gate)
        {
            if (!_consumers.Contains(consumer)) _consumers.Add(consumer);
        }
        Dispatch(() =>
        {
            if (_central.State == CBManagerState.PoweredOn && consumer.Wanted)
                AttachAndConnect(consumer);
        });
    }

    public void Unregister(IMacBleConsumer consumer)
    {
        lock (_gate) _consumers.Remove(consumer);
        if (consumer.PeripheralId is { } id)
        {
            Dispatch(() =>
            {
                if (_peripherals.TryGetValue(id, out var p))
                {
                    bool stillUsed;
                    lock (_gate) stillUsed = _consumers.Any(c => c.PeripheralId == id);
                    if (!stillUsed)
                    {
                        _central.CancelPeripheralConnection(p);
                        _peripherals.Remove(id);
                    }
                }
            });
        }
    }

    /// <summary>Ensures a pending CoreBluetooth connection is open for <paramref name="consumer"/>.</summary>
    public void EnsureConnected(IMacBleConsumer consumer) => Dispatch(() =>
    {
        if (_central.State == CBManagerState.PoweredOn && consumer.Wanted)
            AttachAndConnect(consumer);
    });

    /// <summary>Cancels the connection so the peripheral (e.g. left Click when MyWhoosh is closed) can sleep.</summary>
    public void Disconnect(IMacBleConsumer consumer) => Dispatch(() =>
    {
        if (consumer.PeripheralId is { } id && _peripherals.TryGetValue(id, out var p))
            _central.CancelPeripheralConnection(p);
    });

    /// <summary>Forces a fresh CoreBluetooth connection (used by the left Click silent-link watchdog and trainer stall recovery).</summary>
    public void ForceReconnect(IMacBleConsumer consumer) => Dispatch(() =>
    {
        if (_central.State != CBManagerState.PoweredOn || consumer.PeripheralId is not { } id) return;
        if (_peripherals.TryGetValue(id, out var p))
        {
            _central.CancelPeripheralConnection(p);
            if (consumer.Wanted) _central.ConnectPeripheral(p);
        }
        else if (consumer.Wanted)
        {
            AttachAndConnect(consumer);
        }
    });

    /// <summary>
    /// Runs a bounded BLE discovery scan for FTMS trainers, Zwift Clicks (0x094A: 0x0A right, 0x0B left), power meters,
    /// and cadence sensors. Never runs continuously so macOS BLE stays responsive.
    /// </summary>
    public void StartDiscoveryScan(TimeSpan duration, Action<DiscoveredMacDevice>? onFound = null) => Dispatch(() =>
    {
        if (_central.State != CBManagerState.PoweredOn)
        {
            Log.Warn($"ble: cannot scan while Bluetooth state is {_central.State}");
            return;
        }
        lock (_gate)
        {
            _scanResults.Clear();
            _scanCallback = onFound;
        }
        StartScanOnQueue(duration, "discovery");
    });

    public void StopDiscoveryScan(string reason = "stopped") => Dispatch(() => StopScanOnQueue(reason));

    public IReadOnlyList<DiscoveredMacDevice> LastScanResults
    {
        get { lock (_gate) return _scanResults.Values.ToList(); }
    }

    void AttachAndConnect(IMacBleConsumer consumer)
    {
        if (consumer.PeripheralId is not { } id) return;
        if (!_peripherals.TryGetValue(id, out var p))
        {
            var found = _central.RetrievePeripheralsWithIdentifiers(new NSUuid(id.ToString()));
            if (found is { Length: > 0 })
            {
                p = found[0];
                _peripherals[id] = p;
                Log.Info($"{consumer.Label}: retrieved peripheral {p.Name ?? id.ToString()} ({id})");
            }
            else
            {
                // Saved UUID not yet known by CoreBluetooth on this Mac: run a short bounded scan to find it.
                Log.Info($"{consumer.Label}: peripheral {id} not cached yet, scanning briefly");
                StartScanOnQueue(TimeSpan.FromSeconds(20), $"find {consumer.Label}");
                return;
            }
        }
        if (p.State == CBPeripheralState.Disconnected)
            _central.ConnectPeripheral(p);
    }

    void StartScanOnQueue(TimeSpan duration, string reason)
    {
        _scanStopCts?.Cancel();
        _scanStopCts?.Dispose();
        var cts = _scanStopCts = new CancellationTokenSource();

        lock (_gate) _isScanning = true;
        Log.Info($"ble: scanning for {duration.TotalSeconds:0} s ({reason})");
        _central.ScanForPeripherals((CBUUID[]?)null, new PeripheralScanningOptions { AllowDuplicatesKey = false });

        _ = Task.Delay(duration, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Dispatch(() => StopScanOnQueue("timeout"));
        }, TaskScheduler.Default);
    }

    void StopScanOnQueue(string reason)
    {
        _scanStopCts?.Cancel();
        _scanStopCts?.Dispose();
        _scanStopCts = null;
        bool wasScanning;
        lock (_gate)
        {
            wasScanning = _isScanning;
            _isScanning = false;
            _scanCallback = null;
        }
        if (wasScanning)
        {
            _central.StopScan();
            Log.Info($"ble: scan stopped ({reason})");
        }
    }

    // ------------------------------------------------------------------ CBCentralManagerDelegate callbacks (on _queue)

    void OnUpdatedState()
    {
        var st = _central.State;
        Log.Info($"ble: Bluetooth state = {st}");
        List<IMacBleConsumer> list;
        lock (_gate) list = [.. _consumers];

        if (st == CBManagerState.PoweredOn)
        {
            foreach (var c in list)
                if (c.Wanted) AttachAndConnect(c);
        }
        else
        {
            StopScanOnQueue($"bluetooth {st}");
            foreach (var c in list) c.OnBluetoothUnavailable();
        }
    }

    void OnDiscoveredPeripheral(CBPeripheral peripheral, NSDictionary advertisementData, NSNumber rssi)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;

        // If a registered consumer is waiting for this UUID, attach and connect immediately.
        IMacBleConsumer[] matching;
        lock (_gate) matching = _consumers.Where(c => c.PeripheralId == id).ToArray();
        if (matching.Length > 0)
        {
            _peripherals[id] = peripheral;
            foreach (var c in matching)
                if (c.Wanted && peripheral.State == CBPeripheralState.Disconnected)
                    _central.ConnectPeripheral(peripheral);
        }

        var kind = ClassifyAdvertisement(advertisementData);
        if (kind == DeviceKind.Other) return;

        var name = (advertisementData[CBAdvertisement.DataLocalNameKey] as NSString)?.ToString();
        if (string.IsNullOrWhiteSpace(name)) name = peripheral.Name ?? "";

        var dev = new DiscoveredMacDevice(id, name, kind, rssi.Int32Value);
        Action<DiscoveredMacDevice>? cb;
        bool isNew;
        lock (_gate)
        {
            isNew = !_scanResults.ContainsKey(id) || _scanResults[id].Kind == DeviceKind.Other;
            _scanResults[id] = dev;
            cb = _scanCallback;
        }
        if (isNew)
            Log.Info($"ble: discovered {DeviceScan.Describe(kind)} \"{name}\" ({dev.UuidString}, {dev.Rssi} dBm)");

        cb?.Invoke(dev);
    }

    void OnConnectedPeripheral(CBPeripheral peripheral)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;
        _peripherals[id] = peripheral;
        IMacBleConsumer[] matching;
        lock (_gate) matching = _consumers.Where(c => c.PeripheralId == id).ToArray();
        foreach (var c in matching) c.OnConnected(peripheral);
    }

    void OnDisconnectedPeripheral(CBPeripheral peripheral, NSError? error)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;
        IMacBleConsumer[] matching;
        lock (_gate) matching = _consumers.Where(c => c.PeripheralId == id).ToArray();
        foreach (var c in matching) c.OnDisconnected(peripheral, error);

        // Persistent pending connect: re-arm ConnectPeripheral immediately whenever a consumer still wants this device.
        if (_central.State == CBManagerState.PoweredOn && matching.Any(c => c.Wanted))
            _central.ConnectPeripheral(peripheral);
    }

    void OnFailedToConnectPeripheral(CBPeripheral peripheral, NSError? error)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;
        IMacBleConsumer[] matching;
        lock (_gate) matching = _consumers.Where(c => c.PeripheralId == id).ToArray();
        foreach (var c in matching) c.OnFailedToConnect(peripheral, error);

        if (_central.State == CBManagerState.PoweredOn && matching.Any(c => c.Wanted))
        {
            _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => Dispatch(() =>
            {
                if (_central.State == CBManagerState.PoweredOn && _peripherals.TryGetValue(id, out var p))
                {
                    bool wanted;
                    lock (_gate) wanted = _consumers.Any(c => c.PeripheralId == id && c.Wanted);
                    if (wanted && p.State == CBPeripheralState.Disconnected)
                        _central.ConnectPeripheral(p);
                }
            }), TaskScheduler.Default);
        }
    }

    static DeviceKind ClassifyAdvertisement(NSDictionary adv)
    {
        bool ftms = false, power = false, csc = false;
        if (adv[CBAdvertisement.DataServiceUUIDsKey] is NSArray svcArray)
        {
            for (nuint i = 0; i < svcArray.Count; i++)
            {
                var u = svcArray.GetItem<CBUUID>(i);
                var g = BleUuid.ToGuid(u);
                if (g == Uuids.FtmsService) ftms = true;
                else if (g == Uuids.CyclingPowerService) power = true;
                else if (g == Uuids.CscService) csc = true;
            }
        }

        List<(ushort Company, byte[] Data)> mfgList = [];
        if (adv[CBAdvertisement.DataManufacturerDataKey] is NSData mfgData)
        {
            var raw = BleUuid.ToBytes(mfgData);
            if (raw.Length >= 2)
            {
                ushort company = BinaryPrimitives.ReadUInt16LittleEndian(raw);
                mfgList.Add((company, raw[2..]));
            }
        }

        return DeviceScan.Classify(mfgList, ftms, power, csc);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scanStopCts?.Cancel();
        _scanStopCts?.Dispose();
        try
        {
            _central.StopScan();
            foreach (var p in _peripherals.Values)
                _central.CancelPeripheralConnection(p);
            _peripherals.Clear();
            _central.Dispose();
        }
        catch { }
        _queue.Dispose();
    }

    sealed class CentralDelegate(MacBleCentral owner) : CBCentralManagerDelegate
    {
        public override void UpdatedState(CBCentralManager central)
        {
            try { owner.OnUpdatedState(); }
            catch (Exception ex) { Log.Warn($"ble: state callback: {ex.Message}"); }
        }

        public override void DiscoveredPeripheral(CBCentralManager central, CBPeripheral peripheral, NSDictionary advertisementData, NSNumber RSSI)
        {
            try { owner.OnDiscoveredPeripheral(peripheral, advertisementData, RSSI); }
            catch (Exception ex) { Log.Warn($"ble: discover callback: {ex.Message}"); }
        }

        public override void ConnectedPeripheral(CBCentralManager central, CBPeripheral peripheral)
        {
            try { owner.OnConnectedPeripheral(peripheral); }
            catch (Exception ex) { Log.Warn($"ble: connect callback: {ex.Message}"); }
        }

        public override void DisconnectedPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnDisconnectedPeripheral(peripheral, error); }
            catch (Exception ex) { Log.Warn($"ble: disconnect callback: {ex.Message}"); }
        }

        public override void FailedToConnectPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnFailedToConnectPeripheral(peripheral, error); }
            catch (Exception ex) { Log.Warn($"ble: failed-connect callback: {ex.Message}"); }
        }
    }
}
