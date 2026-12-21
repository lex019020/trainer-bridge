using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using CoreFoundation;
using CoreWlan;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Mac.Net;

/// <summary>
/// Announces DirCon (<c>_wahoo-fitness-tnp._tcp</c> with a proxy A record for <c>&lt;HostName&gt;.local</c>) and
/// OpenBikeControl (<c>_openbikecontrol._tcp</c>) directly in-process via macOS's native <c>&lt;dns_sd.h&gt;</c>
/// (<c>DNSServiceRegister</c> / <c>DNSServiceRegisterRecord</c>).
/// Because registrations live on our process's socket to <c>mDNSResponder</c>, macOS automatically unregisters them on
/// normal exit, crash, Force Quit, or <c>SIGKILL</c> — no child <c>dns-sd</c> processes can be orphaned.
/// </summary>
sealed class MacMdnsAdvertiser : IMdnsAdvertiser
{
    static readonly TimeSpan Period = TimeSpan.FromSeconds(5);
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);

    // <dns_sd.h> constants
    const uint FlagsAdd = 0x2;
    const uint FlagsShared = 0x10;
    const ushort ClassIn = 1;
    const ushort TypeA = 1;

    static readonly DnsServiceRegisterReply RegisterCallback = OnRegisterReply;
    static readonly DnsServiceRegisterRecordReply RecordCallback = OnRecordReply;

    sealed class Registration
    {
        public MacMdnsAdvertiser Owner { get; }
        public string What { get; }
        public string RequestedName { get; }
        public string RegType { get; }
        public int Port { get; }
        public string? ProxyHost { get; }
        public IPAddress? ProxyIp { get; }
        public string[] Txt { get; }

        public IntPtr ServiceRef;
        public IntPtr ConnRef; // only used when ProxyHost + ProxyIp are set (DirCon A record)
        public GCHandle Handle;
        public bool Active;
        public DateTime StartedUtc, NextTryUtc;
        public TimeSpan Backoff = Period;

        public Registration(MacMdnsAdvertiser owner, string what, string name, string regType, int port, string? proxyHost, IPAddress? proxyIp, string[] txt)
        {
            Owner = owner;
            What = what;
            RequestedName = name;
            RegType = regType;
            Port = port;
            ProxyHost = proxyHost;
            ProxyIp = proxyIp;
            Txt = txt;
        }
    }

    readonly DispatchQueue _queue = new("trainerbridge.mdns");
    int _queueThreadId;

    (string Name, int Port, string Serial)? _trainer;
    Registration? _dircon;
    readonly List<Registration> _services = new();
    Timer? _timer;
    bool _noLan, _changePending;
    int _disposed;
    volatile string? _problem;
    volatile bool _running;

    public string? HostName { get; private set; }
    public IPAddress? Address { get; private set; }
    public bool IsRunning => _running;
    public string? Problem => _problem;

    void RunOnQueueSync(Action action)
    {
        if (_queueThreadId == Environment.CurrentManagedThreadId)
        {
            action();
            return;
        }
        _queue.DispatchSync(() =>
        {
            _queueThreadId = Environment.CurrentManagedThreadId;
            try { action(); }
            finally { _queueThreadId = 0; }
        });
    }

    public bool Start(string instanceName, int port, string serial)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        bool ok = false;
        RunOnQueueSync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _trainer = (instanceName, port, serial);
            HostName = instanceName.Replace(' ', '-');
            CheckOnQueue();
            ok = _dircon?.Active == true;
        });
        return ok;
    }

    public bool StartService(string instanceName, string type, int port, params string[] txt)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        bool ok = false;
        RunOnQueueSync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var r = new Registration(
                this,
                $"\"{instanceName}\" {type} port {port} ({string.Join(' ', txt)})",
                instanceName,
                type,
                port,
                proxyHost: null,
                proxyIp: null,
                txt);
            _services.Add(r);
            CheckOnQueue();
            ok = r.Active;
        });
        return ok;
    }

    void CheckOnQueue()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_timer is null)
        {
            _timer = new Timer(_ => Tick(), null, Period, Period);
            try { NetworkChange.NetworkAddressChanged += OnAddressChanged; }
            catch (Exception ex) { Log.Warn($"mdns: no address change events ({ex.Message}): checking every {Period.TotalSeconds:0} s only"); }
        }

        var now = DateTime.UtcNow;
        if (_trainer is { } t) CheckTrainerOnQueue(t.Name, t.Port, t.Serial, now);
        foreach (var r in _services) KeepOnQueue(r, now);

        bool trainerUp = _trainer is null || _dircon?.Active == true;
        bool servicesUp = _services.All(r => r.Active);
        _running = (_trainer is not null || _services.Count > 0) && trainerUp && servicesUp;
        _problem = _noLan ? "No LAN address yet (Wi-Fi?)"
            : !trainerUp || !servicesUp ? "Bonjour not running (mDNSResponder error)"
            : null;
    }

    void CheckTrainerOnQueue(string name, int port, string serial, DateTime now)
    {
        var (ip, mac) = PickLanAddress();
        if (ip is null)
        {
            if (!_noLan)
                Log.Warn(_dircon is null ? "mdns: no LAN IPv4 address yet: the trainer is announced once there is one"
                    : $"mdns: LAN address {Address} gone: the trainer is announced again once there is an address");
            _noLan = true;
            TeardownOnQueue(_dircon);
            _dircon = null;
            Address = null;
            return;
        }
        _noLan = false;
        if (_dircon is not null && ip.Equals(Address)) { KeepOnQueue(_dircon, now); return; }
        if (_dircon is not null) Log.Info($"mdns: LAN address now {ip} (was {Address}): announcing that");
        TeardownOnQueue(_dircon);
        Address = ip;
        string[] txt =
        [
            "ble-service-uuids=0x1826,0x1818",
            $"mac-address={mac}",
            $"serial-number={serial}",
        ];
        string host = HostName + ".local";
        _dircon = new Registration(
            this,
            $"\"{name}\" _wahoo-fitness-tnp._tcp port {port} host {host} {ip} ({string.Join(' ', txt)})",
            name,
            "_wahoo-fitness-tnp._tcp",
            port,
            proxyHost: host,
            proxyIp: ip,
            txt);
        RegisterOnQueue(_dircon, now);
    }

    void KeepOnQueue(Registration r, DateTime now)
    {
        if (r.Active)
        {
            if (now - r.StartedUtc > MaxBackoff) r.Backoff = Period;
            return;
        }
        if (now < r.NextTryUtc) return;
        RegisterOnQueue(r, now);
    }

    void RegisterOnQueue(Registration r, DateTime now)
    {
        TeardownOnQueue(r);
        r.StartedUtc = now;
        r.NextTryUtc = now + r.Backoff;
        r.Backoff = r.Backoff * 2 < MaxBackoff ? r.Backoff * 2 : MaxBackoff;

        r.Handle = GCHandle.Alloc(r);
        IntPtr ctx = GCHandle.ToIntPtr(r.Handle);

        try
        {
            // 1. If a proxy host record is needed (DirCon: Trainer-Bridge.local -> IPv4), register the A record first.
            if (r.ProxyHost is not null && r.ProxyIp is not null)
            {
                int err = DNSServiceCreateConnection(out IntPtr connRef);
                if (err != 0 || connRef == IntPtr.Zero)
                {
                    Log.Error($"mdns: DNSServiceCreateConnection failed ({err}) for {r.What}");
                    TeardownOnQueue(r);
                    return;
                }
                r.ConnRef = connRef;

                var ipBytes = r.ProxyIp.GetAddressBytes();
                err = DNSServiceRegisterRecord(
                    connRef,
                    out _,
                    FlagsShared,
                    interfaceIndex: 0,
                    r.ProxyHost,
                    TypeA,
                    ClassIn,
                    (ushort)ipBytes.Length,
                    ipBytes,
                    ttl: 0,
                    RecordCallback,
                    ctx);
                if (err != 0)
                {
                    Log.Error($"mdns: DNSServiceRegisterRecord({r.ProxyHost} -> {r.ProxyIp}) failed ({err})");
                    TeardownOnQueue(r);
                    return;
                }

                err = DNSServiceSetDispatchQueue(connRef, _queue.Handle);
                if (err != 0)
                {
                    Log.Error($"mdns: DNSServiceSetDispatchQueue (host record) failed ({err})");
                    TeardownOnQueue(r);
                    return;
                }
            }

            // 2. Register the DNS-SD service (SRV + PTR + TXT).
            byte[] txtWire = EncodeTxtRecord(r.Txt);
            ushort portNet = BitConverter.IsLittleEndian
                ? BinaryPrimitives.ReverseEndianness((ushort)r.Port)
                : (ushort)r.Port;
            int regErr = DNSServiceRegister(
                out IntPtr svcRef,
                flags: 0,
                interfaceIndex: 0,
                r.RequestedName,
                r.RegType,
                "local",
                r.ProxyHost,
                portNet,
                (ushort)txtWire.Length,
                txtWire.Length > 0 ? txtWire : null,
                RegisterCallback,
                ctx);
            if (regErr != 0 || svcRef == IntPtr.Zero)
            {
                Log.Error($"mdns: DNSServiceRegister failed ({regErr}) for {r.What}");
                TeardownOnQueue(r);
                return;
            }
            r.ServiceRef = svcRef;

            int qErr = DNSServiceSetDispatchQueue(svcRef, _queue.Handle);
            if (qErr != 0)
            {
                Log.Error($"mdns: DNSServiceSetDispatchQueue (service) failed ({qErr})");
                TeardownOnQueue(r);
                return;
            }

            r.Active = true;
            Log.Info($"mdns: registering {r.What}");
        }
        catch (Exception ex)
        {
            Log.Error($"mdns: register failed for {r.What}: {ex.Message}");
            TeardownOnQueue(r);
        }
    }

    static void TeardownOnQueue(Registration? r)
    {
        if (r is null) return;
        r.Active = false;
        // DNSServiceRefDeallocate must be called on the same DispatchQueue passed to DNSServiceSetDispatchQueue.
        if (r.ServiceRef != IntPtr.Zero)
        {
            DNSServiceRefDeallocate(r.ServiceRef);
            r.ServiceRef = IntPtr.Zero;
        }
        if (r.ConnRef != IntPtr.Zero)
        {
            DNSServiceRefDeallocate(r.ConnRef);
            r.ConnRef = IntPtr.Zero;
        }
        if (r.Handle.IsAllocated)
            r.Handle.Free();
    }

    static void OnRegisterReply(IntPtr sdRef, uint flags, int errorCode, IntPtr namePtr, IntPtr regtypePtr, IntPtr domainPtr, IntPtr context)
    {
        if (context == IntPtr.Zero) return;
        var r = (Registration?)GCHandle.FromIntPtr(context).Target;
        if (r is null || Volatile.Read(ref r.Owner._disposed) != 0 || r.ServiceRef != sdRef) return;

        r.Owner._queueThreadId = Environment.CurrentManagedThreadId;
        try
        {
            if (errorCode != 0)
            {
                Log.Warn($"mdns: service callback error {errorCode} for {r.What} — will retry");
                TeardownOnQueue(r);
                r.Owner.UpdateStatusOnQueue();
                return;
            }

            string actualName = Marshal.PtrToStringUTF8(namePtr) ?? r.RequestedName;
            string regType = Marshal.PtrToStringUTF8(regtypePtr) ?? r.RegType;
            string domain = Marshal.PtrToStringUTF8(domainPtr) ?? "local.";
            if ((flags & FlagsAdd) != 0)
            {
                if (!actualName.Equals(r.RequestedName, StringComparison.Ordinal))
                    Log.Warn($"mdns: registered as \"{actualName}\" (requested \"{r.RequestedName}\") on {regType}{domain} — name conflict?");
                else
                    Log.Info($"mdns: active \"{actualName}\" {regType}{domain}");
            }
            else
            {
                Log.Warn($"mdns: registration removed for \"{actualName}\" {regType}{domain} — will retry");
                TeardownOnQueue(r);
                r.Owner.UpdateStatusOnQueue();
            }
        }
        catch (Exception ex) { Log.Warn($"mdns: register reply: {ex.Message}"); }
        finally { r.Owner._queueThreadId = 0; }
    }

    static void OnRecordReply(IntPtr sdRef, IntPtr recordRef, uint flags, int errorCode, IntPtr context)
    {
        if (context == IntPtr.Zero) return;
        var r = (Registration?)GCHandle.FromIntPtr(context).Target;
        if (r is null || Volatile.Read(ref r.Owner._disposed) != 0 || r.ConnRef != sdRef) return;

        r.Owner._queueThreadId = Environment.CurrentManagedThreadId;
        try
        {
            if (errorCode != 0)
            {
                Log.Warn($"mdns: host record error {errorCode} for {r.ProxyHost} ({r.ProxyIp}) — will retry");
                TeardownOnQueue(r);
                r.Owner.UpdateStatusOnQueue();
            }
        }
        catch (Exception ex) { Log.Warn($"mdns: record reply: {ex.Message}"); }
        finally { r.Owner._queueThreadId = 0; }
    }

    void UpdateStatusOnQueue()
    {
        bool trainerUp = _trainer is null || _dircon?.Active == true;
        bool servicesUp = _services.All(r => r.Active);
        _running = (_trainer is not null || _services.Count > 0) && trainerUp && servicesUp;
        _problem = _noLan ? "No LAN address yet (Wi-Fi?)"
            : !trainerUp || !servicesUp ? "Bonjour not running (mDNSResponder error)"
            : null;
    }

    void Tick()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _queue.DispatchAsync(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                _queueThreadId = Environment.CurrentManagedThreadId;
                try
                {
                    _changePending = false;
                    CheckOnQueue();
                }
                catch (Exception ex) { Log.Warn($"mdns: check: {ex.Message}"); }
                finally { _queueThreadId = 0; }
            });
        }
        catch (ObjectDisposedException) { }
    }

    void OnAddressChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _queue.DispatchAsync(() =>
            {
                if (Volatile.Read(ref _disposed) != 0 || _changePending) return;
                _changePending = true;
                _timer?.Change(Settle, Period);
            });
        }
        catch (ObjectDisposedException) { }
    }

    static byte[] EncodeTxtRecord(string[] entries)
    {
        if (entries.Length == 0) return [];
        using var ms = new MemoryStream();
        foreach (var entry in entries)
        {
            var utf8 = Encoding.UTF8.GetBytes(entry);
            if (utf8.Length > 255) continue;
            ms.WriteByte((byte)utf8.Length);
            ms.Write(utf8, 0, utf8.Length);
        }
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ LAN address selection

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
        || name.StartsWith("stf", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("vmnet", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("vnic", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("feth", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("vboxnet", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("tun", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("tap", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ppp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ipsec", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("pktap", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("docker", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("tailscale", StringComparison.OrdinalIgnoreCase);

    static HashSet<string> GetWifiInterfaceNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var names = CWWiFiClient.InterfaceNames;
            if (names is not null)
            {
                foreach (var n in names)
                    if (!string.IsNullOrWhiteSpace(n)) set.Add(n);
            }
        }
        catch { }
        return set;
    }

    static int InterfacePriority(NetworkInterface nic, HashSet<string> wifiNames)
    {
        bool isWifi = wifiNames.Contains(nic.Name) || nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        if (nic.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return isWifi ? 1 : 0; // prefer wired Ethernet (en*) over Wi-Fi (en*)
        return isWifi ? 2 : 3;
    }

    /// <summary>
    /// Picks the best operational non-loopback IPv4 LAN interface on macOS: skips VPN, AWDL, and VM adapters
    /// (<c>vmnet*</c>, <c>vnic*</c>, <c>feth*</c>, etc.), prefers interfaces with an IPv4 gateway, home RFC1918
    /// addresses, and wired Ethernet before Wi-Fi. Never selects link-local 169.254/16.
    /// </summary>
    public static (IPAddress? ip, string mac) PickLanAddress()
    {
        var wifiNames = GetWifiInterfaceNames();
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && !IsIgnoredInterface(n.Name))
            .Select(n => (n, props: n.GetIPProperties()))
            .Where(x => x.props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(g.Address)))
            .Select(x => (x.n, ip: x.props.UnicastAddresses.Select(u => u.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork
                                     && !IPAddress.IsLoopback(a)
                                     && a.GetAddressBytes()[0..2] is not [169, 254])))
            .Where(x => x.ip is not null)
            .OrderBy(x => IsHome(x.ip!) ? 0 : 1)
            .ThenBy(x => InterfacePriority(x.n, wifiNames))
            .ThenBy(x => x.n.Name, StringComparer.OrdinalIgnoreCase);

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
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            RunOnQueueSync(() =>
            {
                try { NetworkChange.NetworkAddressChanged -= OnAddressChanged; } catch { }
                _timer?.Dispose();
                _timer = null;
                TeardownOnQueue(_dircon);
                _dircon = null;
                foreach (var r in _services) TeardownOnQueue(r);
                _services.Clear();
                _running = false;
            });
        }
        catch { }
        _queue.Dispose();
    }

    // ------------------------------------------------------------------ <dns_sd.h> P/Invoke (libSystem.B.dylib)

    const string LibSystem = "/usr/lib/libSystem.B.dylib";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DnsServiceRegisterReply(
        IntPtr sdRef,
        uint flags,
        int errorCode,
        IntPtr name,
        IntPtr regtype,
        IntPtr domain,
        IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DnsServiceRegisterRecordReply(
        IntPtr sdRef,
        IntPtr recordRef,
        uint flags,
        int errorCode,
        IntPtr context);

    [DllImport(LibSystem, CallingConvention = CallingConvention.Cdecl)]
    static extern int DNSServiceCreateConnection(out IntPtr sdRef);

    [DllImport(LibSystem, CallingConvention = CallingConvention.Cdecl)]
    static extern int DNSServiceRegister(
        out IntPtr sdRef,
        uint flags,
        uint interfaceIndex,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string regtype,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? domain,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? host,
        ushort port,
        ushort txtLen,
        byte[]? txtRecord,
        DnsServiceRegisterReply? callBack,
        IntPtr context);

    [DllImport(LibSystem, CallingConvention = CallingConvention.Cdecl)]
    static extern int DNSServiceRegisterRecord(
        IntPtr sdRef,
        out IntPtr recordRef,
        uint flags,
        uint interfaceIndex,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string fullname,
        ushort rrtype,
        ushort rrclass,
        ushort rdlen,
        byte[] rdata,
        uint ttl,
        DnsServiceRegisterRecordReply? callBack,
        IntPtr context);

    [DllImport(LibSystem, CallingConvention = CallingConvention.Cdecl)]
    static extern int DNSServiceSetDispatchQueue(IntPtr sdRef, IntPtr queue);

    [DllImport(LibSystem, CallingConvention = CallingConvention.Cdecl)]
    static extern void DNSServiceRefDeallocate(IntPtr sdRef);
}
