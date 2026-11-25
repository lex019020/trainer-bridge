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

    sealed class FrameReader(NetworkStream s)
    {
        readonly List<byte> _buf = new();

        public async Task<DirConPacket> NextAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
