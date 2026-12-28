using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using System.Diagnostics;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ble;

/// <summary>
/// A Zwift Click v2 puck: handshake, button press events, reconnect when it wakes up again. The left puck stops sending
/// presses about 50 s after it connects unless the Zwift app has enabled it (until a RESET): the keep-alive RESET comes
/// before that. With <see cref="ClickKeepAlive.Auto"/> the left puck's frames tell first whether it is enabled
/// (<see cref="LeftUnlockCheck"/>): then it gets no RESET at all. A lock frame (other firmware) can be answered with a
/// RESET at once (<see cref="ResetOnLock"/>, and always in Auto).
/// </summary>
sealed class ClickClient : BleLink, IClickDevice
{
    readonly ClickSide _side;
    readonly string _tag;
    readonly ClickKeepAlive _keepAlive;
    readonly TimeSpan _keepAliveEvery;
    readonly bool _verbose;
    readonly ClickEdgeDetector _edges = new();
    readonly LeftUnlockCheck _unlock = new();
    ClickUnlock _unlockLogged;
    bool _resting;
    GattDeviceService? _svc;
    GattDeviceService? _battery;
    Dictionary<Guid, GattCharacteristic> _ch = new();
    CancellationTokenSource? _keepAliveCts;
    uint? _lastMap;
    int _getPage;

    // The puck switches itself off after 66 s without presses. Keep the session open through that: Windows
    // reconnects it by itself within a second of the next press (GattSession.MaintainConnection), whereas a fresh
    // connection to a puck that just woke up often failed. The link is only rebuilt if re-subscribing fails.
    protected override TimeSpan DisconnectGrace => TimeSpan.FromHours(24);

    DateTime _lastActivity = DateTime.UtcNow;
    DateTime _connectedAt = DateTime.UtcNow;
    DateTime _lastPress = DateTime.MinValue;
    DateTime _plannedResetAt = DateTime.MinValue;

    /// <summary>Connected, or reconnecting after a keep-alive RESET (the overlay keeps it green then).</summary>
    public bool IsAvailable => IsConnected || (IsReady && DateTime.UtcNow - _plannedResetAt < TimeSpan.FromSeconds(10));

    /// <summary>Keep-alive RESETs sent and how many of them the puck came back from.</summary>
    public int ResetsSent { get; private set; }
    public int ResetsRecovered { get; private set; }

    public ClickClient(string address, ClickKeepAlive keepAlive, int keepAliveSeconds, bool verbose, ClickSide side = ClickSide.Right)
        : base(side == ClickSide.Left ? "click-left" : "click", address, waitForAdvertisement: true)
    {
        _side = side;
        _tag = side == ClickSide.Left ? "click-left" : "click";
        _keepAlive = keepAlive;
        _keepAliveEvery = TimeSpan.FromSeconds(Math.Max(5, keepAliveSeconds));
        _verbose = verbose;
    }

    /// <summary>The keep-alive RESET only runs while this says so (the bridge: while MyWhoosh is connected).</summary>
    public Func<bool> KeepAwakeWhen { get; set; } = () => true;

    /// <summary>
    /// While this says so the keep-alive RESET is not needed (the right puck: while the left one is connected and
    /// enabled, the right one does not sleep); when it stops, the RESET comes at the next pause in the presses.
    /// </summary>
    public Func<bool> RestWhen { get; set; } = () => false;

    /// <summary>While this says so a RESET that is due waits (see <see cref="IClickDevice.ResetWaitsWhen"/>).</summary>
    public Func<TimeSpan, bool> ResetWaitsWhen { get; set; } = _ => false;

    /// <summary>What the left puck's frames say about its Zwift unlock on this connection (always Unknown on the right one).</summary>
    public ClickUnlock Unlock => _side == ClickSide.Left ? _unlock.Verdict(DateTime.UtcNow, VouchedWhen()) : ClickUnlock.Unknown;

    /// <summary>A pairing the bridge trusts vouches for the left puck (see <see cref="IClickDevice.VouchedWhen"/>).</summary>
    public Func<bool> VouchedWhen { get; set; } = () => false;

