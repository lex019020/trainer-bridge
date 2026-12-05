using System.Net;
using System.Net.Sockets;
using System.Text;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class ObcTests
{
    [Fact]
    public void ParsesAppInfoAndWaitsForSplitMessages()
    {
        var id = Encoding.UTF8.GetBytes("MyWhoosh");
        var ver = Encoding.UTF8.GetBytes("6.3.0");
        var msg = new List<byte> { 0x04, 0x01, (byte)id.Length };
        msg.AddRange(id);
        msg.Add((byte)ver.Length);
        msg.AddRange(ver);
        msg.AddRange([0x03, 0x01, 0x18, 0x19]);
        Assert.Null(ObcServer.ParseAppInfo(msg.Take(10).ToArray(), out _));
        Assert.Equal("MyWhoosh 6.3.0, buttons 0x01 0x18 0x19", ObcServer.ParseAppInfo(msg.ToArray(), out int used));
        Assert.Equal(msg.Count, used);
    }

    [Fact]
    public async Task SendsButtonStateToConnectedApps()
    {
        await using var server = new ObcServer(0);
        server.Start();
        using var tcp = new TcpClient(AddressFamily.InterNetworkV6) { Client = { DualMode = true } };
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        var s = tcp.GetStream();
        // App Info "MyWhoosh 1", all buttons
        byte[] info = [0x04, 0x01, 0x08, .. Encoding.UTF8.GetBytes("MyWhoosh"), 0x01, (byte)'1', 0x00];
        await s.WriteAsync(info);
        Assert.True(SpinWait.SpinUntil(() => server.ClientCount == 1 && server.AppInfo is not null, 10_000));
        Assert.Equal("MyWhoosh 1, buttons all", server.AppInfo);

        server.Button(0x18, true);
        server.Button(0x18, false);
        var got = new byte[6];
        int read = 0;
        using var cts = new CancellationTokenSource(10_000);
        while (read < 6) read += await s.ReadAsync(got.AsMemory(read), cts.Token);
        Assert.Equal(new byte[] { 0x01, 0x18, 0x01, 0x01, 0x18, 0x00 }, got);
    }

    [Fact]
    public async Task AnUnknownMessageLeavesWhatFollowsItInTheSameRead()
    {
        await using var server = new ObcServer(0);
        server.Start();
        using var tcp = new TcpClient(AddressFamily.InterNetworkV6) { Client = { DualMode = true } };
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        // a type this bridge does not know with a body, a ping, and App Info, all in one write
        byte[] all = [0x09, 0x55, 0x66, 0x00, 0x04, 0x01, 0x08, .. Encoding.UTF8.GetBytes("MyWhoosh"), 0x01, (byte)'2', 0x00];
        await tcp.GetStream().WriteAsync(all);
        Assert.True(SpinWait.SpinUntil(() => server.AppInfo is not null, 10_000));
        Assert.Equal("MyWhoosh 2, buttons all", server.AppInfo);
        Assert.NotEqual(default, server.LastPingUtc);

        // the same, message by message
        await using var obc = new ObcServer(0);
        Assert.Equal(3, obc.Consume(all, 1));      // up to the ping
        Assert.Equal(1, obc.Consume(all.AsSpan(3), 1));
        Assert.Equal(all.Length - 4, obc.Consume(all.AsSpan(4), 1));
        Assert.Equal(1, obc.Consume([0x7F], 1));  // alone in its read
    }
}
