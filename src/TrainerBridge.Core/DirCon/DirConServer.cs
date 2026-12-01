using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace TrainerBridge.Core.DirCon;

/// <summary>
/// DirCon TCP server for the virtual device. Several clients may connect; each one gets notifications only for the
/// characteristics it enabled, except those marked <see cref="VirtualCharacteristic.NotifyAlways"/> (the Control Point).
/// </summary>
public sealed class DirConServer : IAsyncDisposable
{
    readonly IReadOnlyList<VirtualService> _services;
    readonly Dictionary<Guid, VirtualCharacteristic> _chars;
    readonly TcpListener _listener;
    readonly ConcurrentDictionary<int, Session> _sessions = new();
    readonly CancellationTokenSource _cts = new();
    Task? _accept;
    int _nextId;

    /// <summary>Append the control point reply to the write response too (qdomyos-zwift style) instead of only indicating it.</summary>
    public bool ReplyInWriteResponse { get; init; }

    public DirConServer(IReadOnlyList<VirtualService> services, int port, IPAddress? bind = null)
    {
        _services = services;
        _chars = services.SelectMany(s => s.Characteristics).GroupBy(c => c.Uuid).ToDictionary(g => g.Key, g => g.First());
        _listener = new TcpListener(bind ?? IPAddress.Any, port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int ClientCount => _sessions.Count;
    public event Action<int>? ClientsChanged;
    /// <summary>A client wrote to a characteristic (already handled); for logging and watchdogs.</summary>
    public event Action? Activity;

    public void Start()
    {
        _listener.Start();
        _accept = AcceptLoopAsync(_cts.Token);
        Log.Info($"dircon: listening on port {Port}");
    }

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) { Log.Warn($"dircon: accept: {ex.Message}"); continue; }
            tcp.NoDelay = true;
            var s = new Session(this, Interlocked.Increment(ref _nextId), tcp);
            _sessions[s.Id] = s;
            Log.Info($"dircon: client #{s.Id} connected from {tcp.Client.RemoteEndPoint}");
            ClientsChanged?.Invoke(_sessions.Count);
            _ = s.RunAsync(ct).ContinueWith(_ =>
            {
                _sessions.TryRemove(s.Id, out var _);
                Log.Info($"dircon: client #{s.Id} disconnected");
                ClientsChanged?.Invoke(_sessions.Count);
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Sends a notification to every client that enabled it (to every client for a NotifyAlways one).</summary>
    public void Notify(Guid uuid, byte[] value)
    {
        bool always = _chars.GetValueOrDefault(uuid)?.NotifyAlways == true;
        foreach (var s in _sessions.Values)
            if (always || s.IsSubscribed(uuid)) s.SendNotification(uuid, value);
    }

    public bool AnySubscribed(Guid uuid) => _sessions.Values.Any(s => s.IsSubscribed(uuid));

    /// <summary>
    /// Closes every client's connection and returns how many there were: MyWhoosh keeps its connection open after it
    /// forgot the bridge, and lists the bridge again only once it is closed.
    /// </summary>
    public int CloseClients()
    {
        var all = _sessions.Values.ToList();
        foreach (var s in all) s.Close();
        return all.Count;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        foreach (var s in _sessions.Values) s.Close();
        if (_accept is not null) try { await _accept; } catch { }
    }

    sealed class Session
    {
        readonly DirConServer _srv;
        readonly TcpClient _tcp;
        readonly NetworkStream _stream;
        readonly SemaphoreSlim _sendLock = new(1, 1);
        readonly ConcurrentDictionary<Guid, bool> _subs = new();
        readonly Dictionary<Guid, int> _quietCount = new();

        public Session(DirConServer srv, int id, TcpClient tcp) { _srv = srv; Id = id; _tcp = tcp; _stream = tcp.GetStream(); }

        public int Id { get; }
        public bool IsSubscribed(Guid uuid) => _subs.ContainsKey(uuid);

        public void Close() { try { _tcp.Close(); } catch { } }

        public async Task RunAsync(CancellationToken ct)
        {
            var buf = new byte[4096];
            var pending = new List<byte>(8192);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int n = await _stream.ReadAsync(buf, ct);
                    if (n == 0) break;
                    pending.AddRange(buf.AsSpan(0, n).ToArray());
                    while (true)
                    {
                        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending);
                        if (!DirConPacket.TryParse(span, out var pkt, out int used, out byte version)) break;
                        pending.RemoveRange(0, used);
                        await HandleAsync(pkt!, version);
                    }
                    if (pending.Count > 65536 + DirConPacket.HeaderSize) { Log.Warn($"dircon #{Id}: garbage, closing"); break; }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error($"dircon #{Id}: session failed", ex); }
            finally { Close(); }
        }

        async Task HandleAsync(DirConPacket p, byte version)
        {
            if (version != DirConPacket.Version)
            {
                await SendAsync(new DirConPacket(p.Id, p.Seq, DirConRc.UnknownProtocol, []));
                return;
            }
            switch (p.Id)
            {
                case DirConMsg.DiscoverServices:
                {
                    var payload = DirConPacket.Concat(_srv._services.Select(s => DirConPacket.Uuid(s.Uuid)).ToArray());
                    Log.Info($"dircon #{Id}: discover services -> {string.Join(", ", _srv._services.Select(s => UuidNames.Of(s.Uuid)))}");
                    await Reply(p, DirConRc.Success, payload);
                    break;
                }
                case DirConMsg.DiscoverCharacteristics when p.Payload.Length >= 16:
                {
                    var su = DirConPacket.Uuid(p.Payload);
                    var svc = _srv._services.FirstOrDefault(s => s.Uuid == su);
                    if (svc is null) { Log.Info($"dircon #{Id}: discover characteristics of unknown {UuidNames.Of(su)}"); await Reply(p, DirConRc.ServiceNotFound); break; }
                    var parts = new List<byte[]> { DirConPacket.Uuid(su) };
                    foreach (var c in svc.Characteristics) { parts.Add(DirConPacket.Uuid(c.Uuid)); parts.Add([(byte)c.Props]); }
                    Log.Info($"dircon #{Id}: discover characteristics {UuidNames.Of(su)} -> {string.Join(", ", svc.Characteristics.Select(c => $"{UuidNames.Of(c.Uuid)}:{c.Props}"))}");
                    await Reply(p, DirConRc.Success, DirConPacket.Concat(parts.ToArray()));
                    break;
                }
                case DirConMsg.Read when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: read unknown {UuidNames.Of(cu)}"); await Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if ((c.Props & DirConProps.Read) == 0 || c.OnRead is null) { await Reply(p, DirConRc.NotSupported); break; }
                    var value = c.OnRead();
                    Log.Info($"dircon #{Id}: read {UuidNames.Of(cu)} -> [{Log.Hex(value)}]");
                    await Reply(p, DirConRc.Success, DirConPacket.Concat(DirConPacket.Uuid(cu), value));
                    break;
                }
                case DirConMsg.Write when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    var data = p.Payload[16..];
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: write unknown {UuidNames.Of(cu)} [{Log.Hex(data)}]"); await Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if ((c.Props & DirConProps.Write) == 0 || c.OnWrite is null) { await Reply(p, DirConRc.NotSupported); break; }
                    WriteResult r;
                    try { r = c.OnWrite(data); }
                    catch (Exception ex) { Log.Error($"dircon #{Id}: write handler", ex); r = new WriteResult(DirConRc.UnexpectedError); }
                    var payload = _srv.ReplyInWriteResponse && r.Indication is { } ind
                        ? DirConPacket.Concat(DirConPacket.Uuid(cu), ind) : DirConPacket.Uuid(cu);
                    await Reply(p, r.Rc, payload);
                    if (r.Indication is { } indication && (IsSubscribed(cu) || c.NotifyAlways)) await SendNotificationAsync(cu, indication);
                    _srv.Activity?.Invoke();
                    break;
                }
                case DirConMsg.EnableNotifications when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    bool on = p.Payload.Length < 17 || p.Payload[16] != 0;
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: enable unknown {UuidNames.Of(cu)}"); await Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if (!c.CanNotify) { await Reply(p, DirConRc.NotSupported); break; }
                    if (on) _subs[cu] = true; else _subs.TryRemove(cu, out _);
                    Log.Info($"dircon #{Id}: notifications {UuidNames.Of(cu)} {(on ? "on" : "off")}");
                    await Reply(p, DirConRc.Success, DirConPacket.Uuid(cu));
                    if (on && c.OnSubscribed?.Invoke() is { } first) await SendNotificationAsync(cu, first);
                    break;
                }
                case DirConMsg.Echo:
                    await Reply(p, DirConRc.Success, p.Payload);
                    break;
                default:
                    Log.Info($"dircon #{Id}: unsupported message 0x{(byte)p.Id:X2} [{Log.Hex(p.Payload)}]");
                    await Reply(p, DirConRc.UnknownMessage);
                    break;
            }
        }

        Task Reply(DirConPacket req, DirConRc rc, byte[]? payload = null) =>
            SendAsync(new DirConPacket(req.Id, req.Seq, rc, rc == DirConRc.Success ? payload ?? [] : []));

        public void SendNotification(Guid uuid, byte[] value) => _ = SendNotificationAsync(uuid, value);

        Task SendNotificationAsync(Guid uuid, byte[] value)
        {
            var c = _srv._chars.GetValueOrDefault(uuid);
            if (c is { Quiet: true })
            {
                lock (_quietCount)
                {
                    int n = _quietCount.GetValueOrDefault(uuid);
                    _quietCount[uuid] = n + 1;
                    if (n < 3) Log.Info($"dircon #{Id}: notify {UuidNames.Of(uuid)} [{Log.Hex(value)}] (first ones only)");
                }
            }
            else Log.Info($"dircon #{Id}: notify {UuidNames.Of(uuid)} [{Log.Hex(value)}]");
            return SendAsync(new DirConPacket(DirConMsg.Notification, 0, DirConRc.Success, DirConPacket.Concat(DirConPacket.Uuid(uuid), value)));
        }

        async Task SendAsync(DirConPacket p)
        {
            await _sendLock.WaitAsync();
            try { await _stream.WriteAsync(p.Encode()); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { Close(); }
            finally { _sendLock.Release(); }
        }
    }
}
