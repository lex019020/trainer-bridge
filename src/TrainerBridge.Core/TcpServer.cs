using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace TrainerBridge.Core;

/// <summary>
/// The TCP side of the DirCon and OpenBikeControl servers: accepts clients, counts them, feeds what each one sends to
/// <see cref="Consume"/>, and writes to each one from its own queue (<see cref="TcpSession"/>), so a client that stops
/// reading holds up only itself. A subclass only parses its own protocol.
/// </summary>
public abstract class TcpServer : IAsyncDisposable
{
    /// <summary>Room for one incoming message (both protocols' are far shorter): a longer one closes the connection.</summary>
    const int ReadBufferSize = 4096;
    readonly TcpListener _listener;
    readonly string _clientWord;
    readonly ConcurrentDictionary<int, TcpSession> _sessions = new();
    readonly CancellationTokenSource _cts = new();
    readonly object _countGate = new();
    readonly Queue<int> _counts = new();
    bool _raising;
    Task? _accept;
    int _nextId;

    /// <param name="name">The log prefix ("dircon").</param>
    /// <param name="clientWord">What a client is called in the log ("client", "app").</param>
    protected TcpServer(string name, string clientWord, TcpListener listener)
    {
        Name = name;
        _clientWord = clientWord;
        _listener = listener;
    }

    internal string Name { get; }

    /// <summary>
    /// How long one write may wait for a client that does not read (MyWhoosh hung with its socket open) before its
    /// connection is closed. The socket buffers hold minutes of data, so a write waits only for a client long gone.
    /// </summary>
    public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Messages that may wait for one client (only while a write waits); one more closes its connection.</summary>
    public int MaxQueued { get; init; } = 256;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int ClientCount => _sessions.Count;

    /// <summary>
    /// The number of clients after each connect and disconnect: raised one at a time and in the order they happened,
    /// so the last one raised always has the count as it is now.
    /// </summary>
    public event Action<int>? ClientsChanged;

    protected CancellationToken Stopping => _cts.Token;
    protected ICollection<TcpSession> Sessions => _sessions.Values;

    public virtual void Start()
    {
        _listener.Start();
        _accept = AcceptLoopAsync(_cts.Token);
        Log.Info($"{Name}: listening on port {Port}");
    }

    /// <summary>The session of a new connection: a subclass returns its own kind to keep what it needs per client.</summary>
    protected virtual TcpSession CreateSession(int id, TcpClient tcp) => new(this, id, tcp);

