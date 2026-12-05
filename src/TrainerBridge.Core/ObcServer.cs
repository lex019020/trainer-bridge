using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TrainerBridge.Core;

/// <summary>
/// OpenBikeControl controller endpoint (github.com/OpenBikeControl/openbikecontrol-protocol), the way MyWhoosh takes
/// buttons from controllers over the network: the app connects over TCP (found via mDNS _openbikecontrol._tcp) and the
/// device sends binary messages, first byte = type, no framing. Button State: [0x01, id, state, ...], state 1 = pressed,
/// 0 = released. The app may send App Info [0x04, ...] and haptics [0x03, ...].
/// </summary>
public sealed class ObcServer : TcpServer
{
    public const byte MsgPing = 0x00;
    public const byte MsgButtonState = 0x01;
    public const byte MsgDeviceStatus = 0x02;
    public const byte MsgHaptic = 0x03;
    public const byte MsgAppInfo = 0x04;
    public const string ServiceUuid = "d273f680-d548-419d-b9d1-fa0472345229";

    /// <summary>Only the latest Device Status matters: a newer one replaces one still waiting.</summary>
    static readonly object StatusKey = new();

    public ObcServer(int port) : base("obc", "app", DualMode(new TcpListener(IPAddress.IPv6Any, port))) { }

    /// <summary>MyWhoosh may come over IPv4 or IPv6.</summary>
    static TcpListener DualMode(TcpListener listener)
    {
        listener.Server.DualMode = true;
        return listener;
    }

    /// <summary>Last App Info from the app, for the status.</summary>
    public string? AppInfo { get; private set; }
    /// <summary>MyWhoosh sends a single 0x00 byte every 4 s while connected.</summary>
    public DateTime LastPingUtc { get; private set; }
    /// <summary>Battery percent reported in Device Status messages (null = unknown).</summary>
    public Func<int?>? Battery { get; set; }

    public override void Start()
    {
        base.Start();
        _ = StatusLoopAsync(Stopping);
    }

    /// <summary>Device Status [0x02, battery or 0xFF, connected] every 30 s, as the protocol suggests.</summary>
    async Task StatusLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
            try
            {
                int? pct = Battery?.Invoke();
                byte[] msg = [MsgDeviceStatus, (byte)(pct is { } p and >= 0 and <= 100 ? p : 0xFF), 0x01];
                foreach (var c in Sessions) c.Send(msg, StatusKey);
            }
            catch (Exception ex) { Log.Warn($"obc: device status: {ex.Message}"); }
        }
    }

    protected override int Consume(TcpSession session, ReadOnlySpan<byte> data) => Consume(data, session.Id);

    /// <summary>Parses one inbound message; returns the bytes used, 0 if incomplete.</summary>
    internal int Consume(ReadOnlySpan<byte> b, int clientId)
    {
        switch (b[0])
        {
            case MsgPing:
                LastPingUtc = DateTime.UtcNow;
                return 1;
            case MsgHaptic:
                return b.Length >= 4 ? 4 : 0;
            case MsgAppInfo:
            {
                var info = ParseAppInfo(b, out int used);
                if (info is null) return 0;
                AppInfo = info;
                Log.Info($"obc: app #{clientId} info: {info}");
                return used;
            }
            default:
            {
                // no length to go by: up to the next byte that can begin a message read here, so a ping or an App
                // Info that came in the same read is still parsed
                int n = 1;
                while (n < b.Length && b[n] is not (MsgPing or MsgHaptic or MsgAppInfo)) n++;
                Log.Info($"obc: app #{clientId} sent unknown [{Log.Hex(b[..n])}]");
                return n;
            }
        }
    }

    /// <summary>[0x04, version, idLen, id..., verLen, ver..., count, buttonIds...]; null while incomplete.</summary>
    internal static string? ParseAppInfo(ReadOnlySpan<byte> b, out int used)
    {
        used = 0;
        int p = 2;
        if (b.Length < 3) return null;
        int idLen = b[p++];
        if (b.Length < p + idLen + 1) return null;
        string id = Encoding.UTF8.GetString(b.Slice(p, idLen)); p += idLen;
        int verLen = b[p++];
        if (b.Length < p + verLen + 1) return null;
        string ver = Encoding.UTF8.GetString(b.Slice(p, verLen)); p += verLen;
        int count = b[p++];
        if (b.Length < p + count) return null;
        var buttons = b.Slice(p, count).ToArray().Select(x => $"0x{x:X2}");
        used = p + count;
        return $"{id} {ver}, buttons {(count == 0 ? "all" : string.Join(" ", buttons))}";
    }

    /// <summary>Sends a button press (true) or release (false) to every connected app; never waits for the network.</summary>
    public void Button(byte id, bool pressed)
    {
        byte[] msg = [MsgButtonState, id, (byte)(pressed ? 1 : 0)];
        foreach (var c in Sessions) c.Send(msg);
    }
}
