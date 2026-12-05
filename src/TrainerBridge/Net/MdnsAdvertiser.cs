using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Net;

/// <summary>
/// Announces the bridge as a Wahoo DirCon device through Apple Bonjour (dns-sd.exe -P), and other services with -R.
/// MyWhoosh only accepts a device whose SRV host equals the instance name with spaces replaced by hyphens and which
/// has an IPv4 A record, so the bridge registers a proxy host record of its own ("Trainer-Bridge.local").
/// The registrations are kept up: the bridge starts at sign-in, often before Wi-Fi, so without a LAN address it tries
/// again every few seconds; when the address changes (a new DHCP lease, wired instead of Wi-Fi) it registers the new
/// one; a dns-sd that exited (the Bonjour service restarted) starts again, less often while it keeps exiting.
/// dns-sd runs in a job object, so it ends together with the bridge even after a crash.
/// </summary>
sealed class MdnsAdvertiser : IMdnsAdvertiser
{
    static readonly TimeSpan Period = TimeSpan.FromSeconds(5);
    /// <summary>After an address change: the new address settles first (several changes come in a row).</summary>
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);
    static readonly string Exe = Path.Combine(Environment.SystemDirectory, "dns-sd.exe");

    /// <summary>One dns-sd registration kept running.</summary>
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
    System.Threading.Timer? _timer;
    IntPtr _job;
    bool _disposed, _noExe, _noLan, _changePending;
    volatile string? _problem;
    volatile bool _running;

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

    /// <summary>
    /// A plain service on this machine's own host name (dns-sd -R). MyWhoosh resolves an OpenBikeControl controller
    /// through Bonjour's name provider, which only answers for registrations of the Bonjour service itself.
    /// </summary>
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

    /// <summary>Registers what should be and is not (under <see cref="_gate"/>), then updates the state for the status.</summary>
    void Check()
    {
        if (_disposed) return;
        if (_timer is null)
        {
            _timer = new System.Threading.Timer(_ => Tick(), null, Period, Period);
            try { NetworkChange.NetworkAddressChanged += OnAddressChanged; }
            catch (NetworkInformationException ex) { Log.Warn($"mdns: no address change events ({ex.Message}): checking every {Period.TotalSeconds:0} s only"); }
        }
        bool noExe = !File.Exists(Exe);
        if (noExe && !_noExe) Log.Error("mdns: dns-sd.exe not found (is Bonjour installed?)");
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
        _problem = _noExe ? "No Bonjour (dns-sd)"
            : _noLan ? "No LAN address yet (Wi-Fi?)"
            : !trainerUp || !servicesUp ? "Bonjour not running (dns-sd exits)"
            : null;
    }

    /// <summary>The DirCon registration, for the LAN address there is now.</summary>
    void CheckTrainer(string name, int port, string serial, DateTime now)
    {
        var (ip, mac) = PickLanAddress();
        if (ip is null)
        {
            if (!_noLan)
                Log.Warn(_dircon is null ? "mdns: no LAN IPv4 address yet: the trainer is announced once there is one"
                    : $"mdns: LAN address {Address} gone: the trainer is announced again once there is an address");
            _noLan = true;
            Kill(_dircon);   // a record with an address that no longer works only misleads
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

    /// <summary>
    /// Starts a dns-sd that exited again: at the next check the first time, then less often (up to once a minute) while
    /// it keeps exiting (the Bonjour service stopped: each one fails at once).
    /// </summary>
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
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in r.Args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi);
            if (p is null) { Log.Error("mdns: dns-sd did not start"); return; }
            AddToJob(p);
            p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info($"mdns: {e.Data.Trim()}"); };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Warn($"mdns: {e.Data.Trim()}"); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            r.Proc = p;
            Log.Info($"mdns: registering {r.What}");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Error($"mdns: dns-sd did not start: {ex.Message}"); }
    }

    static string ExitCode(Process p)
    {
        try { return $"code {p.ExitCode}"; } catch (InvalidOperationException) { return "code ?"; }
    }

    /// <summary>Ends its dns-sd, and with it Bonjour's registration.</summary>
    static void Kill(Registration? r)
    {
        if (r?.Proc is not { } p) return;
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1000); } } catch { }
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
        catch (Exception ex) { Log.Warn($"mdns: check: {ex.Message}"); }   // a timer callback must not throw
    }

    void OnAddressChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || _changePending) return;
            _changePending = true;   // the changes that follow within Settle wait for this one check
            _timer?.Change(Settle, Period);
        }
    }

    /// <summary>A private (home network) IPv4 address.</summary>
    static bool IsHome(IPAddress ip) => ip.GetAddressBytes() switch
    {
        [192, 168, ..] or [10, ..] => true,
        [172, var b, ..] => b is >= 16 and <= 31,
        _ => false,
    };

    /// <summary>
    /// The operational Ethernet/Wi-Fi interface with an IPv4 address and a gateway (not virtual adapters) that MyWhoosh
    /// on the home network can reach: a home address (192.168/16, 10/8, 172.16/12) before any other (a VPN adapter such
    /// as a VPN's 26.x also looks like Ethernet with a gateway), wired before Wi-Fi; never a link-local 169.254 one.
    /// </summary>
    public static (IPAddress? ip, string mac) PickLanAddress()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                        && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                        && !n.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase))
            .Select(n => (n, p: n.GetIPProperties()))
            .Where(x => x.p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .Select(x => (x.n, ip: x.p.UnicastAddresses.Select(u => u.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && a.GetAddressBytes()[0..2] is not [169, 254])))
            .Where(x => x.ip is not null)
            .OrderBy(x => IsHome(x.ip!) ? 0 : 1)
            .ThenBy(x => x.n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0);
        foreach (var (n, ip) in candidates)
        {
            var mac = string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            return (ip, mac);
        }
        return (null, "00:00:00:00:00:00");
    }

    void AddToJob(Process p)
    {
        try
        {
            if (_job != IntPtr.Zero) { AssignProcessToJobObject(_job, p.Handle); return; }
            _job = CreateJobObject(IntPtr.Zero, null);
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(_job, 9, ptr, (uint)size)) Log.Warn("mdns: job limits not set");
            }
            finally { Marshal.FreeHGlobal(ptr); }
            if (!AssignProcessToJobObject(_job, p.Handle)) Log.Warn("mdns: dns-sd not in the job");
        }
        catch (Exception ex) { Log.Warn($"mdns: job: {ex.Message}"); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            _timer?.Dispose();
            Kill(_dircon);
            _dircon = null;
            foreach (var r in _services) Kill(r);
            _services.Clear();
            _running = false;
            if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
