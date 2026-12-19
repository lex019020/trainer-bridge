using System.Diagnostics;
using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Ble;

/// <summary>
/// Zwift Click v2 puck (right or left) over CoreBluetooth.
/// Matches Windows ClickClient semantics (handshake, optional InitGet, ClickEdgeDetector, LeftUnlockCheck, VouchedWhen,
/// UnlockHelper, ConnectWhen, and proper RestWhen pause handling) plus the macOS persistent pending connect and the
/// left-puck silent-link watchdog (>30 s without frames).
/// </summary>
sealed class MacClickDevice : IClickDevice, IMacBleConsumer
{
    readonly MacBleCentral _ble;
    readonly PeripheralDelegate _delegate;
    readonly ClickSide _side;
    readonly string _tag;
    readonly ClickKeepAlive _keepAlive;
    readonly TimeSpan _keepAliveEvery;
    readonly ClickEdgeDetector _edges = new();
    readonly LeftUnlockCheck _unlock = new();

    CBPeripheral? _peripheral;
    CBCharacteristic? _asyncChar;
    CBCharacteristic? _syncTx;
    CBCharacteristic? _syncRx;
    CBCharacteristic? _batteryChar;

    int _subscribedCount;
    bool _handshakeSent;
    bool _batteryNotified;
    bool _resting;
    bool _undecidedLogged;
    ClickUnlock _unlockLogged;
    uint? _lastMap;
    int _getPage;

    volatile bool _ready;
    volatile bool _connected;
    volatile bool _disposed;
    bool _lastWanted = true;

    DateTime _connectedAt = DateTime.UtcNow;
    DateTime _lastPress = DateTime.MinValue;
    DateTime _lastAnyFrameUtc = DateTime.UtcNow;
    DateTime _plannedResetAt = DateTime.MinValue;
    int _totalFrames;

    string? _resolvedHelper;
    DateTime _helperLookedUtc;
    volatile bool _unlocking;

    public MacClickDevice(MacBleCentral ble, string address, ClickKeepAlive keepAlive, int keepAliveSeconds, ClickSide side = ClickSide.Right)
    {
        _ble = ble;
        _side = side;
        _tag = side == ClickSide.Left ? "click-left" : "click";
        _keepAlive = keepAlive;
        _keepAliveEvery = TimeSpan.FromSeconds(Math.Max(5, keepAliveSeconds));
        PeripheralId = BleUuid.ParsePeripheralId(address);
        _delegate = new PeripheralDelegate(this);
    }

    public string Label => _tag;
    public Guid? PeripheralId { get; }
    public bool Wanted => !_disposed && PeripheralId is not null && ConnectWhen();

    public bool IsReady => _ready;
    public bool IsConnected => _connected;
    public bool IsAvailable => _connected || (_ready && DateTime.UtcNow - _plannedResetAt < TimeSpan.FromSeconds(10));

    public int ResetsSent { get; private set; }
    public int ResetsRecovered { get; private set; }
    public int? BatteryPercent { get; private set; }
    public string BatterySource { get; private set; } = "";
    public DateTime BatteryUtc { get; private set; }

    public Func<bool> KeepAwakeWhen { get; set; } = () => true;
    public Func<bool> RestWhen { get; set; } = () => false;
    public Func<bool> VouchedWhen { get; set; } = () => false;
    public Func<bool> ConnectWhen { get; set; } = () => true;
    public string? UnlockHelper { get; set; } = "";
    public bool SendInitGet { get; set; }

    public ClickUnlock Unlock => _side == ClickSide.Left ? _unlock.Verdict(DateTime.UtcNow, VouchedWhen()) : ClickUnlock.Unknown;

    public event Action<bool>? ReadyChanged;
    public event Action<ClickButtons>? Pressed;
    public event Action<ClickButtons>? Released;

