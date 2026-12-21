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
/// - retrievePeripherals by saved CoreBluetooth UUID (with periodic duty-cycled find scans only while a wanted
///   peripheral is not yet cached by CoreBluetooth);
/// - persistent pending connect (never cancelled while the consumer wants the link, so sleeping/rebooting Clicks
///   reconnect as soon as they wake), with optional backoff delay after a failed GATT setup;
/// - independent user discovery scan classifying FTMS 0x1826, Cycling Power 0x1818, CSC 0x1816, and Zwift 0x094A (0x0A/0x0B).
/// </summary>
sealed class MacBleCentral : IDisposable
{
    static readonly TimeSpan FindScanOn = TimeSpan.FromSeconds(15);
    static readonly TimeSpan FindScanPause = TimeSpan.FromSeconds(10);

    readonly DispatchQueue _queue = new("trainerbridge.ble");
    readonly CentralDelegate _delegate;
    readonly CBCentralManager _central;

    readonly object _gate = new();
    readonly List<IMacBleConsumer> _consumers = new();
    readonly Dictionary<Guid, CBPeripheral> _peripherals = new(); // strong refs required by CoreBluetooth (accessed on _queue)
    readonly Dictionary<Guid, DiscoveredMacDevice> _scanResults = new();
    readonly Dictionary<Guid, CancellationTokenSource> _reconnectTimers = new(); // accessed on _queue
    readonly HashSet<Guid> _missingLogged = new(); // accessed on _queue

    Action<DiscoveredMacDevice>? _discoveryCallback;
    (TimeSpan Duration, Action<DiscoveredMacDevice>? Callback)? _pendingDiscovery;
    CancellationTokenSource? _discoveryStopCts;
    CancellationTokenSource? _findPhaseCts;
    bool _discoveryActive;
    bool _findScanActive;
    bool _centralScanning;
    bool _isScanning;
    bool _isDiscoveryScanning;
    int _disposed;
    int _queueThreadId;

    public MacBleCentral()
    {
        _delegate = new CentralDelegate(this);
        _central = new CBCentralManager(_delegate, _queue);
    }

    public CBManagerState State => _central.State;
    public bool IsScanning { get { lock (_gate) return _isScanning; } }
    public bool IsDiscoveryScanning { get { lock (_gate) return _isDiscoveryScanning; } }

