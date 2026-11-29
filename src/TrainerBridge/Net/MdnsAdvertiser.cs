using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Net;

/// <summary>
/// Announces the bridge as a Wahoo DirCon device through Apple Bonjour (dns-sd.exe -P).
/// MyWhoosh only accepts a device whose SRV host equals the instance name with spaces replaced by hyphens and which
/// has an IPv4 A record, so the bridge registers a proxy host record of its own ("Trainer-Bridge.local").
/// dns-sd runs in a job object, so it ends together with the bridge even after a crash.
/// </summary>
sealed class MdnsAdvertiser : IMdnsAdvertiser
{
    Process? _proc;
    readonly List<Process> _extra = new();
    IntPtr _job;

    public string? HostName { get; private set; }
    public IPAddress? Address { get; private set; }

    public bool Start(string instanceName, int port, string serial)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "dns-sd.exe");
        if (!File.Exists(exe)) { Log.Error("mdns: dns-sd.exe not found (is Bonjour installed?)"); return false; }
        var (ip, mac) = PickLanAddress();
        if (ip is null) { Log.Error("mdns: no LAN IPv4 address"); return false; }
        Address = ip;
        HostName = instanceName.Replace(' ', '-');
        string[] txt =
        [
            "ble-service-uuids=0x1826,0x1818",
            $"mac-address={mac}",
            $"serial-number={serial}",
        ];
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-P", instanceName, "_wahoo-fitness-tnp._tcp", "local", port.ToString(), HostName + ".local", ip.ToString() }.Concat(txt))
            psi.ArgumentList.Add(a);
        _proc = Launch(psi);
        if (_proc is null) return false;
        Log.Info($"mdns: registering \"{instanceName}\" _wahoo-fitness-tnp._tcp port {port} host {HostName}.local {ip} ({string.Join(' ', txt)})");
        return true;
    }

    /// <summary>
    /// A plain service on this machine's own host name (dns-sd -R). MyWhoosh resolves an OpenBikeControl controller
    /// through Bonjour's name provider, which only answers for registrations of the Bonjour service itself.
    /// </summary>
    public bool StartService(string instanceName, string type, int port, params string[] txt)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "dns-sd.exe");
        if (!File.Exists(exe)) return false;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-R", instanceName, type, "local", port.ToString() }.Concat(txt)) psi.ArgumentList.Add(a);
        var p = Launch(psi);
        if (p is null) return false;
        _extra.Add(p);
        Log.Info($"mdns: registering \"{instanceName}\" {type} port {port} ({string.Join(' ', txt)})");
        return true;
    }

    Process? Launch(ProcessStartInfo psi)
    {
        var p = Process.Start(psi);
        if (p is null) { Log.Error("mdns: dns-sd did not start"); return null; }
        AddToJob(p);
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info($"mdns: {e.Data.Trim()}"); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Warn($"mdns: {e.Data.Trim()}"); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public bool IsRunning => _proc is { HasExited: false };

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
        foreach (var p in _extra.Append(_proc))
        {
            try { if (p is { HasExited: false }) p.Kill(); } catch { }
            p?.Dispose();
        }
        _extra.Clear();
        _proc = null;
        if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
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