    /// <summary>
    /// Parses one message at the start of <paramref name="data"/> (what the client sent that is not used yet). Returns
    /// the bytes used, 0 while the message is incomplete, or -1 to close the connection.
    /// </summary>
    protected abstract int Consume(TcpSession session, ReadOnlySpan<byte> data);

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException ex)
                {
                    Log.Warn($"{Name}: accept: {ex.Message}");
                    await Task.Delay(100, ct);   // no busy loop should the listener stay broken
                    continue;
                }
                Begin(tcp, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error($"{Name}: accepting stopped, no new clients until a restart", ex); }
    }

    /// <summary>Sets up one connection; whatever fails here closes only this one.</summary>
    void Begin(TcpClient tcp, CancellationToken ct)
    {
        int id = Interlocked.Increment(ref _nextId);
        TcpSession s;
        string from;
        try
        {
            tcp.NoDelay = true;   // replies at once; OBC messages have no length prefix: one message per segment
            from = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
            s = CreateSession(id, tcp);
        }
        catch (Exception ex)
        {
            Log.Warn($"{Name}: {_clientWord} #{id} lost while connecting: {ex.Message}");
            try { tcp.Close(); } catch { }
            return;
        }
        Log.Info($"{Name}: {_clientWord} #{id} connected from {from}");
        s.Run = RunAsync(s, ct);
    }

    async Task RunAsync(TcpSession s, CancellationToken ct)
    {
        Track(s, add: true);
        try { await ReadLoopAsync(s, ct); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
        catch (Exception ex) { Log.Error($"{Name} #{s.Id}: session failed", ex); }
        finally
        {
            s.Close();
            await s.Writer;   // ends at once when closed, and never throws
            Track(s, add: false);
            Log.Info($"{Name}: {_clientWord} #{s.Id} disconnected");
        }
    }

    async Task ReadLoopAsync(TcpSession s, CancellationToken ct)
    {
        var buf = new byte[ReadBufferSize];
        int have = 0;
        while (!ct.IsCancellationRequested)
        {
            int n = await s.Stream.ReadAsync(buf.AsMemory(have), ct);
            if (n == 0) return;   // closed by the client (a message cut short with it is dropped)
            have += n;
            int start = 0;
            while (start < have)
            {
                int used = Consume(s, buf.AsSpan(start, have - start));
                if (used < 0) return;
                if (used == 0) break;   // the rest of a split message is on its way
                start += used;
            }
            have -= start;
            if (start > 0 && have > 0) buf.AsSpan(start, have).CopyTo(buf);
            if (have == buf.Length) { Log.Warn($"{Name} #{s.Id}: message longer than {buf.Length} bytes, closing"); return; }
        }
    }

    /// <summary>Adds or removes a session and raises <see cref="ClientsChanged"/> with the count right after.</summary>
    void Track(TcpSession s, bool add)
    {
        lock (_countGate)
        {
            if (add) _sessions[s.Id] = s;
            else if (!_sessions.TryRemove(s.Id, out _)) return;
            _counts.Enqueue(_sessions.Count);
            if (_raising) return;   // the thread raising now raises this one too, after the earlier ones
            _raising = true;
        }
        while (true)
        {
            int n;
            lock (_countGate)
                if (!_counts.TryDequeue(out n)) { _raising = false; return; }
            try { ClientsChanged?.Invoke(n); }
            catch (Exception ex) { Log.Error($"{Name}: clients handler", ex); }
        }
    }

    /// <summary>
    /// Closes every client's connection and returns how many there were: MyWhoosh keeps its connection open after it
    /// forgot the bridge, and lists the bridge again only once it is closed.
    /// </summary>
    public int CloseClients()
    {
        var all = _sessions.Values;
        foreach (var s in all) s.Close();
        return all.Count;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        if (_accept is not null) await _accept;   // never throws
        var all = _sessions.Values;
        foreach (var s in all) s.Close();
        try { await Task.WhenAll(all.Select(s => s.Run ?? Task.CompletedTask)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { Log.Warn($"{Name}: clients still closing"); }
    }
}

/// <summary>
/// One client of a <see cref="TcpServer"/>. What goes out to it waits in its own queue and its own task writes it, so
/// a sender never blocks. A write that waits longer than <see cref="TcpServer.WriteTimeout"/> (a client that stopped
/// reading) closes the connection, and so does a queue longer than <see cref="TcpServer.MaxQueued"/>.
/// </summary>
public class TcpSession
{
    readonly TcpServer _server;
    readonly TcpClient _tcp;
    readonly LinkedList<(object? Key, byte[] Data)> _queue = new();
    readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    readonly CancellationTokenSource _closed = new();
    int _closing;

    protected internal TcpSession(TcpServer server, int id, TcpClient tcp)
    {
        _server = server;
        _tcp = tcp;
        Id = id;
        Stream = tcp.GetStream();
        Writer = WriteLoopAsync();
    }

    public int Id { get; }
    internal NetworkStream Stream { get; }
    internal Task Writer { get; }
    internal Task? Run { get; set; }

    /// <summary>
    /// Queues <paramref name="data"/> to go out as one write. With a <paramref name="key"/> it replaces a message with
    /// the same key that has not gone out yet (only the latest value matters) and goes to the end of the queue, after
    /// what was sent before it. False when the connection is closed, or closes now because too much is waiting.
    /// </summary>
    public bool Send(byte[] data, object? key = null)
    {
        bool full;
        lock (_queue)
        {
            if (Volatile.Read(ref _closing) != 0) return false;
            if (key is not null)
                for (var node = _queue.First; node is not null; node = node.Next)
                    if (Equals(node.Value.Key, key)) { _queue.Remove(node); break; }
            full = _queue.Count >= _server.MaxQueued;
            if (!full) _queue.AddLast((key, data));
        }
        if (full)
        {
            Log.Warn($"{_server.Name} #{Id}: {_server.MaxQueued} messages waiting, closing");
            Close();
            return false;
        }
        _wake.Writer.TryWrite(true);
        return true;
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        _closed.Cancel();
        try { _tcp.Close(); } catch { }
    }

    async Task WriteLoopAsync()
    {
        var closed = _closed.Token;
        try
        {
            while (true)
            {
                byte[]? next = null;
                lock (_queue)
                    if (_queue.First is { } first) { next = first.Value.Data; _queue.RemoveFirst(); }
                if (next is null) { await _wake.Reader.ReadAsync(closed); continue; }
                using var timeout = new CancellationTokenSource(_server.WriteTimeout);
                try { await Stream.WriteAsync(next, timeout.Token); }
                catch (Exception) when (timeout.IsCancellationRequested && !closed.IsCancellationRequested)
                {
                    Log.Warn($"{_server.Name} #{Id}: not reading for {_server.WriteTimeout.TotalSeconds:0.#} s, closing");
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
        catch (Exception ex) { Log.Error($"{_server.Name} #{Id}: writer failed", ex); }
        finally { Close(); }
    }
}
