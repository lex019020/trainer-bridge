using System.Net;
using System.Net.Sockets;
using TrainerBridge.Core;
using TrainerBridge.Core.DirCon;

namespace TrainerBridge.Tests;

public class DirConTests
{
    [Fact]
    public void UuidIsBigEndianCanonical()
    {
        var b = DirConPacket.Uuid(Uuids.FtmsService);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x18, 0x26, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0x80, 0x5F, 0x9B, 0x34, 0xFB }, b);
        Assert.Equal(Uuids.FtmsService, DirConPacket.Uuid(b));
    }

    [Fact]
    public void PacketRoundTripAndPartialFrames()
    {
        var p = new DirConPacket(DirConMsg.Read, 7, DirConRc.Success, DirConPacket.Uuid(Uuids.FtmsFeature));
        var bytes = p.Encode();
        Assert.Equal(new byte[] { 1, 3, 7, 0, 0, 16 }, bytes[..6]);
        Assert.False(DirConPacket.TryParse(bytes.AsSpan(0, 10), out _, out _, out _));
        var two = bytes.Concat(bytes).ToArray();
        Assert.True(DirConPacket.TryParse(two, out var q, out int used, out byte ver));
        Assert.Equal(22, used);
        Assert.Equal(1, ver);
        Assert.Equal(DirConMsg.Read, q!.Id);
        Assert.Equal(7, q.Seq);
    }

    [Fact]
    public async Task ServerAnswersLikeAKickr()
    {
        byte[]? written = null;
        var services = new[]
        {
            new VirtualService(Uuids.FtmsService,
                new VirtualCharacteristic(Uuids.FtmsFeature, DirConProps.Read) { OnRead = () => Ftms.Feature(0x4003, 0x200C) },
                new VirtualCharacteristic(Uuids.IndoorBikeData, DirConProps.Notify) { OnSubscribed = () => [0x44, 0x00] },
                new VirtualCharacteristic(Uuids.FtmsControlPoint, DirConProps.Write | DirConProps.Indicate)
                {
                    OnWrite = d => { written = d; return new WriteResult(DirConRc.Success, Ftms.Response(d[0], FtmsResult.Success)); },
                    NotifyAlways = true,
                }),
        };
        await using var server = new DirConServer(services, 0, IPAddress.Loopback);
        server.Start();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        var s = tcp.GetStream();
        var reader = new FrameReader(s);

        async Task<DirConPacket> Ask(DirConMsg id, byte seq, byte[] payload)
        {
            await s.WriteAsync(new DirConPacket(id, seq, DirConRc.Success, payload).Encode());
            return await reader.NextAsync();
        }

        var svc = await Ask(DirConMsg.DiscoverServices, 1, []);
        Assert.Equal(1, svc.Seq);
        Assert.Equal(Uuids.FtmsService, DirConPacket.Uuid(svc.Payload));

        var chars = await Ask(DirConMsg.DiscoverCharacteristics, 2, DirConPacket.Uuid(Uuids.FtmsService));
        Assert.Equal(16 + 3 * 17, chars.Payload.Length);
        Assert.Equal((byte)(DirConProps.Write | DirConProps.Indicate), chars.Payload[16 + 2 * 17 + 16]);

        var read = await Ask(DirConMsg.Read, 3, DirConPacket.Uuid(Uuids.FtmsFeature));
        Assert.Equal(Ftms.Feature(0x4003, 0x200C), read.Payload[16..]);

        // Enable 2AD2: response with the UUID, then one data frame
        var en = await Ask(DirConMsg.EnableNotifications, 4, DirConPacket.Concat(DirConPacket.Uuid(Uuids.IndoorBikeData), [1]));
        Assert.Equal(DirConRc.Success, en.Rc);
        Assert.Equal(16, en.Payload.Length);
        var first = await reader.NextAsync();
        Assert.Equal(DirConMsg.Notification, first.Id);
        Assert.Equal(Uuids.IndoorBikeData, DirConPacket.Uuid(first.Payload));

        // Control point write without enabling indications (MyWhoosh): the write response, then the reply indicated anyway
        var w1 = await Ask(DirConMsg.Write, 5, DirConPacket.Concat(DirConPacket.Uuid(Uuids.FtmsControlPoint), Ftms.RequestControl()));
        Assert.Equal(DirConRc.Success, w1.Rc);
        Assert.Equal(16, w1.Payload.Length);
        var granted = await reader.NextAsync();
        Assert.Equal(DirConMsg.Notification, granted.Id);
        Assert.Equal(Uuids.FtmsControlPoint, DirConPacket.Uuid(granted.Payload));
        Assert.Equal(new byte[] { 0x80, 0x00, 0x01 }, granted.Payload[16..]);
        // ...and the engine's repeat of the last reply reaches it too
        server.Notify(Uuids.FtmsControlPoint, [0x80, 0x00, 0x01]);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x01 }, (await reader.NextAsync()).Payload[16..]);

        await Ask(DirConMsg.EnableNotifications, 6, DirConPacket.Concat(DirConPacket.Uuid(Uuids.FtmsControlPoint), [1]));
        var w2 = await Ask(DirConMsg.Write, 7, DirConPacket.Concat(DirConPacket.Uuid(Uuids.FtmsControlPoint), Ftms.SetTargetPower(180)));
        Assert.Equal(7, w2.Seq);
        var ind = await reader.NextAsync();
        Assert.Equal(DirConMsg.Notification, ind.Id);
        Assert.Equal(new byte[] { 0x80, 0x05, 0x01 }, ind.Payload[16..]);
        Assert.Equal(Ftms.SetTargetPower(180), written);

        // Unknown characteristic
        var bad = await Ask(DirConMsg.Read, 8, DirConPacket.Uuid(Uuids.Short(0x2A37)));
        Assert.Equal(DirConRc.CharacteristicNotFound, bad.Rc);

        // Notify goes only to subscribed characteristics
        server.Notify(Uuids.IndoorBikeData, [0x44, 0x00, 1, 2]);
        var data = await reader.NextAsync();
        Assert.Equal(new byte[] { 0x44, 0x00, 1, 2 }, data.Payload[16..]);
    }

    static VirtualService[] Simple(Func<byte[]?>? onSubscribed = null) =>
    [
        new VirtualService(Uuids.FtmsService,
            new VirtualCharacteristic(Uuids.FtmsFeature, DirConProps.Read) { OnRead = () => [1, 2, 3, 4] },
            new VirtualCharacteristic(Uuids.IndoorBikeData, DirConProps.Notify) { OnSubscribed = onSubscribed, Quiet = true },
            new VirtualCharacteristic(Uuids.FtmsControlPoint, DirConProps.Write | DirConProps.Indicate)
                { OnWrite = d => new WriteResult(DirConRc.Success, Ftms.Response(d[0], FtmsResult.Success)), NotifyAlways = true, Quiet = true }),
    ];

    static async Task<(TcpClient Tcp, FrameReader Reader)> ConnectAsync(TcpServer server, int receiveBuffer = 0)
    {
        var tcp = new TcpClient();
        if (receiveBuffer > 0) tcp.ReceiveBufferSize = receiveBuffer;
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        return (tcp, new FrameReader(tcp.GetStream()));
    }

    static async Task<DirConPacket> AskAsync(TcpClient tcp, FrameReader reader, DirConMsg id, byte seq, byte[] payload)
    {
        await tcp.GetStream().WriteAsync(new DirConPacket(id, seq, DirConRc.Success, payload).Encode());
        return await reader.NextAsync();
    }

    [Fact]
    public async Task ClientsAreCountedInTheOrderTheyComeAndGo()
    {
        await using var server = new DirConServer(Simple(), 0, IPAddress.Loopback);
        var counts = new List<int>();
        server.ClientsChanged += n => { lock (counts) counts.Add(n); };
        server.Start();
        bool Saw(params int[] expected) { lock (counts) return counts.SequenceEqual(expected); }

        var (a, ra) = await ConnectAsync(server);
        Assert.True(SpinWait.SpinUntil(() => Saw(1), 10_000));
        var (b, rb) = await ConnectAsync(server);
        Assert.True(SpinWait.SpinUntil(() => Saw(1, 2), 10_000));
        Assert.Equal(2, server.ClientCount);
        Assert.Equal(new byte[] { 7 }, (await AskAsync(a, ra, DirConMsg.Echo, 1, [7])).Payload);
        Assert.Equal(new byte[] { 8 }, (await AskAsync(b, rb, DirConMsg.Echo, 1, [8])).Payload);
        a.Dispose();
        Assert.True(SpinWait.SpinUntil(() => Saw(1, 2, 1), 10_000));
        b.Dispose();
        Assert.True(SpinWait.SpinUntil(() => Saw(1, 2, 1, 0), 10_000));
        Assert.Equal(0, server.ClientCount);

        // many coming and going at once: the last count raised is the real one
        lock (counts) counts.Clear();
        var many = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => ConnectAsync(server)));
        Assert.True(SpinWait.SpinUntil(() => { lock (counts) return counts.Count == 20; }, 10_000));
        Parallel.ForEach(many, c => c.Tcp.Dispose());
        Assert.True(SpinWait.SpinUntil(() => { lock (counts) return counts.Count == 40; }, 10_000));
        lock (counts) Assert.Equal(0, counts[^1]);
        Assert.Equal(0, server.ClientCount);
    }

    [Fact]
    public async Task AClientGoneMidFrameEndsOnlyItsOwnSession()
    {
        await using var server = new DirConServer(Simple(), 0, IPAddress.Loopback);
        server.Start();
        var (stays, reader) = await ConnectAsync(server);
        using (var gone = new TcpClient())
        {
            await gone.ConnectAsync(IPAddress.Loopback, server.Port);
            var frame = new DirConPacket(DirConMsg.Read, 1, DirConRc.Success, DirConPacket.Uuid(Uuids.FtmsFeature)).Encode();
            await gone.GetStream().WriteAsync(frame.AsMemory(0, 9));   // the header and 3 of the 16 payload bytes
            Assert.True(SpinWait.SpinUntil(() => server.ClientCount == 2, 10_000));
        }
        Assert.True(SpinWait.SpinUntil(() => server.ClientCount == 1, 10_000));
        var read = await AskAsync(stays, reader, DirConMsg.Read, 2, DirConPacket.Uuid(Uuids.FtmsFeature));
        Assert.Equal(DirConRc.Success, read.Rc);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, read.Payload[16..]);
        stays.Dispose();
    }

    [Fact]
    public async Task DisposingTheServerClosesItsClients()
    {
        var server = new DirConServer(Simple(), 0, IPAddress.Loopback);
        var counts = new System.Collections.Concurrent.ConcurrentQueue<int>();
        server.ClientsChanged += counts.Enqueue;
        server.Start();
        var (tcp, reader) = await ConnectAsync(server);
        Assert.Equal(DirConRc.Success, (await AskAsync(tcp, reader, DirConMsg.Echo, 1, [1])).Rc);

        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, server.ClientCount);
        Assert.Equal(0, counts.Last());
        await Assert.ThrowsAsync<IOException>(reader.NextAsync);   // closed from the server's side
        tcp.Dispose();
    }

    [Fact]
    public async Task AClientThatStopsReadingIsClosedAndHoldsUpNobodyElse()
    {
        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new DirConServer(Simple(() => { subscribed.TrySetResult(); return null; }), 0, IPAddress.Loopback)
        {
            WriteTimeout = TimeSpan.FromMilliseconds(500),
        };
        server.Start();
        // it enables the bike data, then never reads again (MyWhoosh hung with its socket open)
        var (stuck, _) = await ConnectAsync(server, receiveBuffer: 1024);
        await stuck.GetStream().WriteAsync(new DirConPacket(DirConMsg.EnableNotifications, 1, DirConRc.Success,
            DirConPacket.Concat(DirConPacket.Uuid(Uuids.IndoorBikeData), [1])).Encode());
        await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (other, reader) = await ConnectAsync(server);
        Assert.Equal(DirConRc.Success, (await AskAsync(other, reader, DirConMsg.Echo, 1, [1])).Rc);

        // big frames fill its socket buffers until a write waits; the senders never do
        var big = new byte[60_000];
        var slowest = TimeSpan.Zero;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (server.ClientCount == 2 && DateTime.UtcNow < until)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            server.Notify(Uuids.IndoorBikeData, big);
            server.Notify(Uuids.FtmsControlPoint, [0x80, 0x00, 0x01]);
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(t);
            if (took > slowest) slowest = took;
            await Task.Delay(5);
        }
        Assert.Equal(1, server.ClientCount);
        Assert.True(slowest < TimeSpan.FromSeconds(1), $"a Notify took {slowest}");

        // the other client was served all along: its control point frames wait for it, then the answer
        await other.GetStream().WriteAsync(new DirConPacket(DirConMsg.Echo, 2, DirConRc.Success, [2]).Encode());
        int notes = 0;
        DirConPacket got;
        while ((got = await reader.NextAsync()).Id == DirConMsg.Notification)
        {
            Assert.Equal(Uuids.FtmsControlPoint, DirConPacket.Uuid(got.Payload));
            notes++;
        }
        Assert.True(notes > 0);
        Assert.Equal(DirConMsg.Echo, got.Id);
        Assert.Equal(new byte[] { 2 }, got.Payload);
        stuck.Dispose();
        other.Dispose();
    }

    [Fact]
    public async Task AFrameOfAnotherVersionIsAnsweredAndTheSessionGoesOn()
    {
        await using var server = new DirConServer(Simple(), 0, IPAddress.Loopback);
        server.Start();
        var (tcp, reader) = await ConnectAsync(server);
        var frame = new DirConPacket(DirConMsg.Read, 5, DirConRc.Success, DirConPacket.Uuid(Uuids.FtmsFeature)).Encode();
        frame[0] = 2;
        await tcp.GetStream().WriteAsync(frame);
        var answer = await reader.NextAsync();
        Assert.Equal(DirConMsg.Read, answer.Id);
        Assert.Equal(5, answer.Seq);
        Assert.Equal(DirConRc.UnknownProtocol, answer.Rc);
        Assert.Empty(answer.Payload);
        Assert.Equal(DirConRc.Success, (await AskAsync(tcp, reader, DirConMsg.Read, 6, DirConPacket.Uuid(Uuids.FtmsFeature))).Rc);
        tcp.Dispose();
    }

    [Fact]
    public async Task AHandlerThatThrowsCostsOnlyItsRequestAnErrorAnswer()
    {
        var services = new[]
        {
            new VirtualService(Uuids.FtmsService,
                new VirtualCharacteristic(Uuids.FtmsFeature, DirConProps.Read) { OnRead = () => throw new InvalidOperationException("read") },
                new VirtualCharacteristic(Uuids.TrainingStatus, DirConProps.Read) { OnRead = () => [0x00, 0x01] },
                new VirtualCharacteristic(Uuids.IndoorBikeData, DirConProps.Notify) { OnSubscribed = () => throw new InvalidOperationException("subscribe") },
                new VirtualCharacteristic(Uuids.FtmsControlPoint, DirConProps.Write | DirConProps.Indicate) { OnWrite = _ => throw new InvalidOperationException("write") }),
        };
        await using var server = new DirConServer(services, 0, IPAddress.Loopback);
        server.Start();
        var (tcp, reader) = await ConnectAsync(server);

        var read = await AskAsync(tcp, reader, DirConMsg.Read, 1, DirConPacket.Uuid(Uuids.FtmsFeature));
        Assert.Equal((DirConMsg.Read, (byte)1, DirConRc.UnexpectedError), (read.Id, read.Seq, read.Rc));
        var enable = await AskAsync(tcp, reader, DirConMsg.EnableNotifications, 2, DirConPacket.Concat(DirConPacket.Uuid(Uuids.IndoorBikeData), [1]));
        Assert.Equal((DirConMsg.EnableNotifications, (byte)2, DirConRc.UnexpectedError), (enable.Id, enable.Seq, enable.Rc));
        var write = await AskAsync(tcp, reader, DirConMsg.Write, 3, DirConPacket.Concat(DirConPacket.Uuid(Uuids.FtmsControlPoint), Ftms.RequestControl()));
        Assert.Equal((DirConMsg.Write, (byte)3, DirConRc.UnexpectedError), (write.Id, write.Seq, write.Rc));

        // the session is still up and answers the next request
        var ok = await AskAsync(tcp, reader, DirConMsg.Read, 4, DirConPacket.Uuid(Uuids.TrainingStatus));
        Assert.Equal(DirConRc.Success, ok.Rc);
        Assert.Equal(new byte[] { 0x00, 0x01 }, ok.Payload[16..]);
        Assert.Equal(1, server.ClientCount);
        // a failed enable enabled nothing
        server.Notify(Uuids.IndoorBikeData, [0x44, 0x00]);
        var next = await AskAsync(tcp, reader, DirConMsg.Echo, 5, [5]);
        Assert.Equal(DirConMsg.Echo, next.Id);
        tcp.Dispose();
    }

    [Fact]
    public async Task AClientSendingNoDirConIsClosed()
    {
        await using var server = new DirConServer(Simple(), 0, IPAddress.Loopback);
        server.Start();
        var (stays, reader) = await ConnectAsync(server);
        var (http, httpReader) = await ConnectAsync(server);
        Assert.True(SpinWait.SpinUntil(() => server.ClientCount == 2, 10_000));
        await http.GetStream().WriteAsync("GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray());   // reads as a frame of 12064 bytes
        await Assert.ThrowsAsync<IOException>(httpReader.NextAsync);
        Assert.True(SpinWait.SpinUntil(() => server.ClientCount == 1, 10_000));
        Assert.Equal(DirConRc.Success, (await AskAsync(stays, reader, DirConMsg.Echo, 1, [1])).Rc);
        http.Dispose();
        stays.Dispose();
    }

    sealed class FrameReader(NetworkStream s)
    {
        readonly List<byte> _buf = new();

        public async Task<DirConPacket> NextAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var tmp = new byte[1024];
            while (true)
            {
                if (DirConPacket.TryParse(_buf.ToArray(), out var p, out int used, out _))
                {
                    _buf.RemoveRange(0, used);
                    return p!;
                }
                int n = await s.ReadAsync(tmp, cts.Token);
                if (n == 0) throw new IOException("closed");
                _buf.AddRange(tmp.AsSpan(0, n).ToArray());
            }
        }
    }
}
