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
        for (int i = 0; i < 500 && (server.ClientCount == 0 || server.AppInfo is null); i++) await Task.Delay(20);
        Assert.Equal("MyWhoosh 1, buttons all", server.AppInfo);

        server.Button(0x18, true);
        server.Button(0x18, false);
        var got = new byte[6];
        int read = 0;
        using var cts = new CancellationTokenSource(2000);
        while (read < 6) read += await s.ReadAsync(got.AsMemory(read), cts.Token);
        Assert.Equal(new byte[] { 0x01, 0x18, 0x01, 0x01, 0x18, 0x00 }, got);
    }
}
