using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace TrainerBridge.Core.DirCon;

/// <summary>
/// DirCon TCP server for the virtual device. Several clients may connect; each one gets notifications only for the
/// characteristics it enabled, except those marked <see cref="VirtualCharacteristic.NotifyAlways"/> (the Control Point).
/// </summary>
public sealed class DirConServer : TcpServer
{
    readonly IReadOnlyList<VirtualService> _services;
    readonly Dictionary<Guid, VirtualCharacteristic> _chars;

    /// <summary>Append the control point reply to the write response too (qdomyos-zwift style) instead of only indicating it.</summary>
    public bool ReplyInWriteResponse { get; init; }

    public DirConServer(IReadOnlyList<VirtualService> services, int port, IPAddress? bind = null)
        : base("dircon", "client", new TcpListener(bind ?? IPAddress.Any, port))
    {
        _services = services;
        _chars = services.SelectMany(s => s.Characteristics).GroupBy(c => c.Uuid).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>A client wrote to a characteristic (already handled); for logging and watchdogs.</summary>
    public event Action? Activity;

    /// <summary>
    /// Sends a notification to every client that enabled it (to every client for a NotifyAlways one). A value still
    /// waiting for a slow client gives way to this newer one.
    /// </summary>
    public void Notify(Guid uuid, byte[] value)
    {
        bool always = _chars.GetValueOrDefault(uuid)?.NotifyAlways == true;
        foreach (Session s in Sessions)
            if (always || s.IsSubscribed(uuid)) s.SendNotification(uuid, value, latestOnly: true);
    }

    public bool AnySubscribed(Guid uuid) => Sessions.Any(s => ((Session)s).IsSubscribed(uuid));

    protected override TcpSession CreateSession(int id, TcpClient tcp) => new Session(this, id, tcp);

    protected override int Consume(TcpSession session, ReadOnlySpan<byte> data)
    {
        if (!DirConPacket.TryParse(data, out var p, out int used, out byte version)) return 0;
        ((Session)session).Handle(p!, version);
        return used;
    }

    sealed class Session(DirConServer srv, int id, TcpClient tcp) : TcpSession(srv, id, tcp)
    {
        readonly DirConServer _srv = srv;
        readonly ConcurrentDictionary<Guid, bool> _subs = new();
        readonly Dictionary<Guid, int> _quietCount = new();

        public bool IsSubscribed(Guid uuid) => _subs.ContainsKey(uuid);

        public void Handle(DirConPacket p, byte version)
        {
            if (version != DirConPacket.Version)
            {
                Send(new DirConPacket(p.Id, p.Seq, DirConRc.UnknownProtocol, []).Encode());
                return;
            }
            switch (p.Id)
            {
                case DirConMsg.DiscoverServices:
                {
                    var payload = DirConPacket.Concat(_srv._services.Select(s => DirConPacket.Uuid(s.Uuid)).ToArray());
                    Log.Info($"dircon #{Id}: discover services -> {string.Join(", ", _srv._services.Select(s => UuidNames.Of(s.Uuid)))}");
                    Reply(p, DirConRc.Success, payload);
                    break;
                }
                case DirConMsg.DiscoverCharacteristics when p.Payload.Length >= 16:
                {
                    var su = DirConPacket.Uuid(p.Payload);
                    var svc = _srv._services.FirstOrDefault(s => s.Uuid == su);
                    if (svc is null) { Log.Info($"dircon #{Id}: discover characteristics of unknown {UuidNames.Of(su)}"); Reply(p, DirConRc.ServiceNotFound); break; }
                    var parts = new List<byte[]> { DirConPacket.Uuid(su) };
                    foreach (var c in svc.Characteristics) { parts.Add(DirConPacket.Uuid(c.Uuid)); parts.Add([(byte)c.Props]); }
                    Log.Info($"dircon #{Id}: discover characteristics {UuidNames.Of(su)} -> {string.Join(", ", svc.Characteristics.Select(c => $"{UuidNames.Of(c.Uuid)}:{c.Props}"))}");
                    Reply(p, DirConRc.Success, DirConPacket.Concat(parts.ToArray()));
                    break;
                }
                case DirConMsg.Read when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: read unknown {UuidNames.Of(cu)}"); Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if ((c.Props & DirConProps.Read) == 0 || c.OnRead is null) { Reply(p, DirConRc.NotSupported); break; }
                    var value = c.OnRead();
                    Log.Info($"dircon #{Id}: read {UuidNames.Of(cu)} -> [{Log.Hex(value)}]");
                    Reply(p, DirConRc.Success, DirConPacket.Concat(DirConPacket.Uuid(cu), value));
                    break;
                }
                case DirConMsg.Write when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    var data = p.Payload[16..];
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: write unknown {UuidNames.Of(cu)} [{Log.Hex(data)}]"); Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if ((c.Props & DirConProps.Write) == 0 || c.OnWrite is null) { Reply(p, DirConRc.NotSupported); break; }
                    WriteResult r;
                    try { r = c.OnWrite(data); }
                    catch (Exception ex) { Log.Error($"dircon #{Id}: write handler", ex); r = new WriteResult(DirConRc.UnexpectedError); }
                    var payload = _srv.ReplyInWriteResponse && r.Indication is { } ind
                        ? DirConPacket.Concat(DirConPacket.Uuid(cu), ind) : DirConPacket.Uuid(cu);
                    Reply(p, r.Rc, payload);
                    // each reply answers its own request: a later one must not replace it
                    if (r.Indication is { } indication && (IsSubscribed(cu) || c.NotifyAlways)) SendNotification(cu, indication, latestOnly: false);
                    _srv.Activity?.Invoke();
                    break;
                }
                case DirConMsg.EnableNotifications when p.Payload.Length >= 16:
                {
                    var cu = DirConPacket.Uuid(p.Payload);
                    bool on = p.Payload.Length < 17 || p.Payload[16] != 0;
                    if (!_srv._chars.TryGetValue(cu, out var c)) { Log.Info($"dircon #{Id}: enable unknown {UuidNames.Of(cu)}"); Reply(p, DirConRc.CharacteristicNotFound); break; }
                    if (!c.CanNotify) { Reply(p, DirConRc.NotSupported); break; }
                    if (on) _subs[cu] = true; else _subs.TryRemove(cu, out _);
                    Log.Info($"dircon #{Id}: notifications {UuidNames.Of(cu)} {(on ? "on" : "off")}");
                    Reply(p, DirConRc.Success, DirConPacket.Uuid(cu));
                    if (on && c.OnSubscribed?.Invoke() is { } first) SendNotification(cu, first, latestOnly: true);
                    break;
                }
                case DirConMsg.Echo:
                    Reply(p, DirConRc.Success, p.Payload);
                    break;
                default:
                    Log.Info($"dircon #{Id}: unsupported message 0x{(byte)p.Id:X2} [{Log.Hex(p.Payload)}]");
                    Reply(p, DirConRc.UnknownMessage);
                    break;
            }
        }

        void Reply(DirConPacket req, DirConRc rc, byte[]? payload = null) =>
            Send(new DirConPacket(req.Id, req.Seq, rc, rc == DirConRc.Success ? payload ?? [] : []).Encode());

        /// <param name="latestOnly">Data: a value of this characteristic that has not gone out yet gives way to this one.</param>
        public void SendNotification(Guid uuid, byte[] value, bool latestOnly)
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
            Send(new DirConPacket(DirConMsg.Notification, 0, DirConRc.Success, DirConPacket.Concat(DirConPacket.Uuid(uuid), value)).Encode(),
                latestOnly ? uuid : null);
        }
    }
}