    public async Task RunAsync(CancellationToken ct)
    {
        if (PeripheralId is null)
        {
            Log.Info($"{_tag}: no CoreBluetooth UUID in config.json");
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return;
        }

        _lastWanted = Wanted;
        _ble.Register(this);
        var nextSimpleKeepAlive = DateTime.UtcNow + _keepAliveEvery;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(500, ct);
                var now = DateTime.UtcNow;

                bool wanted = ConnectWhen();
                if (wanted != _lastWanted)
                {
                    _lastWanted = wanted;
                    if (!wanted)
                    {
                        Log.Info($"{_tag}: not needed now, letting it sleep");
                        _ble.Disconnect(this);
                    }
                    else
                    {
                        Log.Info($"{_tag}: needed again, re-arming connect");
                        _ble.EnsureConnected(this);
                    }
                }
                if (!wanted) continue;

                bool left = _side == ClickSide.Left;

                // Silent-link watchdog (left puck sends 0x2A battery voltage every ~5 s; right puck is legitimately silent when idle).
                if (left && _connected && _totalFrames >= 5 && now - _lastAnyFrameUtc > TimeSpan.FromSeconds(30))
                {
                    Log.Warn($"{_tag}: silent for >30 s (stalled BLE link) — forcing reconnect");
                    _lastAnyFrameUtc = now;
                    _ble.ForceReconnect(this);
                    continue;
                }

                bool resetMode = _keepAlive is ClickKeepAlive.Reset or ClickKeepAlive.Auto;
                if (resetMode || _keepAlive == ClickKeepAlive.None)
                {
                    var unlock = left && _connected ? NoteUnlock(now) : ClickUnlock.Unknown;
                    if (!resetMode) continue;
                    if (!_connected)
                    {
                        if (_side == ClickSide.Right) _connectedAt = now;
                        continue;
                    }

                    var up = now - _connectedAt;
                    var latest = _keepAliveEvery + TimeSpan.FromSeconds(left ? 5 : 8);
                    if (up < _keepAliveEvery) continue;
                    if (now - _lastPress < TimeSpan.FromSeconds(2) && up < latest) continue;
                    if (_lastMap is { } held && held != 0xFFFFFFFF && up < latest + TimeSpan.FromSeconds(left ? 0 : 4)) continue;

                    if (!KeepAwakeWhen())
                    {
                        _resting = false;
                        if (_side == ClickSide.Right) _connectedAt = now;
                        continue;
                    }
                    if (RestWhen())
                    {
                        if (!_resting) Log.Info($"{_tag}: the left Click is connected and enabled: no keep-alive RESET while it stays so");
                        _resting = true;
                        continue;
                    }
                    if (_resting)
                    {
                        // Do NOT reset immediately mid-press: reset _connectedAt so the next tick waits for a 2 s pause / release.
                        _resting = false;
                        _connectedAt = now - _keepAliveEvery;
                        Log.Info($"{_tag}: the left Click is gone or not enabled: keep-alive RESET again");
                        continue;
                    }
                    if (left && _keepAlive == ClickKeepAlive.Auto)
                    {
                        if (unlock == ClickUnlock.Enabled) continue;
                        if (unlock == ClickUnlock.Unknown && _unlock.Up(now) < LeftUnlockCheck.DecideAt) continue;
                    }
                    SendReset($"up {up.TotalSeconds:0} s");
                }
                else if (_connected && now >= nextSimpleKeepAlive)
                {
                    nextSimpleKeepAlive = now + _keepAliveEvery;
                    switch (_keepAlive)
                    {
                        case ClickKeepAlive.Handshake:
                            WriteSyncRx(ZwiftClick.Handshake);
                            break;
                        case ClickKeepAlive.Get:
                            byte page = (byte)(_getPage++ % 8);
                            WriteSyncRx([0x00, 0x08, page]);
                            RequestBatteryRead();
                            break;
                        case ClickKeepAlive.BatteryRead:
                            RequestBatteryRead();
                            break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _ble.Unregister(this);
        }
    }

    /// <summary>Manual recovery from the menu bar: RESET if connected, otherwise force reconnect.</summary>
    public void ResetOrReconnect()
    {
        if (PeripheralId is null) return;
        if (_connected && _syncRx is not null) SendReset("manual reset");
        else _ble.ForceReconnect(this);
    }

    void SendReset(string why)
    {
        _connectedAt = _plannedResetAt = DateTime.UtcNow;
        ResetsSent++;
        WriteSyncRx([ZwiftClick.OpReset]);
        Log.Info($"{_tag}: {why}, RESET #{ResetsSent} sent");
    }

    void WriteSyncRx(byte[] data)
    {
        _ble.Dispatch(() =>
        {
            var p = _peripheral;
            var rx = _syncRx;
            if (p is null || rx is null) return;
            var type = rx.Properties.HasFlag(CBCharacteristicProperties.WriteWithoutResponse)
                ? CBCharacteristicWriteType.WithoutResponse
                : CBCharacteristicWriteType.WithResponse;
            p.WriteValue(NSData.FromArray(data), rx, type);
        });
    }

    void RequestBatteryRead()
    {
        _ble.Dispatch(() =>
        {
            if (_peripheral is { } p && _batteryChar is { } b) p.ReadValue(b);
        });
    }

    ClickUnlock NoteUnlock(DateTime now)
    {
        var u = _unlock.Verdict(now, VouchedWhen());
        var up = _unlock.Up(now);
        if (u != _unlockLogged)
        {
            _unlockLogged = u;
            _undecidedLogged = false;
            bool auto = _keepAlive == ClickKeepAlive.Auto;
            string what = u switch
            {
                ClickUnlock.Enabled when auto => ": no keep-alive RESET needed",
                ClickUnlock.NotEnabled when auto => $": RESET {_keepAliveEvery.TotalSeconds:0} s after each connection",
                _ => "",
            };
            string why = u == ClickUnlock.Enabled && _unlock.NoChallenge ? ", no challenge: vouched" : "";
            Log.Info($"{_tag}: {LeftUnlockCheck.Describe(u)} ({up.TotalSeconds:0} s after the handshake{why}){what}");
        }
        else if (u == ClickUnlock.Unknown && up >= LeftUnlockCheck.DecideAt && !_undecidedLogged)
        {
            _undecidedLogged = true;
            Log.Info($"{_tag}: no unlock challenge seen in {up.TotalSeconds:0} s: unlock not known{(_keepAlive == ClickKeepAlive.Auto ? ", keep-alive RESET as before" : "")}");
        }
        return u;
    }

    void SetBattery(int pct, string source, string detail)
    {
        bool fromService = source == "battery service";
        if (fromService && _batteryNotified) return;
        if (!fromService) _batteryNotified = true;
        if (pct != BatteryPercent || source != BatterySource)
            Log.Info($"{_tag}: battery {pct} % from {source}{detail}");
        BatteryPercent = pct;
        BatterySource = source;
        BatteryUtc = DateTime.UtcNow;
    }

    // ------------------------------------------------------------------ IMacBleConsumer (on BLE queue)

    public void OnConnected(CBPeripheral peripheral)
    {
        var now = DateTime.UtcNow;
        _peripheral = peripheral;
        _asyncChar = null;
        _syncTx = null;
        _syncRx = null;
        _batteryChar = null;
        _subscribedCount = 0;
        _handshakeSent = false;
        _lastMap = null;
        _totalFrames = 0;
        _lastAnyFrameUtc = now;
        _connectedAt = now;

        if (now - _plannedResetAt < TimeSpan.FromSeconds(30))
        {
            ResetsRecovered++;
            Log.Info($"{_tag}: back after RESET in {(now - _plannedResetAt).TotalSeconds:0.0} s ({ResetsRecovered}/{ResetsSent})");
            _plannedResetAt = DateTime.MinValue;
        }
        else
        {
            Log.Info($"{_tag}: connected");
        }

        peripheral.Delegate = _delegate;
        peripheral.DiscoverServices([
            BleUuid.ToCbuuid(ZwiftClick.Service),
            BleUuid.ToCbuuid(ZwiftClick.ServiceAlt),
            BleUuid.ToCbuuid(BleUuid.BatteryService),
        ]);
    }

    public void OnDisconnected(CBPeripheral peripheral, NSError? error)
    {
        _connected = false;
        _asyncChar = null;
        _syncTx = null;
        _syncRx = null;
        _batteryChar = null;
        _handshakeSent = false;
        if (_edges.Reset() is var held && held != ClickButtons.None)
            RaiseReleased(held);

        bool planned = DateTime.UtcNow - _plannedResetAt < TimeSpan.FromSeconds(12);
        if (!planned)
            Log.Info($"{_tag}: asleep/disconnected ({error?.LocalizedDescription ?? "clean"})");
    }

    public void OnFailedToConnect(CBPeripheral peripheral, NSError? error)
    {
        _connected = false;
        Log.Warn($"{_tag}: failed to connect ({error?.LocalizedDescription ?? "?"}) — retrying");
    }

    public void OnBluetoothUnavailable()
    {
        _connected = false;
        if (_edges.Reset() is var held && held != ClickButtons.None)
            RaiseReleased(held);
        if (_ready)
        {
            _ready = false;
            try { ReadyChanged?.Invoke(false); } catch { }
        }
    }

    // ------------------------------------------------------------------ CBPeripheralDelegate handlers

    void OnDiscoveredService(CBPeripheral peripheral, NSError? error)
    {
        if (error is not null || peripheral.Services is null) return;
        foreach (var s in peripheral.Services)
        {
            var g = BleUuid.ToGuid(s.UUID);
            if (g == ZwiftClick.Service || g == ZwiftClick.ServiceAlt)
            {
                peripheral.DiscoverCharacteristics([
                    BleUuid.ToCbuuid(ZwiftClick.Async),
                    BleUuid.ToCbuuid(ZwiftClick.SyncRx),
                    BleUuid.ToCbuuid(ZwiftClick.SyncTx),
                ], s);
            }
            else if (g == BleUuid.BatteryService)
            {
                peripheral.DiscoverCharacteristics([BleUuid.ToCbuuid(BleUuid.BatteryLevel)], s);
            }
        }
    }

    void OnDiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
    {
        if (error is not null || service.Characteristics is null) return;
        foreach (var c in service.Characteristics)
        {
            var g = BleUuid.ToGuid(c.UUID);
            if (g == ZwiftClick.Async) { _asyncChar = c; peripheral.SetNotifyValue(true, c); }
            else if (g == ZwiftClick.SyncTx) { _syncTx = c; peripheral.SetNotifyValue(true, c); }
            else if (g == ZwiftClick.SyncRx) { _syncRx = c; }
            else if (g == BleUuid.BatteryLevel) { _batteryChar = c; peripheral.ReadValue(c); }
        }
    }

    void OnUpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
    {
        if (error is not null)
        {
            Log.Warn($"{_tag}: notify error on {BleUuid.Short(characteristic.UUID)}: {error.LocalizedDescription}");
            return;
        }
        var g = BleUuid.ToGuid(characteristic.UUID);
        if (g != ZwiftClick.Async && g != ZwiftClick.SyncTx) return;
        _subscribedCount++;
        if (_subscribedCount >= 2 && !_handshakeSent && _syncRx is { } rx)
        {
            _handshakeSent = true;
            if (_edges.Reset() is var held && held != ClickButtons.None) RaiseReleased(held);
            _lastMap = null;
            var now = DateTime.UtcNow;
            _unlock.Start(now);
            _unlockLogged = ClickUnlock.Unknown;
            _undecidedLogged = false;
            _connectedAt = _lastAnyFrameUtc = now;

            var writeType = rx.Properties.HasFlag(CBCharacteristicProperties.WriteWithoutResponse)
                ? CBCharacteristicWriteType.WithoutResponse
                : CBCharacteristicWriteType.WithResponse;
            peripheral.WriteValue(NSData.FromArray(ZwiftClick.Handshake), rx, writeType);
            Log.Info($"{_tag}: handshake sent");
            if (ZwiftClick.InitGetFor(SendInitGet) is { } initGet)
            {
                peripheral.WriteValue(NSData.FromArray(initGet), rx, writeType);
                Log.Info($"{_tag}: init GET sent");
            }

            _connected = true;
            bool firstReady = !_ready;
            _ready = true;
            if (firstReady)
            {
                try { ReadyChanged?.Invoke(true); }
                catch (Exception ex) { Log.Warn($"{_tag}: ReadyChanged: {ex.Message}"); }
            }
        }
    }

    void OnUpdatedValue(CBCharacteristic characteristic, NSError? error)
    {
        if (error is not null)
        {
            Log.Warn($"{_tag}: value error on {BleUuid.Short(characteristic.UUID)}: {error.LocalizedDescription}");
            return;
        }
        var b = BleUuid.ToBytes(characteristic.Value);
        if (b.Length == 0) return;

        if (BleUuid.ToGuid(characteristic.UUID) == BleUuid.BatteryLevel)
        {
            SetBattery(b[0], "battery service", $" [{Log.Hex(b)}]");
            return;
        }

        var now = DateTime.UtcNow;
        _lastAnyFrameUtc = now;
        _totalFrames++;

        if (ZwiftClick.ButtonMap(b) is { } map)
        {
            _unlock.ButtonFrame(now);
            if (map != 0xFFFFFFFF) _lastPress = now;
            _lastMap = map;
            var rising = _edges.Feed(ZwiftClick.Pressed(map, _side));
            if (_edges.Released != ClickButtons.None) RaiseReleased(_edges.Released);
            if (rising != ClickButtons.None) RaisePressed(rising);
            return;
        }
        if (ZwiftClick.Battery(b) is { } pct)
        {
            SetBattery(pct, "0x19 notification", $" [{Log.Hex(b)}]");
            return;
        }
        if (ZwiftClick.IsHandshakeReply(b))
        {
            Log.Info($"{_tag}: handshake reply [{Log.Hex(b)}]");
            return;
        }
        if (ZwiftClick.IsLock(b))
        {
            _unlock.Lock();
            Log.Info($"{_tag}: LOCKED {(now - _connectedAt).TotalSeconds:0.0} s after it connected");
            if (_keepAlive == ClickKeepAlive.Auto && KeepAwakeWhen())
                SendReset("locked");
            return;
        }
        if (ZwiftClick.IsChallenge(b))
        {
            _unlock.Challenge(now);
            string at = $"{_unlock.Up(now).TotalSeconds:0.0} s after the handshake";
            if (ResolveHelper() is { } helper && KeepAwakeWhen())
            {
                Log.Info($"{_tag}: unlock challenge {at}: asking the unlock helper");
                TryHelperUnlock(helper, b);
            }
            else
            {
                Log.Info($"{_tag}: unlock challenge {at} (no helper; ignored)");
            }
            return;
        }
        if (b[0] == ZwiftClick.OpDeviceInfo || b[0] == ZwiftClick.OpEmpty) return;
        if (ZwiftClick.Status(b) is not null) return;
        Log.Info($"{_tag}: frame on {BleUuid.Short(characteristic.UUID)} [{Log.Hex(b)}]");
    }

    void RaisePressed(ClickButtons buttons)
    {
        try { Pressed?.Invoke(buttons); }
        catch (Exception ex) { Log.Warn($"{_tag}: Pressed handler: {ex.Message}"); }
    }

    void RaiseReleased(ClickButtons buttons)
    {
        try { Released?.Invoke(buttons); }
        catch (Exception ex) { Log.Warn($"{_tag}: Released handler: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ Optional external unlock helper

    string? ResolveHelper()
    {
        if (UnlockHelper is null) return null;
        if (_resolvedHelper is not null && File.Exists(_resolvedHelper)) return _resolvedHelper;
        var now = DateTime.UtcNow;
        if (now - _helperLookedUtc < TimeSpan.FromSeconds(10)) return _resolvedHelper = null;
        _helperLookedUtc = now;
        var found = UnlockHelperFile.Find(UnlockHelper, AppContext.BaseDirectory);
        if (found is not null) Log.Info($"{_tag}: unlock helper {Path.GetFileName(found)}");
        return _resolvedHelper = found;
    }

    void TryHelperUnlock(string helper, byte[] challengeFrame)
    {
        if (_unlocking) return;
        _unlocking = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var reply = await RunHelperAsync(helper, Convert.ToHexString(challengeFrame).ToLowerInvariant());
                if (reply is null || reply.Length == 0) { Log.Warn($"{_tag}: unlock helper returned nothing"); return; }
                WriteSyncRx(reply);
                Log.Info($"{_tag}: unlock reply written ({reply.Length} B)");
            }
            catch (Exception ex) { Log.Warn($"{_tag}: unlock helper: {ex.Message}"); }
            finally { _unlocking = false; }
        });
    }

    static async Task<byte[]?> RunHelperAsync(string helper, string challengeHex)
    {
        var psi = new ProcessStartInfo(helper)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(helper) ?? ".",
        };
        psi.ArgumentList.Add("sign");
        psi.ArgumentList.Add(challengeHex);
        using var p = Process.Start(psi);
        if (p is null) return null;
        var stdout = p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
        if (p.ExitCode != 0) return null;
        try { return Convert.FromHexString((await stdout).Trim()); } catch { return null; }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _connected = false;
        _ble.Unregister(this);
        if (_edges.Reset() is var held && held != ClickButtons.None) RaiseReleased(held);
        return ValueTask.CompletedTask;
    }

    sealed class PeripheralDelegate(MacClickDevice owner) : CBPeripheralDelegate
    {
        public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
        {
            try { owner.OnDiscoveredService(peripheral, error); }
            catch (Exception ex) { Log.Warn($"{owner._tag}: service callback: {ex.Message}"); }
        }

        public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
        {
            try { owner.OnDiscoveredCharacteristics(peripheral, service, error); }
            catch (Exception ex) { Log.Warn($"{owner._tag}: char callback: {ex.Message}"); }
        }

        public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedNotificationState(peripheral, characteristic, error); }
            catch (Exception ex) { Log.Warn($"{owner._tag}: notify callback: {ex.Message}"); }
        }

        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            try { owner.OnUpdatedValue(characteristic, error); }
            catch (Exception ex) { Log.Warn($"{owner._tag}: value callback: {ex.Message}"); }
        }
    }
}
