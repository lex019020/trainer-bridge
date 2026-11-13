using System.Net.Sockets;
using System.Text;
using TrainerBridge.Core;

namespace TrainerBridge;

/// <summary>Talks to the running bridge over its local control port (one text line in, text out).</summary>
static class ControlClient
{
    public static int Send(string command)
    {
        var cfg = BridgeConfig.Load();
        try
        {
            using var tcp = new TcpClient();
            if (!tcp.ConnectAsync("127.0.0.1", cfg.ControlPort).Wait(TimeSpan.FromSeconds(2))) throw new SocketException();
            using var s = tcp.GetStream();
            s.ReadTimeout = 15000;
            var bytes = Encoding.UTF8.GetBytes(command.Trim() + "\n");
            s.Write(bytes);
            using var r = new StreamReader(s, Encoding.UTF8);
            Console.WriteLine(r.ReadToEnd().TrimEnd());
            return 0;
        }
        catch (Exception ex) when (ex is SocketException or AggregateException or IOException)
        {
            Console.WriteLine("The bridge is not running.");
            return 3;
        }
    }

    public static bool IsBridgeRunning()
    {
        var cfg = BridgeConfig.Load();
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync("127.0.0.1", cfg.ControlPort).Wait(TimeSpan.FromMilliseconds(500)) && tcp.Connected;
        }
        catch { return false; }
    }
}
