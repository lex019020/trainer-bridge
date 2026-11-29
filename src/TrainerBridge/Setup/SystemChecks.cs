using System.Diagnostics;
using TrainerBridge.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace TrainerBridge.Setup;

public enum CheckState { Ok, Warn, Fail, Unknown }

/// <summary>One line of the setup wizard's first page: what was checked, the result and what can be done about it.</summary>
public sealed record CheckResult(string Title, CheckState State, string Detail, string? ActionText = null, Func<Task>? Action = null);

/// <summary>
/// What this computer needs for the bridge: Bluetooth LE, Bonjour (MyWhoosh finds the bridge through it), no
/// BikeControl running, MyWhoosh, and for MyWhoosh on another device a private network and a firewall rule.
/// </summary>
public static class SystemChecks
{
    public const string BonjourUrl = "https://support.apple.com/en-us/106380";
    const string FirewallRuleName = "Trainer Bridge";

    public static async Task<IReadOnlyList<CheckResult>> RunAll()
    {
        var exe = Environment.ProcessPath ?? "";
        var list = new List<CheckResult> { await Bluetooth(), Bonjour(), OtherApp(), MyWhoosh() };
        // these two only matter for MyWhoosh on another device (phone, tablet, another PC): on this computer the
        // connection does not leave it
        list.Add(await Task.Run(Network));
        list.Add(await Task.Run(() => Firewall(exe)));
        return list;
    }

