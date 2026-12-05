using System.Diagnostics;
using TrainerBridge.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace TrainerBridge.Setup;

public enum CheckState { Ok, Warn, Fail, Unknown }

/// <summary>
/// One line of the setup wizard's first page, in plain words: what was checked, the result and what can be done.
/// <see cref="Optional"/>: only matters for MyWhoosh on a phone, tablet or another computer (shown calmly).
/// <see cref="Tech"/>: the technical details, for the tooltip and the setup-checks text.
/// </summary>
public sealed record CheckResult(string Title, CheckState State, string Detail, string? ActionText = null, Func<Task>? Action = null,
    bool Optional = false, string? Tech = null);

/// <summary>
/// What this computer needs for the bridge: Bluetooth, Apple Bonjour (MyWhoosh finds the bridge through it), no other
/// trainer app running, MyWhoosh, and for MyWhoosh on another device a private network and a firewall rule.
/// </summary>
public static class SystemChecks
{
    public const string BonjourUrl = "https://support.apple.com/en-us/106380";
    const string FirewallRuleName = "Trainer Bridge";
    const string OtherDevice = "Only needed if MyWhoosh runs on a phone, tablet or another computer: ";

    /// <param name="myWhoosh">The lookup of MyWhoosh's app id, when the caller started it (to save the answer too);
    /// null: looked up here.</param>
    public static async Task<IReadOnlyList<CheckResult>> RunAll(Task<string?>? myWhoosh = null)
    {
        var exe = Environment.ProcessPath ?? "";
        // off the UI thread: the package list takes a second or more, the others read files, processes and COM objects
        myWhoosh ??= Task.Run(FindMyWhoosh);
        var list = new List<CheckResult> { await Bluetooth(), await Task.Run(Bonjour), await Task.Run(OtherApp), await MyWhoosh(myWhoosh) };
        // these two only matter for MyWhoosh on another device: on this computer the connection does not leave it
        list.Add(await Task.Run(Network));
        list.Add(await Task.Run(() => Firewall(exe)));
        return list;
    }

    /// <summary>Nothing that stops the bridge (optional lines do not count).</summary>
    public static bool AllGood(IEnumerable<CheckResult> results) => results.All(r => r.Optional || r.State is CheckState.Ok or CheckState.Unknown);