    /// <summary>
    /// False: the puck is let go so that it can fall asleep (the left one while MyWhoosh is not around: connected, it never
    /// sleeps); true again: it is connected when it advertises (a press wakes it).
    /// </summary>
    public Func<bool> ConnectWhen { get; set; } = () => true;
    protected override bool Wanted => ConnectWhen();

    /// <summary>Answer a lock (the left puck stopped sending presses) with a RESET at once.</summary>
    public bool ResetOnLock { get; set; }

    /// <summary>Optional external responder for the puck's unlock challenge (see <see cref="IClickDevice.UnlockHelper"/>).</summary>
    public string? UnlockHelper { get; set; } = "";
    /// <summary>Log every frame in words with the time since the puck connected (test command).</summary>
    public bool LogFrames { get; set; }
    /// <summary>After the handshake, send the init GET write the official app sends (00 08 80 08).</summary>
    public bool SendInitGet { get; set; }
    /// <summary>Locks seen (left puck).</summary>
    public int Locks { get; private set; }

    /// <summary>Raw frames to write to sync RX once after each handshake (test command).</summary>
    public List<byte[]> SendAfterHandshake { get; } = new();

    public event Action<ClickButtons>? Pressed;
    /// <summary>Buttons let go (also raised for held buttons when the link drops, so nothing stays held).</summary>
    public event Action<ClickButtons>? Released;
    public int? BatteryPercent { get; private set; }
    /// <summary>Where the last battery value came from (battery service read or 0x19 notification) and when.</summary>
    public string BatterySource { get; private set; } = "";
    public DateTime BatteryUtc { get; private set; }
    bool _batteryNotified;