    static async Task<CheckResult> Bluetooth()
    {
        const string title = "Bluetooth LE";
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null) return new(title, CheckState.Fail, "No Bluetooth adapter found. A USB Bluetooth 5 dongle will do.");
            if (!adapter.IsLowEnergySupported) return new(title, CheckState.Fail, "The adapter has no Bluetooth Low Energy.");
            var radio = await adapter.GetRadioAsync();
            if (radio is { State: not RadioState.On })
                return new(title, CheckState.Fail, "Bluetooth is off.", "Open Bluetooth settings", () => Open("ms-settings:bluetooth"));
            return new(title, CheckState.Ok, "The adapter supports Low Energy and is on.");
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, ex.Message); }
    }

    static CheckResult Bonjour()
    {
        const string title = "Bonjour";
        bool installed = File.Exists(Path.Combine(Environment.SystemDirectory, "dns-sd.exe"));
        if (!installed)
            return new(title, CheckState.Fail, "Not installed: MyWhoosh finds the bridge on the network through Apple's Bonjour " +
                "service (Bonjour Print Services, or iTunes).", "Download Bonjour", () => Open(BonjourUrl));
        if (!Running("mDNSResponder"))
            return new(title, CheckState.Fail, "Installed, but the \"Bonjour Service\" is not running (Services → Bonjour Service → Start).",
                "Open Services", () => Open("services.msc"));
        return new(title, CheckState.Ok, "The Bonjour service is running.");
    }

    static CheckResult OtherApp()
    {
        const string title = "BikeControl";
        return OtherApps.Running() is { } other
            ? new(title, CheckState.Fail, $"{other} is running: it holds the Click and the trainer. Close it (the bridge does its job).")
            : new(title, CheckState.Ok, "Not running (it must not run together with the bridge).");
    }

    static CheckResult MyWhoosh()
    {
        const string title = "MyWhoosh";
        try
        {
            if (FindMyWhoosh() is { } aumid)
                return new(title, CheckState.Ok, "Installed (Microsoft Store app).");
            return new(title, CheckState.Warn, "The Microsoft Store app was not found on this computer. Fine if MyWhoosh runs on another " +
                "device; menus, turns and the start from the Click need it here.", "Open in the Store",
                () => Open("ms-windows-store://search/?query=MyWhoosh"));
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, ex.Message); }
    }

    /// <summary>MyWhoosh's app id for shell:AppsFolder (how the bridge starts it), or null when it is not installed.</summary>
    public static string? FindMyWhoosh()
    {
        var pm = new Windows.Management.Deployment.PackageManager();
        foreach (var p in pm.FindPackagesForUser(""))
        {
            if (!p.Id.Name.Contains("MyWhoosh", StringComparison.OrdinalIgnoreCase)) continue;
            var entry = p.GetAppListEntries().FirstOrDefault();
            return entry?.AppUserModelId ?? p.Id.FamilyName + "!MYWHOOSH";
        }
        return null;
    }

    /// <summary>
    /// The category of the network the bridge announces itself on (MSFT_NetConnectionProfile, as Get-NetConnectionProfile):
    /// Windows blocks incoming connections on public ones.
    /// </summary>
    static CheckResult Network()
    {
        const string title = "Network";
        try
        {
            var (ip, _) = Net.MdnsAdvertiser.PickLanAddress();
            if (ip is null) return new(title, CheckState.Fail, "No home network address (Ethernet or Wi-Fi with a router): MyWhoosh cannot find the bridge.");
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .First(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(ip)));
            int index = nic.GetIPProperties().GetIPv4Properties().Index;
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic wmi = locator.ConnectServer(".", @"root\StandardCimv2");
            foreach (dynamic profile in wmi.ExecQuery($"SELECT Name, NetworkCategory FROM MSFT_NetConnectionProfile WHERE InterfaceIndex = {index}"))
            {
                string name = profile.Name;
                if ((int)profile.NetworkCategory == 0)
                    return new(title, CheckState.Warn, $"The bridge announces itself on {ip} (\"{name}\"), a public network: MyWhoosh on another " +
                        "device cannot reach it. Make it private if that is your home network.", "Open network settings",
                        () => Open("ms-settings:network-status"));
                return new(title, CheckState.Ok, $"The bridge announces itself on {ip} (\"{name}\"), a private network.");
            }
            return new(title, CheckState.Unknown, $"The bridge announces itself on {ip} ({nic.Name}); its network category is not known.");
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, ex.Message); }
    }
    /// <summary>Windows Firewall: is the bridge allowed in (a rule for its exe) on the current profile, or blocked.</summary>
    static CheckResult Firewall(string exe)
    {
        const string title = "Firewall";
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            int current = policy.CurrentProfileTypes;
            bool on = false;
            foreach (int bit in new[] { 1, 2, 4 })
                if ((current & bit) != 0 && (bool)policy.FirewallEnabled[bit]) on = true;
            if (!on) return new(title, CheckState.Ok, "Windows Firewall is off for this network.");
            bool allowed = false, blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (app is null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)rule.Enabled || (int)rule.Direction != 1 || ((int)rule.Profiles & current) == 0) continue;
                if ((int)rule.Action == 1) allowed = true; else blocked = true;
            }
            if (blocked)
                return new(title, CheckState.Warn, "A firewall rule blocks Trainer Bridge: MyWhoosh on another device cannot reach it.",
                    "Allow (administrator)", () => AllowInFirewall(exe));
            if (!allowed)
                return new(title, CheckState.Warn, "No rule for Trainer Bridge yet (only needed for MyWhoosh on another device; Windows " +
                    "may also ask when the bridge starts).", "Allow (administrator)", () => AllowInFirewall(exe));
            return new(title, CheckState.Ok, "Trainer Bridge is allowed in.");
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, ex.Message); }
    }

    /// <summary>
    /// Replaces the rules for the bridge's exe with one that lets it in on private and domain networks. Needs an
    /// administrator: Windows asks (UAC).
    /// </summary>
    static async Task AllowInFirewall(string exe)
    {
        string args = $"/c netsh advfirewall firewall delete rule name=all dir=in program=\"{exe}\" & " +
                      $"netsh advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=private,domain";
        var psi = new ProcessStartInfo("cmd.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi);
            if (p is not null) await p.WaitForExitAsync();
            Log.Info($"setup: firewall rule for {exe} (exit {p?.ExitCode})");
        }
        catch (System.ComponentModel.Win32Exception ex) { Log.Info($"setup: firewall rule not added ({ex.Message})"); }
    }

    static bool Running(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    static Task Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn($"setup: cannot open {target}: {ex.Message}"); }
        return Task.CompletedTask;
    }

    /// <summary>The checks as text (the setup-checks command, over SSH).</summary>
    public static string Describe(IEnumerable<CheckResult> results) =>
        string.Join("\n", results.Select(r => $"{r.State,-7} {r.Title,-13} {r.Detail}"));
}