    static async Task<CheckResult> Bluetooth()
    {
        const string title = "Bluetooth";
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null)
                return new(title, CheckState.Fail, "This computer has no Bluetooth. A small USB Bluetooth adapter fixes that.");
            if (!adapter.IsLowEnergySupported)
                return new(title, CheckState.Fail, "This computer's Bluetooth is too old for the trainer (it needs Bluetooth 4.0 or newer). " +
                    "A small USB Bluetooth adapter fixes that.", Tech: "no Bluetooth Low Energy");
            var radio = await adapter.GetRadioAsync();
            if (radio is { State: not RadioState.On })
                return new(title, CheckState.Fail, "Bluetooth is turned off.", "Turn it on", () => Open("ms-settings:bluetooth"));
            return new(title, CheckState.Ok, "On and ready.");
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, "Could not check.", Tech: ex.Message); }
    }

    static CheckResult Bonjour()
    {
        const string title = "Apple Bonjour";
        bool installed = File.Exists(Path.Combine(Environment.SystemDirectory, "dns-sd.exe"));
        if (!installed)
            return new(title, CheckState.Fail, "MyWhoosh finds Trainer Bridge through this free Apple helper. Install \"Bonjour Print " +
                "Services for Windows\" from Apple's website, then press Check again.", "Get it", () => Open(BonjourUrl),
                Tech: "dns-sd.exe not found");
        if (!Running("mDNSResponder"))
            return new(title, CheckState.Fail, "Installed, but not running. Restarting the computer usually fixes it.",
                Tech: "the Bonjour Service (mDNSResponder) is not running: services.msc → Bonjour Service → Start");
        return new(title, CheckState.Ok, "Installed and running.");
    }

    static CheckResult OtherApp()
    {
        const string title = "Other trainer apps";
        return OtherApps.Running() is { } other
            ? new(title, CheckState.Fail, $"{other} is open. Close it: only one app at a time can use the trainer and the Click.")
            : new(title, CheckState.Ok, "None open.");
    }

    static async Task<CheckResult> MyWhoosh(Task<string?> lookup)
    {
        const string title = "MyWhoosh";
        try
        {
            if (await lookup is { } aumid)
                return new(title, CheckState.Ok, "Installed.", Tech: aumid);
            return new(title, CheckState.Warn, "Not found on this computer. Install it from the Microsoft Store (skip this if you ride " +
                "MyWhoosh on a phone or tablet).", "Open the Store", () => Open("ms-windows-store://search/?query=MyWhoosh"));
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, "Could not check.", Tech: ex.Message); }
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
        const string title = "Home network";
        try
        {
            var (ip, _) = Net.MdnsAdvertiser.PickLanAddress();
            if (ip is null)
                return new(title, CheckState.Fail, "Not connected to a home network. Connect to your Wi-Fi or plug in the network cable.",
                    Tech: "no Ethernet/Wi-Fi IPv4 address with a gateway");
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .First(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(ip)));
            int index = nic.GetIPProperties().GetIPv4Properties().Index;
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic wmi = locator.ConnectServer(".", @"root\StandardCimv2");
            foreach (dynamic profile in wmi.ExecQuery($"SELECT Name, NetworkCategory FROM MSFT_NetConnectionProfile WHERE InterfaceIndex = {index}"))
            {
                string name = profile.Name;
                string tech = $"{ip} on \"{name}\" ({nic.Name})";
                if ((int)profile.NetworkCategory == 0)
                    return new(title, CheckState.Warn, OtherDevice + $"Windows treats \"{name}\" as a public network and keeps other devices " +
                        "out. If it is your home network, set it to private.", "Open settings", () => Open("ms-settings:network-status"),
                        Optional: true, Tech: tech + ", public");
                return new(title, CheckState.Ok, $"Connected to \"{name}\".", Optional: true, Tech: tech + ", private");
            }
            return new(title, CheckState.Unknown, "Connected.", Optional: true, Tech: $"{ip} ({nic.Name}), category not known");
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, "Could not check.", Optional: true, Tech: ex.Message); }
    }

    /// <summary>Windows Firewall: is the bridge allowed in (a rule for its exe) on the current profile, or blocked.</summary>
    static CheckResult Firewall(string exe)
    {
        const string title = "Windows Firewall";
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            int current = policy.CurrentProfileTypes;
            bool on = false;
            foreach (int bit in new[] { 1, 2, 4 })
                if ((current & bit) != 0 && (bool)policy.FirewallEnabled[bit]) on = true;
            if (!on) return new(title, CheckState.Ok, "Nothing to do.", Optional: true, Tech: "firewall off for this network");
            bool allowed = false, blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (app is null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)rule.Enabled || (int)rule.Direction != 1 || ((int)rule.Profiles & current) == 0) continue;
                if ((int)rule.Action == 1) allowed = true; else blocked = true;
            }
            if (blocked)
                return new(title, CheckState.Warn, OtherDevice + "the firewall blocks Trainer Bridge. Press Allow; Windows will ask for permission.",
                    "Allow", () => AllowInFirewall(exe), Optional: true, Tech: $"a block rule for {exe}");
            if (!allowed)
                return new(title, CheckState.Warn, OtherDevice + "let Trainer Bridge through. Press Allow; Windows will ask for permission.",
                    "Allow", () => AllowInFirewall(exe), Optional: true, Tech: $"no inbound rule for {exe}");
            return new(title, CheckState.Ok, "Trainer Bridge is allowed.", Optional: true);
        }
        catch (Exception ex) { return new(title, CheckState.Unknown, "Could not check.", Optional: true, Tech: ex.Message); }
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

    /// <summary>The checks as text (the setup-checks command, over SSH), with the technical details.</summary>
    public static string Describe(IEnumerable<CheckResult> results) =>
        string.Join("\n", results.Select(r => $"{r.State,-7} {r.Title,-19} {r.Detail}{(r.Tech is { } t ? $" [{t}]" : "")}"));
}