    /// <summary>
    /// Logs every change of value or source. The right Click v2 always answers 100 % on the battery service; the real
    /// level comes in 0x19 notifications, in steps of 12.5 % (37, 25, ...), so the service only counts until one arrives.
    /// </summary>
    void SetBattery(int pct, string source, string detail)
    {
        bool fromService = source == "battery service";
        if (fromService && _batteryNotified) return;
        if (!fromService) _batteryNotified = true;
        if (pct != BatteryPercent || source != BatterySource || _verbose) Log.Info($"{_tag}: battery {pct} % from {source}{detail}");
        BatteryPercent = pct; BatterySource = source; BatteryUtc = DateTime.UtcNow;
    }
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
                Log.Info($"{_tag}: no connection within 3 s (system status {dev.ConnectionStatus}), retrying");
                return false;
            }
        }
        if (_svc is null) return false;
        _ch = await BleUtil.GetCharacteristicsAsync(_svc, ct);
        if (!_ch.TryGetValue(ZwiftClick.Async, out var async) || !_ch.TryGetValue(ZwiftClick.SyncTx, out var tx) || !_ch.TryGetValue(ZwiftClick.SyncRx, out var rx))
        {
            Log.Warn($"{_tag}: characteristics missing: {string.Join(", ", _ch.Keys.Select(BleUtil.Short))}");
            return false;
        }
        async.ValueChanged += OnFrame;
        tx.ValueChanged += OnFrame;
        if (!await BleUtil.SubscribeAsync(async, ct)) return false;
        if (!await BleUtil.SubscribeAsync(tx, ct)) return false;
        if (_edges.Reset() is var held && held != ClickButtons.None) Released?.Invoke(held);
        _lastMap = null;
        // the unlock challenge answers the handshake: its timing tells whether the Zwift app has enabled the left puck
        _unlock.Start(DateTime.UtcNow);
        _unlockLogged = ClickUnlock.Unknown;
        _undecidedLogged = false;
        if (!await WriteAsync(rx, ZwiftClick.Handshake, ct)) return false;
        Log.Info($"{_tag}: handshake sent");
        if (ZwiftClick.InitGetFor(SendInitGet) is { } initGet)
        {
            await WriteAsync(rx, initGet, ct);
            Log.Info($"{_tag}: init GET sent");
        }
        await ReadBatteryAsync(dev, ct);
        foreach (var frame in SendAfterHandshake)
        {
            await Task.Delay(1500, ct);
            Log.Info($"{_tag}: send [{Log.Hex(frame)}]");
            await WriteAsync(rx, frame, ct);
        }
        if (DateTime.UtcNow - _plannedResetAt < TimeSpan.FromSeconds(30))
        {
            ResetsRecovered++;
            Log.Info($"{_tag}: back after RESET in {(DateTime.UtcNow - _plannedResetAt).TotalSeconds:0.0} s ({ResetsRecovered}/{ResetsSent})");
            _plannedResetAt = DateTime.MinValue;
        }
        _lastActivity = _connectedAt = DateTime.UtcNow;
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
        if (_edges.Reset() is var held && held != ClickButtons.None) Released?.Invoke(held);
        return Task.CompletedTask;
    }

    async Task<bool> WriteAsync(GattCharacteristic c, byte[] data, CancellationToken ct)
    {
        var option = c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        var r = await c.WriteValueWithResultAsync(data.AsBuffer(), option).AsTask(ct);
        if (r.Status != GattCommunicationStatus.Success) Log.Warn($"{_tag}: write [{Log.Hex(data)}]: {r.Status}");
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
                var v = r.Value.ToArray();
                SetBattery(v[0], "battery service", $" [{Log.Hex(v)}]");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"{_tag}: battery: {ex.Message}"); }
    }

    void StartKeepAlive(BluetoothLEDevice dev)
    {
        // the left puck's unlock verdict is logged in every mode (the test command's --keepalive none too)
        bool left = _side == ClickSide.Left;
        bool reset = _keepAlive is ClickKeepAlive.Reset or ClickKeepAlive.Auto;
        if (_keepAlive == ClickKeepAlive.None && !left) return;
        var cts = _keepAliveCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (reset || _keepAlive == ClickKeepAlive.None)
                    {
                        // After a RESET the puck switches itself off 66 s after it came back, presses or not (seen on
                        // rides), so the next RESET is timed from the (re)connection: after _keepAliveEvery, but not in
                        // the middle of a burst of shifts (waits for a 2 s pause, at most 8 s more). The left puck
                        // locks about 48 s after connecting: it waits at most 5 s.
                        await Task.Delay(500, cts.Token);
                        var now = DateTime.UtcNow;
                        var unlock = left ? NoteUnlock(now) : ClickUnlock.Unknown;
                        if (!reset) continue;
                        var up = now - _connectedAt;
                        var latest = _keepAliveEvery + TimeSpan.FromSeconds(_side == ClickSide.Left ? 5 : 8);
                        if (up < _keepAliveEvery) continue;
                        if (now - _lastPress < TimeSpan.FromSeconds(2) && up < latest) continue;
                        // nor while a button is held (the 3 s hold of the ERG / SIM switch would lose its release)
                        if (_lastMap is { } held && held != 0xFFFFFFFF && up < latest + TimeSpan.FromSeconds(_side == ClickSide.Left ? 0 : 4)) continue;
                        // let it sleep, saves its battery. The left puck keeps counting from its real connection:
                        // connected a while (locked by now) when MyWhoosh comes, it gets its RESET at once
                        if (!KeepAwakeWhen()) { _resting = false; if (_side == ClickSide.Right) _connectedAt = now; continue; }
                        // the right puck while the left one is connected and enabled: it does not sleep then; once
                        // that ends it gets its RESET at the next pause (it may have been idle for long)
                        if (RestWhen())
                        {
                            if (!_resting) Log.Info($"{_tag}: the left Click is connected and enabled: no keep-alive RESET while it stays so");
                            _resting = true;
                            continue;
                        }
                        if (_resting)
                        {
                            _resting = false;
                            _connectedAt = now - _keepAliveEvery;
                            Log.Info($"{_tag}: the left Click is gone or not enabled: keep-alive RESET again");
                            continue;
                        }
                        if (ResetWaitsWhen(up)) continue; // the left puck is being decided: enabled, it spares this one the RESET
                        if (left && _keepAlive == ClickKeepAlive.Auto)
                        {
                            // enabled (the Zwift app or an unlock helper): it does not lock, and connected it does not sleep
                            if (unlock == ClickUnlock.Enabled) continue;
                            // the verdict comes within 30 s of the handshake: wait for it (a RESET would start anew)
                            if (unlock == ClickUnlock.Unknown && _unlock.Up(now) < LeftUnlockCheck.DecideAt) continue;
                        }
                        if (dev.ConnectionStatus != BluetoothConnectionStatus.Connected || !_ch.TryGetValue(ZwiftClick.SyncRx, out var rr))
                        {
                            _connectedAt = now; // asleep: Windows reconnects it on the next press
                            continue;
                        }
                        await ResetAsync(rr, $"up {up.TotalSeconds:0} s", cts.Token);
                        continue;
                    }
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
                    if (_verbose) Log.Info($"{_tag}: keep-alive ({_keepAlive})");
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; } // the connection was set up anew; its own loop runs
                catch (Exception ex) { Log.Warn($"{_tag}: keep-alive: {ex.Message}"); }
            }
        });
    }

    bool _undecidedLogged;

    /// <summary>Logs the left puck's unlock verdict when it changes (once per connection, mostly) and returns it.</summary>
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
                ClickUnlock.NotEnabled when auto => $": RESET {_keepAliveEvery.TotalSeconds:0} s after each connection (enabling it, ClickUnlockBy: the Zwift app or an unlock helper, stops that)",
                _ => "",
            };
            // (enabled with no challenge at all: on the word of the Zwift app's pairing)
            string why = u == ClickUnlock.Enabled && _unlock.NoChallenge ? ", no challenge: the Zwift app paired it lately" : "";
            Log.Info($"{_tag}: {LeftUnlockCheck.Describe(u)} ({up.TotalSeconds:0} s after the handshake{why}){what}");
        }
        else if (u == ClickUnlock.Unknown && up >= LeftUnlockCheck.DecideAt && !_undecidedLogged)
        {
            _undecidedLogged = true;
            Log.Info($"{_tag}: no unlock challenge seen in {up.TotalSeconds:0} s: unlock not known{(_keepAlive == ClickKeepAlive.Auto ? ", keep-alive RESET as before" : "")}");
        }
        return u;
    }

    /// <summary>RESET (0x18): the puck reboots and Windows reconnects it within a few seconds (the session stays open).</summary>
    async Task ResetAsync(GattCharacteristic rx, string why, CancellationToken ct)
    {
        _connectedAt = _plannedResetAt = DateTime.UtcNow;
        ResetsSent++;
        bool ok = await WriteAsync(rx, [ZwiftClick.OpReset], ct);
        Log.Info($"{_tag}: {why}, RESET #{ResetsSent} {(ok ? "sent" : "failed")}");
    }

    // An optional external program may answer the puck's unlock challenge: the bridge hands it the challenge frame as
    // hex ("<helper> sign <hex>") and writes back the hex it prints. The bridge ships no such program and does nothing
    // here unless UnlockHelper names one or a click-unlock-helper*.exe sits next to the bridge (looked for again at the
    // puck's challenges until found: one dropped there while the bridge runs counts); null (another ClickUnlockBy
    // chosen) turns it off.
    string? _resolvedHelper;
    DateTime _helperLookedUtc;
    volatile bool _unlocking;

    string? ResolveHelper()
    {
        if (UnlockHelper is null) return null;
        if (_resolvedHelper is not null && File.Exists(_resolvedHelper)) return _resolvedHelper;
        var now = DateTime.UtcNow;
        if (now - _helperLookedUtc < TimeSpan.FromSeconds(10)) return _resolvedHelper = null;
        _helperLookedUtc = now;
        var found = FindHelper(UnlockHelper);
        if (found is not null) Log.Info($"{_tag}: unlock helper {Path.GetFileName(found)}");
        return _resolvedHelper = found;
    }

    /// <summary>The unlock helper: the configured path if that file exists, else a click-unlock-helper*.exe next to the bridge, or null.</summary>
    public static string? FindHelper(string? configured) => UnlockHelperFile.Find(configured, AppContext.BaseDirectory);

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
                if (_ch.TryGetValue(ZwiftClick.SyncRx, out var rx))
                {
                    await WriteAsync(rx, reply, CancellationToken.None);
                    Log.Info($"{_tag}: unlock reply written ({reply.Length} B)");
                }
            }
            catch (Exception ex) { Log.Warn($"{_tag}: unlock helper: {ex.Message}"); }
            finally { _unlocking = false; }
        });
    }

    static async Task<byte[]?> RunHelperAsync(string helper, string challengeHex)
    {
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(helper) ?? ".",
        };
        bool script = helper.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || helper.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        if (script) { psi.FileName = "cmd.exe"; psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(helper); }
        else psi.FileName = helper;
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

    void OnFrame(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        // an exception here would go back to the Bluetooth stack, which drops it without a word (and the press with it)
        try { OnFrameCore(sender, e); }
        catch (Exception ex) { Log.Warn($"{Label}: frame: {ex.Message}"); }
    }

    void OnFrameCore(GattCharacteristic sender, GattValueChangedEventArgs e)
    {
        var b = e.CharacteristicValue.ToArray();
        LastFrameUtc = DateTime.UtcNow;
        if (LogFrames)
            Log.Info($"{_tag}: +{(LastFrameUtc - _connectedAt).TotalSeconds:0.000} s {BleUtil.Short(sender.Uuid)} [{Log.Hex(b)}] {ZwiftClick.Describe(b, _side)}");
        if (ZwiftClick.ButtonMap(b) is { } map)
        {
            _lastActivity = DateTime.UtcNow;
            _unlock.ButtonFrame(LastFrameUtc);
            if (map != 0xFFFFFFFF) _lastPress = DateTime.UtcNow;
            if (_verbose && !LogFrames && map != _lastMap) Log.Info($"{_tag}: buttons 0x{map:X8} pressed [{ZwiftClick.Pressed(map, _side)}] raw [{Log.Hex(b)}]");
            _lastMap = map;
            var rising = _edges.Feed(ZwiftClick.Pressed(map, _side));
            if (_edges.Released != ClickButtons.None) Released?.Invoke(_edges.Released);
            if (rising != ClickButtons.None) Pressed?.Invoke(rising);
            return;
        }
        if (ZwiftClick.Battery(b) is { } pct) { SetBattery(pct, "0x19 notification", $" [{Log.Hex(b)}]"); return; }
        if (ZwiftClick.IsHandshakeReply(b)) { Log.Info($"{_tag}: handshake reply [{Log.Hex(b)}]"); return; }
        if (ZwiftClick.IsLock(b))
        {
            Locks++;
            _unlock.Lock();
            Log.Info($"{_tag}: LOCKED {(LastFrameUtc - _connectedAt).TotalSeconds:0.0} s after it connected (lock #{Locks})");
            bool answer = ResetOnLock || (_keepAlive == ClickKeepAlive.Auto && KeepAwakeWhen());
            if (answer && _ch.TryGetValue(ZwiftClick.SyncRx, out var rx))
                _ = Task.Run(async () =>
                {
                    try { await ResetAsync(rx, "locked", CancellationToken.None); }
                    catch (Exception ex) { Log.Warn($"{_tag}: reset after the lock: {ex.Message}"); }
                });
            return;
        }
        // their timing tells whether the left puck is enabled; answered by the unlock helper with frames logged too
        if (ZwiftClick.IsChallenge(b))
        {
            _unlock.Challenge(LastFrameUtc);
            string at = $"{_unlock.Up(LastFrameUtc).TotalSeconds:0.0} s after the handshake";
            if (ResolveHelper() is { } helper && KeepAwakeWhen())
            {
                Log.Info($"{_tag}: unlock challenge {at}: asking the unlock helper");
                TryHelperUnlock(helper, b);
            }
            else
                Log.Info($"{_tag}: unlock challenge {at} (no helper; ignored)");
            return;
        }
        if (LogFrames) return;
        if (b.Length > 0 && b[0] == ZwiftClick.OpDeviceInfo && !_verbose) return;
        if (ZwiftClick.Status(b) is { } st) { if (_verbose) Log.Info($"{_tag}: status field {st.Field} mode {st.Mode}"); return; }
        if (_verbose || (b.Length > 0 && b[0] != ZwiftClick.OpEmpty))
            Log.Info($"{_tag}: frame on {BleUtil.Short(sender.Uuid)} [{Log.Hex(b)}]");
    }
}