    public void Dispatch(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _queue.DispatchAsync(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                _queueThreadId = Environment.CurrentManagedThreadId;
                try { action(); }
                catch (Exception ex) { Log.Warn($"ble: {ex.Message}"); }
                finally { _queueThreadId = 0; }
            });
        }
        catch (ObjectDisposedException) { }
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
        Dispatch(() =>
        {
            if (consumer.PeripheralId is { } id)
            {
                bool stillUsed;
                lock (_gate) stillUsed = _consumers.Any(c => c.PeripheralId == id);
                if (!stillUsed)
                {
                    CancelReconnectTimerOnQueue(id);
                    _missingLogged.Remove(id);
                    if (_peripherals.TryGetValue(id, out var p))
                    {
                        p.WeakDelegate = null;
                        _central.CancelPeripheralConnection(p);
                        _peripherals.Remove(id);
                    }
                }
            }
            UpdateFindLoopOnQueue();
        });
    }

    /// <summary>Ensures a pending CoreBluetooth connection is open for <paramref name="consumer"/>.</summary>
    public void EnsureConnected(IMacBleConsumer consumer) => Dispatch(() =>
    {
        if (_central.State != CBManagerState.PoweredOn || !consumer.Wanted) return;
        if (consumer.PeripheralId is { } id) CancelReconnectTimerOnQueue(id);
        AttachAndConnect(consumer);
    });

    /// <summary>Cancels the connection so the peripheral (e.g. left Click when MyWhoosh is closed) can sleep.</summary>
    public void Disconnect(IMacBleConsumer consumer) => Dispatch(() =>
    {
        if (consumer.PeripheralId is { } id)
        {
            bool otherWanted;
            lock (_gate) otherWanted = _consumers.Any(c => !ReferenceEquals(c, consumer) && c.PeripheralId == id && c.Wanted);
            if (!otherWanted)
            {
                CancelReconnectTimerOnQueue(id);
                if (_peripherals.TryGetValue(id, out var p))
                    _central.CancelPeripheralConnection(p);
            }
        }
        UpdateFindLoopOnQueue();
    });

    /// <summary>
    /// Forces a fresh CoreBluetooth connection, optionally waiting <paramref name="delay"/> before re-arming
    /// <c>ConnectPeripheral</c> (used for backoff after failed GATT setup, silent-link watchdogs, and stall recovery).
    /// </summary>
    public void ForceReconnect(IMacBleConsumer consumer, TimeSpan delay = default) => Dispatch(() =>
    {
        if (_central.State != CBManagerState.PoweredOn || consumer.PeripheralId is not { } id) return;
        CancelReconnectTimerOnQueue(id);

        if (delay <= TimeSpan.Zero)
        {
            if (_peripherals.TryGetValue(id, out var p))
            {
                _central.CancelPeripheralConnection(p);
                if (consumer.Wanted) _central.ConnectPeripheral(p);
            }
            else if (consumer.Wanted)
            {
                AttachAndConnect(consumer);
            }
            return;
        }

        ScheduleReconnectOnQueue(id, delay);
        if (_peripherals.TryGetValue(id, out var existing))
            _central.CancelPeripheralConnection(existing);
    });

    /// <summary>
    /// Runs a bounded user discovery scan for FTMS trainers, Zwift Clicks (0x094A: 0x0A right, 0x0B left), power meters,
    /// and cadence sensors. Independent of any background find scan for uncached saved peripherals.
    /// </summary>
    public void StartDiscoveryScan(TimeSpan duration, Action<DiscoveredMacDevice>? onFound = null) => Dispatch(() =>
    {
        if (_central.State is CBManagerState.Unknown or CBManagerState.Resetting)
        {
            Log.Info($"ble: Bluetooth state is {_central.State}; deferring discovery scan until PoweredOn");
            _pendingDiscovery = (duration, onFound);
            lock (_gate) _isDiscoveryScanning = true;
            return;
        }
        if (_central.State != CBManagerState.PoweredOn)
        {
            Log.Warn($"ble: cannot scan while Bluetooth state is {_central.State}");
            lock (_gate) _isDiscoveryScanning = false;
            return;
        }
        StartDiscoveryScanOnQueue(duration, onFound);
    });

    void StartDiscoveryScanOnQueue(TimeSpan duration, Action<DiscoveredMacDevice>? onFound)
    {
        _pendingDiscovery = null;
        _discoveryStopCts?.Cancel();
        _discoveryStopCts?.Dispose();
        var cts = _discoveryStopCts = new CancellationTokenSource();

        lock (_gate)
        {
            _scanResults.Clear();
            _discoveryCallback = onFound;
            _isDiscoveryScanning = true;
        }
        _discoveryActive = true;

        // Restart scan if already scanning for a missing peripheral so CoreBluetooth delivers fresh advertisements
        // despite AllowDuplicatesKey = false.
        if (_centralScanning)
        {
            _central.StopScan();
            _centralScanning = false;
        }
        UpdateScanningStateOnQueue($"discovery ({duration.TotalSeconds:0} s)");

        _ = Task.Delay(duration, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Dispatch(() => StopDiscoveryScanOnQueue("timeout"));
        }, TaskScheduler.Default);
    }

    public void StopDiscoveryScan(string reason = "stopped") => Dispatch(() => StopDiscoveryScanOnQueue(reason));

    public IReadOnlyList<DiscoveredMacDevice> LastScanResults
    {
        get { lock (_gate) return _scanResults.Values.ToList(); }
    }

    void StopDiscoveryScanOnQueue(string reason)
    {
        _pendingDiscovery = null;
        _discoveryStopCts?.Cancel();
        _discoveryStopCts?.Dispose();
        _discoveryStopCts = null;
        bool wasActive = _discoveryActive;
        _discoveryActive = false;
        lock (_gate)
        {
            _discoveryCallback = null;
            _isDiscoveryScanning = false;
        }
        if (wasActive)
            Log.Info($"ble: discovery scan stopped ({reason})");
        UpdateScanningStateOnQueue($"discovery {reason}");
    }

    void AttachAndConnect(IMacBleConsumer consumer)
    {
        if (consumer.PeripheralId is not { } id) return;
        if (_reconnectTimers.ContainsKey(id)) return;
        if (!_peripherals.TryGetValue(id, out var p))
        {
            var found = _central.RetrievePeripheralsWithIdentifiers(new NSUuid(id.ToString()));
            if (found is { Length: > 0 })
            {
                p = found[0];
                _peripherals[id] = p;
                _missingLogged.Remove(id);
                Log.Info($"{consumer.Label}: retrieved peripheral {p.Name ?? id.ToString()} ({id})");
            }
            else
            {
                if (_missingLogged.Add(id))
                    Log.Info($"{consumer.Label}: peripheral {id} not cached yet; scanning periodically until it advertises");
                UpdateFindLoopOnQueue();
                return;
            }
        }
        if (p.State == CBPeripheralState.Disconnected)
            _central.ConnectPeripheral(p);
    }

    void ScheduleReconnectOnQueue(Guid id, TimeSpan delay)
    {
        CancelReconnectTimerOnQueue(id);
        var cts = new CancellationTokenSource();
        _reconnectTimers[id] = cts;
        _ = Task.Delay(delay, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Dispatch(() =>
            {
                if (!_reconnectTimers.TryGetValue(id, out var cur) || !ReferenceEquals(cur, cts)) return;
                _reconnectTimers.Remove(id);
                cts.Dispose();
                if (_central.State != CBManagerState.PoweredOn) return;
                IMacBleConsumer[] wanted;
                lock (_gate) wanted = _consumers.Where(c => c.PeripheralId == id && c.Wanted).ToArray();
                foreach (var c in wanted) AttachAndConnect(c);
            });
        }, TaskScheduler.Default);
    }

    void CancelReconnectTimerOnQueue(Guid id)
    {
        if (_reconnectTimers.Remove(id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    bool HasMissingWantedConsumersOnQueue()
    {
        lock (_gate)
        {
            foreach (var c in _consumers)
            {
                if (c.Wanted && c.PeripheralId is { } id && !_peripherals.ContainsKey(id))
                    return true;
            }
        }
        return false;
    }

    void UpdateFindLoopOnQueue()
    {
        if (_central.State != CBManagerState.PoweredOn || !HasMissingWantedConsumersOnQueue())
        {
            StopFindLoopOnQueue("no uncached devices");
            return;
        }
        if (_findPhaseCts is null)
            StartFindCycleOnQueue();
    }

    void StartFindCycleOnQueue()
    {
        if (_central.State != CBManagerState.PoweredOn) { StopFindLoopOnQueue("bluetooth off"); return; }

        // First re-check CoreBluetooth's cache in case a peripheral appeared since the last attempt.
        List<IMacBleConsumer> missing;
        lock (_gate)
            missing = _consumers.Where(c => c.Wanted && c.PeripheralId is { } id && !_peripherals.ContainsKey(id)).ToList();

        foreach (var c in missing)
        {
            var id = c.PeripheralId!.Value;
            var found = _central.RetrievePeripheralsWithIdentifiers(new NSUuid(id.ToString()));
            if (found is { Length: > 0 })
            {
                var p = found[0];
                _peripherals[id] = p;
                _missingLogged.Remove(id);
                Log.Info($"{c.Label}: retrieved peripheral {p.Name ?? id.ToString()} ({id})");
                if (!_reconnectTimers.ContainsKey(id) && p.State == CBPeripheralState.Disconnected)
                    _central.ConnectPeripheral(p);
            }
        }

        if (!HasMissingWantedConsumersOnQueue())
        {
            StopFindLoopOnQueue("all wanted devices cached");
            return;
        }

        _findPhaseCts?.Cancel();
        _findPhaseCts?.Dispose();
        var cts = _findPhaseCts = new CancellationTokenSource();

        _findScanActive = true;
        UpdateScanningStateOnQueue("find uncached device");

        _ = Task.Delay(FindScanOn, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Dispatch(() =>
            {
                if (!ReferenceEquals(_findPhaseCts, cts)) return;
                _findScanActive = false;
                UpdateScanningStateOnQueue("find pause");
                if (_central.State != CBManagerState.PoweredOn || !HasMissingWantedConsumersOnQueue())
                {
                    StopFindLoopOnQueue("no uncached devices");
                    return;
                }
                _ = Task.Delay(FindScanPause, cts.Token).ContinueWith(t2 =>
                {
                    if (t2.IsCanceled) return;
                    Dispatch(() =>
                    {
                        if (!ReferenceEquals(_findPhaseCts, cts)) return;
                        StartFindCycleOnQueue();
                    });
                }, TaskScheduler.Default);
            });
        }, TaskScheduler.Default);
    }

    void StopFindLoopOnQueue(string reason)
    {
        _findPhaseCts?.Cancel();
        _findPhaseCts?.Dispose();
        _findPhaseCts = null;
        if (_findScanActive)
        {
            _findScanActive = false;
            UpdateScanningStateOnQueue(reason);
        }
    }

    void UpdateScanningStateOnQueue(string reason)
    {
        bool wantScan = _central.State == CBManagerState.PoweredOn && (_discoveryActive || _findScanActive);
        if (wantScan && !_centralScanning)
        {
            _centralScanning = true;
            lock (_gate) _isScanning = true;
            Log.Info($"ble: scanning ({reason})");
            _central.ScanForPeripherals((CBUUID[]?)null, new PeripheralScanningOptions { AllowDuplicatesKey = false });
        }
        else if (!wantScan && _centralScanning)
        {
            _centralScanning = false;
            lock (_gate) _isScanning = false;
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
            UpdateFindLoopOnQueue();
            if (_pendingDiscovery is { } pending)
                StartDiscoveryScanOnQueue(pending.Duration, pending.Callback);
        }
        else
        {
            if (st is not (CBManagerState.Unknown or CBManagerState.Resetting))
                StopDiscoveryScanOnQueue($"bluetooth {st}");
            StopFindLoopOnQueue($"bluetooth {st}");
            foreach (var cts in _reconnectTimers.Values) { cts.Cancel(); cts.Dispose(); }
            _reconnectTimers.Clear();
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
            bool newlyCached = !_peripherals.ContainsKey(id);
            _peripherals[id] = peripheral;
            _missingLogged.Remove(id);
            if (newlyCached)
                Log.Info($"{matching[0].Label}: found peripheral {peripheral.Name ?? id.ToString()} ({id})");
            if (!_reconnectTimers.ContainsKey(id))
            {
                foreach (var c in matching)
                {
                    if (c.Wanted && peripheral.State == CBPeripheralState.Disconnected)
                    {
                        _central.ConnectPeripheral(peripheral);
                        break;
                    }
                }
            }
            if (newlyCached && !HasMissingWantedConsumersOnQueue())
                StopFindLoopOnQueue("all wanted devices found");
        }

        if (!_discoveryActive) return;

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
            cb = _discoveryCallback;
        }
        if (isNew)
            Log.Info($"ble: discovered {DeviceScan.Describe(kind)} \"{name}\" ({dev.UuidString}, {dev.Rssi} dBm)");

        cb?.Invoke(dev);
    }

    void OnConnectedPeripheral(CBPeripheral peripheral)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;
        CancelReconnectTimerOnQueue(id);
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

        // Persistent pending connect: re-arm ConnectPeripheral immediately whenever a consumer still wants this device,
        // unless a backoff reconnect timer is already scheduled for it.
        if (_central.State == CBManagerState.PoweredOn && !_reconnectTimers.ContainsKey(id) && matching.Any(c => c.Wanted))
            _central.ConnectPeripheral(peripheral);
    }

    void OnFailedToConnectPeripheral(CBPeripheral peripheral, NSError? error)
    {
        if (BleUuid.FromNSUuid(peripheral.Identifier) is not { } id) return;
        IMacBleConsumer[] matching;
        lock (_gate) matching = _consumers.Where(c => c.PeripheralId == id).ToArray();
        foreach (var c in matching) c.OnFailedToConnect(peripheral, error);

        if (_central.State == CBManagerState.PoweredOn && !_reconnectTimers.ContainsKey(id) && matching.Any(c => c.Wanted))
            ScheduleReconnectOnQueue(id, TimeSpan.FromSeconds(1));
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

    void DisposeOnQueue()
    {
        _discoveryStopCts?.Cancel();
        _discoveryStopCts?.Dispose();
        _discoveryStopCts = null;
        _findPhaseCts?.Cancel();
        _findPhaseCts?.Dispose();
        _findPhaseCts = null;
        foreach (var cts in _reconnectTimers.Values) { cts.Cancel(); cts.Dispose(); }
        _reconnectTimers.Clear();
        _pendingDiscovery = null;
        _discoveryActive = false;
        _findScanActive = false;
        _centralScanning = false;
        lock (_gate)
        {
            _isScanning = false;
            _isDiscoveryScanning = false;
            _discoveryCallback = null;
        }
        try
        {
            _central.StopScan();
            foreach (var p in _peripherals.Values)
            {
                p.WeakDelegate = null;
                _central.CancelPeripheralConnection(p);
            }
            _peripherals.Clear();
            _central.WeakDelegate = null;
            _central.Dispose();
        }
        catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            if (_queueThreadId == Environment.CurrentManagedThreadId)
                DisposeOnQueue();
            else
                _queue.DispatchSync(DisposeOnQueue);
        }
        catch { }
        _queue.Dispose();
    }

    sealed class CentralDelegate(MacBleCentral owner) : CBCentralManagerDelegate
    {
        void Run(Action fn, string tag)
        {
            if (Volatile.Read(ref owner._disposed) != 0) return;
            owner._queueThreadId = Environment.CurrentManagedThreadId;
            try { fn(); }
            catch (Exception ex) { Log.Warn($"ble: {tag} callback: {ex.Message}"); }
            finally { owner._queueThreadId = 0; }
        }

        public override void UpdatedState(CBCentralManager central) =>
            Run(owner.OnUpdatedState, "state");

        public override void DiscoveredPeripheral(CBCentralManager central, CBPeripheral peripheral, NSDictionary advertisementData, NSNumber RSSI) =>
            Run(() => owner.OnDiscoveredPeripheral(peripheral, advertisementData, RSSI), "discover");

        public override void ConnectedPeripheral(CBCentralManager central, CBPeripheral peripheral) =>
            Run(() => owner.OnConnectedPeripheral(peripheral), "connect");

        public override void DisconnectedPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error) =>
            Run(() => owner.OnDisconnectedPeripheral(peripheral, error), "disconnect");

        public override void FailedToConnectPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error) =>
            Run(() => owner.OnFailedToConnectPeripheral(peripheral, error), "failed-connect");
    }
}
