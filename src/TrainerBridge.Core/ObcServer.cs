using System.Collections.Concurrent;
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
public sealed class ObcServer : IAsyncDisposable
{
    public const byte MsgPing = 0x00;
    public const byte MsgButtonState = 0x01;
    public const byte MsgDeviceStatus = 0x02;
    public const byte MsgHaptic = 0x03;
    public const byte MsgAppInfo = 0x04;
    public const string ServiceUuid = "d273f680-d548-419d-b9d1-fa0472345229";

    readonly TcpListener _listener;
    readonly ConcurrentDictionary<int, Client> _clients = new();
    readonly CancellationTokenSource _cts = new();
    Task? _accept;
    int _nextId;

    public ObcServer(int port)
    {
        _listener = new TcpListener(IPAddress.IPv6Any, port);
        _listener.Server.DualMode = true; // MyWhoosh may come over IPv4 or IPv6
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int ClientCount => _clients.Count;
    /// <summary>Last App Info from the app, for the status.</summary>
    public string? AppInfo { get; private set; }
    /// <summary>MyWhoosh sends a single 0x00 byte every 4 s while connected.</summary>
    public DateTime LastPingUtc { get; private set; }
    /// <summary>Battery percent reported in Device Status messages (null = unknown).</summary>
    public Func<int?>? Battery { get; set; }

    public void Start()
    {
        _listener.Start();
        _accept = AcceptAsync(_cts.Token);
        _ = StatusLoopAsync(_cts.Token);
        Log.Info($"obc: listening on port {Port}");
    }

    async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) { Log.Warn($"obc: accept: {ex.Message}"); continue; }
            tcp.NoDelay = true; // one message per segment: messages have no length prefix
            var c = new Client(Interlocked.Increment(ref _nextId), tcp);
            _clients[c.Id] = c;
            Log.Info($"obc: app #{c.Id} connected from {tcp.Client.RemoteEndPoint}");
            _ = ReadAsync(c, ct).ContinueWith(_ =>
            {
                _clients.TryRemove(c.Id, out var _);
                c.Close();
                Log.Info($"obc: app #{c.Id} disconnected");
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Device Status [0x02, battery or 0xFF, connected] every 30 s, as the protocol suggests.</summary>
    async Task StatusLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
            int? pct = Battery?.Invoke();
            byte[] msg = [MsgDeviceStatus, (byte)(pct is { } p and >= 0 and <= 100 ? p : 0xFF), 0x01];
            foreach (var c in _clients.Values) c.Send(msg);
        }
    }

    async Task ReadAsync(Client c, CancellationToken ct)
    {
        var buf = new byte[1024];
        var pending = new List<byte>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await c.Stream.ReadAsync(buf, ct);
                if (n == 0) break;
                pending.AddRange(buf.AsSpan(0, n).ToArray());
                while (pending.Count > 0)
                {
                    int used = Consume(pending, c.Id);
                    if (used == 0) break; // wait for the rest of a split message
                    pending.RemoveRange(0, used);
                }
                if (pending.Count > 4096) pending.Clear();
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Warn($"obc: app #{c.Id}: {ex.Message}"); }
    }

    /// <summary>Parses one inbound message; returns the bytes used, 0 if incomplete.</summary>
    internal int Consume(List<byte> b, int clientId)
    {
        switch (b[0])
        {
            case MsgPing:
                LastPingUtc = DateTime.UtcNow;
                return 1;
            case MsgHaptic:
                return b.Count >= 4 ? 4 : 0;
            case MsgAppInfo:
            {
                var info = ParseAppInfo(b, out int used);
                if (info is null) return 0;
                AppInfo = info;
                Log.Info($"obc: app #{clientId} info: {info}");
                return used;
            }
            default:
                Log.Info($"obc: app #{clientId} sent unknown [{Log.Hex(b.ToArray())}]");
                return b.Count;
        }
    }

    /// <summary>[0x04, version, idLen, id..., verLen, ver..., count, buttonIds...]; null while incomplete.</summary>
    internal static string? ParseAppInfo(IReadOnlyList<byte> b, out int used)
    {
        used = 0;
        int p = 2;
        if (b.Count < 3) return null;
        int idLen = b[p++];
        if (b.Count < p + idLen + 1) return null;
        string id = Encoding.UTF8.GetString(b.Skip(p).Take(idLen).ToArray()); p += idLen;
        int verLen = b[p++];
        if (b.Count < p + verLen + 1) return null;
        string ver = Encoding.UTF8.GetString(b.Skip(p).Take(verLen).ToArray()); p += verLen;
        int count = b[p++];
        if (b.Count < p + count) return null;
        var buttons = b.Skip(p).Take(count).Select(x => $"0x{x:X2}").ToArray();
        used = p + count;
        return $"{id} {ver}, buttons {(count == 0 ? "all" : string.Join(" ", buttons))}";
    }

    /// <summary>Sends a button press (true) or release (false) to every connected app.</summary>
    public void Button(byte id, bool pressed)
    {
        byte[] msg = [MsgButtonState, id, (byte)(pressed ? 1 : 0)];
        foreach (var c in _clients.Values) c.Send(msg);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        foreach (var c in _clients.Values) c.Close();
        if (_accept is not null) try { await _accept; } catch { }
    }

    sealed class Client(int id, TcpClient tcp)
    {
        readonly object _gate = new();
        public int Id { get; } = id;
        public NetworkStream Stream { get; } = tcp.GetStream();

        public void Send(byte[] msg)
        {
            try { lock (_gate) Stream.Write(msg); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { Close(); }
        }

        public void Close() { try { tcp.Close(); } catch { } }
    }
}
