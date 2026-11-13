using System.Net;
using System.Net.Sockets;
using System.Text;
using TrainerBridge.Core;

namespace TrainerBridge;

/// <summary>Local text control port (127.0.0.1 only): status, shutdown, gear, app (test commands).</summary>
sealed class ControlServer : IDisposable
{
    readonly TcpListener _listener;
    readonly Func<string, string> _handle;
    readonly CancellationTokenSource _cts = new();

    public ControlServer(int port, Func<string, string> handle)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _handle = handle;
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var tcp = await _listener.AcceptTcpClientAsync(_cts.Token);
                using var s = tcp.GetStream();
                using var reader = new StreamReader(s, Encoding.UTF8, leaveOpen: true);
                var readLine = reader.ReadLineAsync(_cts.Token).AsTask();
                if (await Task.WhenAny(readLine, Task.Delay(3000, _cts.Token)) != readLine) continue;
                var line = (await readLine ?? "").Trim();
                string reply;
                try { reply = _handle(line); }
                catch (Exception ex) { reply = "error: " + ex.Message; }
                var bytes = Encoding.UTF8.GetBytes(reply + "\n");
                await s.WriteAsync(bytes, _cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { Log.Warn($"control: {ex.Message}"); }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}
