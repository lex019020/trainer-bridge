using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Net;

/// <summary>
/// Announces DirCon (_wahoo-fitness-tnp._tcp via <c>dns-sd -P</c>) and OpenBikeControl (_openbikecontrol._tcp via
/// <c>dns-sd -R</c>) using macOS's built-in <c>/usr/bin/dns-sd</c>. Keeps registrations alive across IP changes and
/// kills all child <c>dns-sd</c> processes on exit.
/// </summary>
sealed class MacMdnsAdvertiser : IMdnsAdvertiser
{
    static readonly TimeSpan Period = TimeSpan.FromSeconds(5);
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);
    const string Exe = "/usr/bin/dns-sd";

    sealed class Registration(string what, string[] args)
    {
        public string What { get; } = what;
        public string[] Args { get; } = args;
        public Process? Proc;
        public DateTime StartedUtc, NextTryUtc;
        public TimeSpan Backoff = Period;
        public bool Running => Proc is { HasExited: false };
    }

    readonly object _gate = new();
    (string Name, int Port, string Serial)? _trainer;
    Registration? _dircon;
    readonly List<Registration> _services = new();
    Timer? _timer;
    bool _disposed, _noExe, _noLan, _changePending;
    volatile string? _problem;
    volatile bool _running;

    public MacMdnsAdvertiser()
    {
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public string? HostName { get; private set; }
    public IPAddress? Address { get; private set; }
    public bool IsRunning => _running;
    public string? Problem => _problem;

    public bool Start(string instanceName, int port, string serial)
    {
        lock (_gate)
        {
            _trainer = (instanceName, port, serial);
            HostName = instanceName.Replace(' ', '-');
            Check();
            return _dircon?.Running == true;
        }
    }

    public bool StartService(string instanceName, string type, int port, params string[] txt)
    {
        lock (_gate)
        {
            var r = new Registration($"\"{instanceName}\" {type} port {port} ({string.Join(' ', txt)})",
                ["-R", instanceName, type, "local", port.ToString(), .. txt]);
            _services.Add(r);
            Check();
            return r.Running;
        }
    }

    void Check()
    {
        if (_disposed) return;
        if (_timer is null)
        {
            _timer = new Timer(_ => Tick(), null, Period, Period);
            try { NetworkChange.NetworkAddressChanged += OnAddressChanged; }
            catch (Exception ex) { Log.Warn($"mdns: no address change events ({ex.Message}): checking every {Period.TotalSeconds:0} s only"); }
        }
        bool noExe = !File.Exists(Exe);
        if (noExe && !_noExe) Log.Error("mdns: /usr/bin/dns-sd not found");
        _noExe = noExe;
        if (!noExe)
        {
            var now = DateTime.UtcNow;
            if (_trainer is { } t) CheckTrainer(t.Name, t.Port, t.Serial, now);
            foreach (var r in _services) Keep(r, now);
        }
        bool trainerUp = _trainer is null || _dircon?.Running == true;
        bool servicesUp = _services.All(r => r.Running);
        _running = (_trainer is not null || _services.Count > 0) && trainerUp && servicesUp;
        _problem = _noExe ? "No dns-sd"
            : _noLan ? "No LAN address yet (Wi-Fi?)"
            : !trainerUp || !servicesUp ? "Bonjour not running (dns-sd exits)"
            : null;
    }

    void CheckTrainer(string name, int port, string serial, DateTime now)
    {
        var (ip, mac) = PickLanAddress();
        if (ip is null)
        {
            if (!_noLan)
                Log.Warn(_dircon is null ? "mdns: no LAN IPv4 address yet: the trainer is announced once there is one"
                    : $"mdns: LAN address {Address} gone: the trainer is announced again once there is an address");
            _noLan = true;
            Kill(_dircon);
            _dircon = null;
            Address = null;
            return;
        }
        _noLan = false;
        if (_dircon is not null && ip.Equals(Address)) { Keep(_dircon, now); return; }
        if (_dircon is not null) Log.Info($"mdns: LAN address now {ip} (was {Address}): announcing that");
        Kill(_dircon);
        Address = ip;
        string[] txt =
        [
            "ble-service-uuids=0x1826,0x1818",
            $"mac-address={mac}",
            $"serial-number={serial}",
        ];
        _dircon = new Registration($"\"{name}\" _wahoo-fitness-tnp._tcp port {port} host {HostName}.local {ip} ({string.Join(' ', txt)})",
            ["-P", name, "_wahoo-fitness-tnp._tcp", "local", port.ToString(), HostName + ".local", ip.ToString(), .. txt]);
        Launch(_dircon, now);
    }

    void Keep(Registration r, DateTime now)
    {
        if (r.Running)
        {
            if (now - r.StartedUtc > MaxBackoff) r.Backoff = Period;
            return;
        }
        if (now < r.NextTryUtc) return;
        if (r.Proc is { } old) Log.Warn($"mdns: dns-sd for {r.What} exited ({ExitCode(old)}): registering again");
        Launch(r, now);
    }

    void Launch(Registration r, DateTime now)
    {
        r.Proc?.Dispose();
        r.Proc = null;
        r.StartedUtc = now;
        r.NextTryUtc = now + r.Backoff;
        r.Backoff = r.Backoff * 2 < MaxBackoff ? r.Backoff * 2 : MaxBackoff;
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in r.Args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi);
            if (p is null) { Log.Error("mdns: dns-sd did not start"); return; }
            p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info($"mdns: {e.Data.Trim()}"); };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Warn($"mdns: {e.Data.Trim()}"); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            r.Proc = p;
            Log.Info($"mdns: registering {r.What}");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Error($"mdns: dns-sd did not start: {ex.Message}");
        }
    }

    static string ExitCode(Process p)
    {
        try { return $"code {p.ExitCode}"; } catch (InvalidOperationException) { return "code ?"; }
    }

    static void Kill(Registration? r)
    {
        if (r?.Proc is not { } p) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(1000);
            }
        }
        catch { }
        p.Dispose();
        r.Proc = null;
    }

    void Tick()
    {
        try
        {
            lock (_gate)
            {
                _changePending = false;
                Check();
            }
        }
        catch (Exception ex) { Log.Warn($"mdns: check: {ex.Message}"); }
    }

    void OnAddressChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || _changePending) return;
            _changePending = true;
            _timer?.Change(Settle, Period);
        }
    }

    void OnProcessExit(object? sender, EventArgs e) => Dispose();

    static bool IsHome(IPAddress ip) => ip.GetAddressBytes() switch
    {
        [192, 168, ..] or [10, ..] => true,
        [172, var b, ..] => b is >= 16 and <= 31,
        _ => false,
    };

    static bool IsIgnoredInterface(string name) =>
        name.StartsWith("lo", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("utun", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("awdl", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("llw", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("anpi", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ap", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("gif", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("stf", StringComparison.OrdinalIgnoreCase);

    static int InterfacePriority(string name) =>
        name.Equals("en0", StringComparison.OrdinalIgnoreCase) ? 0
        : name.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 1
        : 2;

    /// <summary>
    /// Picks the best operational non-loopback IPv4 LAN interface on macOS (preferring home RFC1918 addresses on
    /// en0 / en*, never link-local 169.254/16 or VPN/virtual interfaces).
    /// </summary>
    public static (IPAddress? ip, string mac) PickLanAddress()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && !IsIgnoredInterface(n.Name))
            .Select(n => (n, ip: n.GetIPProperties().UnicastAddresses.Select(u => u.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork
                                     && !IPAddress.IsLoopback(a)
                                     && a.GetAddressBytes()[0..2] is not [169, 254])))
            .Where(x => x.ip is not null)
            .OrderBy(x => IsHome(x.ip!) ? 0 : 1)
            .ThenBy(x => InterfacePriority(x.n.Name));

        foreach (var (n, ip) in candidates)
        {
            var bytes = n.GetPhysicalAddress().GetAddressBytes();
            var mac = bytes.Length == 6
                ? string.Join(":", bytes.Select(b => b.ToString("X2")))
                : "02:00:00:42:42:01";
            return (ip, mac);
        }
        return (null, "02:00:00:42:42:01");
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { NetworkChange.NetworkAddressChanged -= OnAddressChanged; } catch { }
            _timer?.Dispose();
            _timer = null;
            Kill(_dircon);
            _dircon = null;
            foreach (var r in _services) Kill(r);
            _services.Clear();
            _running = false;
        }
    }
}
