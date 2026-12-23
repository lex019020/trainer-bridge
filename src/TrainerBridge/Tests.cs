using System.Buffers.Binary;
using TrainerBridge.Ble;
using TrainerBridge.Core;

namespace TrainerBridge;

/// <summary>Command-line checks of the BLE devices, meant to be run over SSH on the laptop.</summary>
static class Tests
{
    static readonly string[] TargetNames = ["SpeedTarget", "InclineTarget", "ResistanceTarget", "PowerTarget", "HRTarget", "ExpEnergy", "Steps", "Strides", "Distance", "TrainingTime", "2Zones", "3Zones", "5Zones", "IndoorBikeSimulation", "WheelCircumference", "SpinDown", "TargetedCadence"];

    public static async Task<int> TrainerTest(string[] a)
    {
        var mode = a.Length > 0 ? a[0] : "info";
        bool active = mode is "power" or "sim";
        if (active && !a.Contains("--yes"))
        {
            Console.WriteLine("Active test changes the trainer's resistance: add --yes (only while the rider pedals and MyWhoosh is not connected to the trainer).");
            return 2;
        }
        if (ControlClient.IsBridgeRunning()) { Console.WriteLine("The bridge is running; stop it first (TrainerBridge shutdown)."); return 2; }
        if (OtherApps.Running() is { } other) { Console.WriteLine($"Close {other} first: it may hold the trainer."); return 2; }

        var cfg = BridgeConfig.Load();
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        await using var trainer = new TrainerClient(cfg.TrainerAddress);
        if (!await trainer.ConnectOnceAsync(cts.Token)) { Log.Info("trainer: setup failed"); return 1; }

        if (await trainer.ReadAsync(Uuids.FtmsFeature, cts.Token) is { Length: >= 8 } f)
        {
            uint tf = BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(4));
            Log.Info($"features machine=0x{BinaryPrimitives.ReadUInt32LittleEndian(f):X8} target=0x{tf:X8}: " +
                     string.Join(", ", Enumerable.Range(0, TargetNames.Length).Where(i => (tf & (1u << i)) != 0).Select(i => TargetNames[i])));
        }
        if (await trainer.ReadAsync(Uuids.SupportedPowerRange, cts.Token) is { Length: >= 6 } pr)
            Log.Info($"power range {BinaryPrimitives.ReadInt16LittleEndian(pr)}..{BinaryPrimitives.ReadInt16LittleEndian(pr.AsSpan(2))} W");
        if (mode == "info") return 0;

        int seconds = mode == "watch" ? Arg(a, 1, 30) : Arg(a, 2, 20);
        var lastPrint = DateTime.MinValue;
        int samples = 0;
        trainer.Data += d =>
        {
            samples++;
            if ((DateTime.UtcNow - lastPrint).TotalSeconds < 1) return;
            lastPrint = DateTime.UtcNow;
            Log.Info($"bike: speed {d.SpeedKmh:0.0} km/h cadence {d.CadenceRpm:0} rpm power {d.PowerW} W");
        };

        var loop = Task.CompletedTask;
        if (active)
        {
            loop = trainer.CommandLoopAsync(cts.Token);
            TrainerCommand cmd = mode == "power"
                ? new TrainerCommand.Power(Math.Clamp(Arg(a, 1, 100), 0, 600))
                : new TrainerCommand.Simulation(SimParams.Flat with { GradePercent = Math.Clamp(ArgD(a, 1, 0), -10, 15) });
            trainer.SetDesired(cmd);
        }
        Log.Info($"running {seconds} s");
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token); } catch (OperationCanceledException) { }
        Log.Info($"bike data samples: {samples} ({samples / (double)seconds:0.0}/s)");
        if (active)
        {
            cts.Cancel();
            try { await loop; } catch (OperationCanceledException) { }
            trainer.SetDesired(null);
            await trainer.ReleaseAsync();
        }
        return 0;
    }

    /// <summary>
    /// click-test N [--keepalive none|handshake|battery|get|reset|auto] [--every S] [--left ADDRESS] [--reset-on-lock]
    /// [--frames] [--send HEX,...] [--init-get]: log presses and connection events. --left: the left puck at
    /// that address (the bridge may keep running: it holds only the right one); auto: the left puck's RESET only while it
    /// is not known to be enabled (its verdict is logged in every mode); --reset-on-lock answers a lock frame with a RESET
    /// at once; --frames logs every frame in words with the time since the puck connected; --send writes those frames
    /// after each handshake, 1.5 s apart; --init-get sends the official app's init GET (00 08 80 08) right after the
    /// handshake (ClickSendInitGet).
    /// </summary>
    public static async Task<int> ClickTest(string[] a)
    {
        string? left = Option(a, "--left");
        if (left is null && ControlClient.IsBridgeRunning()) { Console.WriteLine("The bridge is running; stop it first (TrainerBridge shutdown)."); return 2; }
        if (OtherApps.Running() is { } other) { Console.WriteLine($"Close {other} first: the Click accepts one connection."); return 2; }
        var cfg = BridgeConfig.Load();
        int seconds = Arg(a, 0, 60);
        var ka = Option(a, "--keepalive") switch
        {
            "handshake" => ClickKeepAlive.Handshake,
            "battery" => ClickKeepAlive.BatteryRead,
            "get" => ClickKeepAlive.Get,
            "none" => ClickKeepAlive.None,
            "reset" => ClickKeepAlive.Reset,
            "auto" => ClickKeepAlive.Auto,
            _ => left is null ? cfg.ClickKeepAlive : cfg.LeftClickKeepAlive,
        };
        int every = int.TryParse(Option(a, "--every"), out var e) ? e : left is null ? cfg.ClickKeepAliveSeconds : cfg.LeftClickKeepAliveSeconds;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        Console.CancelKeyPress += (_, ev) => { ev.Cancel = true; cts.Cancel(); };
        AdvertisementHub.Verbose = true;
        var side = left is null ? ClickSide.Right : ClickSide.Left;
        await using var click = new ClickClient(left ?? cfg.ClickAddress, ka, every, verbose: true, side)
        {
            ResetOnLock = a.Contains("--reset-on-lock"),
            LogFrames = a.Contains("--frames"),
            SendInitGet = a.Contains("--init-get"),
        };
        if (Option(a, "--send") is { } send)
            foreach (var hex in send.Split(',', StringSplitOptions.RemoveEmptyEntries))
                click.SendAfterHandshake.Add(Convert.FromHexString(hex.Replace("-", "")));
        var start = DateTime.UtcNow;
        click.Pressed += b => Log.Info($">>> PRESSED {b} at {(DateTime.UtcNow - start).TotalSeconds:0.0} s");
        click.ReadyChanged += r => Log.Info($"click ready: {r} at {(DateTime.UtcNow - start).TotalSeconds:0.0} s");
        Log.Info($"click-test {seconds} s, {side} puck, keep-alive {ka} every {every} s{(click.ResetOnLock ? ", RESET on a lock" : "")}" +
            $"{(click.SendInitGet ? ", init GET" : "")}; " +
            (side == ClickSide.Left ? "press the arrows and − on the left Click" : "press + and B on the right Click"));
        try { await click.RunAsync(cts.Token); } catch (OperationCanceledException) { }
        Log.Info($"click-test done: locks {click.Locks}, RESETs sent {click.ResetsSent}, came back {click.ResetsRecovered}" +
            (side == ClickSide.Left ? $", {LeftUnlockCheck.Describe(click.Unlock)}" : ""));
        return 0;
    }

    /// <summary>
    /// "cinema-test N [--mute NAME]": for N seconds, once a second, which app is in front, whether it fills its screen
    /// and would count as a film; with --mute, the sound of the apps whose process name contains NAME is off meanwhile
    /// and on again at the end. Run it in the user's session (the front window and the sound are theirs).
    /// </summary>
    public static int CinemaTest(string[] a)
    {
        int seconds = Arg(a, 0, 10);
        int at = Array.IndexOf(a, "--mute");
        var sound = at >= 0 && at + 1 < a.Length ? new Platform.AppSound(a[at + 1]) : null;
        if (sound is not null) Console.WriteLine($"muted {sound.Mute()} sound(s) of \"{a[at + 1]}\"; muted now: {sound.MutedNow()}");
        for (int i = 0; i < seconds; i++)
        {
            var front = Platform.FullScreenApp.Front();
            Console.WriteLine(front is { } f ? $"full screen: {f.ProcessName} on {f.Screen}, a film: {Cinema.Counts(f.ProcessName)}" : "nothing fills the screen in front");
            Thread.Sleep(1000);
        }
        if (sound is not null) Console.WriteLine($"sound on again: {sound.Restore()}; muted now: {sound.MutedNow()}");
        return 0;
    }

    public static async Task<int> MeterTest(string[] a)
    {
        var cfg = BridgeConfig.Load();
        bool second = a.Contains("--second");
        a = a.Where(x => x != "--second").ToArray();
        var address = second ? cfg.SecondPowerMeterAddress : cfg.PowerMeterAddress;
        if (string.IsNullOrWhiteSpace(address)) { Console.WriteLine($"No {(second ? "SecondPowerMeterAddress" : "PowerMeterAddress")} in the config."); return 2; }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Arg(a, 0, 30)));
        await using var meter = new PowerMeterClient(address, second ? "meter2" : "meter");
        var last = DateTime.MinValue;
        meter.Data += (w, rpm) =>
        {
            if ((DateTime.UtcNow - last).TotalSeconds < 1) return;
            last = DateTime.UtcNow;
            Log.Info($"{(second ? "meter2" : "meter")}: {w} W cadence {rpm:0}{(meter.AverageLeftW(3) is { } left ? $", left {left} W (3 s)" : "")}");
        };
        try { await meter.RunAsync(cts.Token); } catch (OperationCanceledException) { }
        return 0;
    }

    /// <summary>dircon-probe [host] [port] [seconds]: act like MyWhoosh (discover, read, subscribe) without writing commands.</summary>
    public static async Task<int> DirConProbe(string[] a)
    {
        var cfg = BridgeConfig.Load();
        string host = a.Length > 0 ? a[0] : Net.MdnsAdvertiser.PickLanAddress().ip?.ToString() ?? "127.0.0.1";
        int port = Arg(a, 1, cfg.DirConPort), seconds = Arg(a, 2, 5);
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(host, port);
        Log.Info($"connected to {host}:{port}");
        var s = tcp.GetStream();
        var buf = new List<byte>();
        byte seq = 0;
        async Task<Core.DirCon.DirConPacket> Next(int timeoutMs = 3000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var tmp = new byte[2048];
            while (true)
            {
                if (Core.DirCon.DirConPacket.TryParse(buf.ToArray(), out var p, out int used, out _)) { buf.RemoveRange(0, used); return p!; }
                int n = await s.ReadAsync(tmp, cts.Token);
                if (n == 0) throw new IOException("closed");
                buf.AddRange(tmp.AsSpan(0, n).ToArray());
            }
        }
        async Task<Core.DirCon.DirConPacket> Ask(Core.DirCon.DirConMsg id, byte[] payload)
        {
            await s.WriteAsync(new Core.DirCon.DirConPacket(id, ++seq, Core.DirCon.DirConRc.Success, payload).Encode());
            while (true)
            {
                var p = await Next();
                if (p.Id == id) return p;
                Log.Info($"  (notification [{Log.Hex(p.Payload)}])");
            }
        }
        var svc = await Ask(Core.DirCon.DirConMsg.DiscoverServices, []);
        var services = Enumerable.Range(0, svc.Payload.Length / 16).Select(i => Core.DirCon.DirConPacket.Uuid(svc.Payload.AsSpan(i * 16))).ToList();
        Log.Info($"services: {string.Join(", ", services.Select(Core.DirCon.UuidNames.Of))}");
        var notifiable = new List<Guid>();
        foreach (var su in services)
        {
            var ch = await Ask(Core.DirCon.DirConMsg.DiscoverCharacteristics, Core.DirCon.DirConPacket.Uuid(su));
            for (int o = 16; o + 17 <= ch.Payload.Length; o += 17)
            {
                var cu = Core.DirCon.DirConPacket.Uuid(ch.Payload.AsSpan(o));
                var props = (Core.DirCon.DirConProps)ch.Payload[o + 16];
                string value = "";
                if (props.HasFlag(Core.DirCon.DirConProps.Read))
                {
                    var r = await Ask(Core.DirCon.DirConMsg.Read, Core.DirCon.DirConPacket.Uuid(cu));
                    value = $" = [{Log.Hex(r.Payload.AsSpan(16))}]";
                }
                if (props.HasFlag(Core.DirCon.DirConProps.Notify) && cu != Uuids.FitnessMachineStatus) notifiable.Add(cu);
                Log.Info($"  {Core.DirCon.UuidNames.Of(su)}/{Core.DirCon.UuidNames.Of(cu)} {props}{value}");
            }
        }
        foreach (var cu in notifiable)
        {
            var r = await Ask(Core.DirCon.DirConMsg.EnableNotifications, Core.DirCon.DirConPacket.Concat(Core.DirCon.DirConPacket.Uuid(cu), [1]));
            Log.Info($"enable {Core.DirCon.UuidNames.Of(cu)}: {r.Rc}");
        }
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            try
            {
                var p = await Next(1500);
                var cu = Core.DirCon.DirConPacket.Uuid(p.Payload);
                var v = p.Payload.AsSpan(16);
                string text = cu == Uuids.IndoorBikeData && IndoorBikeData.Parse(v) is { } d ? $"speed {d.SpeedKmh:0.0} cadence {d.CadenceRpm:0} power {d.PowerW}" :
                              cu == Uuids.CyclingPowerMeasurement && CyclingPowerMeasurement.Parse(v) is { } m ? $"power {m.PowerW} revs {m.CrankRevs} t {m.CrankEventTime}" : Log.Hex(v);
                Log.Info($"notify {Core.DirCon.UuidNames.Of(cu)}: {text}");
            }
            catch (OperationCanceledException) { }
        }
        return 0;
    }

    /// <summary>
    /// scan N: list BLE devices that advertise (active scan), mark FTMS trainers, power meters and Zwift Clicks,
    /// and print the addresses to put into config.json; also the system connection state of the configured ones.
    /// </summary>
    public static async Task<int> Scan(string[] a)
    {
        var cfg = BridgeConfig.Load();
        int seconds = Arg(a, 0, 10);
        var ours = new Dictionary<ulong, string>();
        foreach (var (address, tag) in new[] { (cfg.TrainerAddress, "trainer"), (cfg.ClickAddress, "click"), (cfg.PowerMeterAddress, "meter"), (cfg.SecondPowerMeterAddress, "meter2") })
            if (BleUtil.ParseAddress(address) is var v && v != 0) ours[v] = tag;
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<ulong, (string name, short rssi, int count, string kind, string md)>();
        var w = new Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementWatcher
        {
            ScanningMode = Windows.Devices.Bluetooth.Advertisement.BluetoothLEScanningMode.Active,
        };
        w.Received += (_, e) =>
        {
            string kind = Core.Setup.DeviceScan.Describe(Setup.DeviceScanner.Kind(e.Advertisement));
            // manufacturer data (company : bytes): a Zwift puck is company 094A, so it shows even when the first byte
            // is one the classifier does not know
            string md = string.Join(" ", e.Advertisement.ManufacturerData.Select(m => $"{m.CompanyId:X4}:{Log.Hex(BleUtil.ToArray(m.Data))}"));
            seen.AddOrUpdate(e.BluetoothAddress,
                _ => (e.Advertisement.LocalName, e.RawSignalStrengthInDBm, 1, kind, md),
                (_, old) => (string.IsNullOrEmpty(old.name) ? e.Advertisement.LocalName : old.name, e.RawSignalStrengthInDBm, old.count + 1,
                             old.kind.Length > 0 ? old.kind : kind, string.IsNullOrEmpty(old.md) ? md : old.md));
        };
        Console.WriteLine($"Scanning {seconds} s: wake the trainer (pedal) and press a button on the Click...");
        w.Start();
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        w.Stop();
        Log.Info($"{seen.Count} devices advertised in {seconds} s:");
        foreach (var (addr, v) in seen.OrderByDescending(x => x.Value.kind.Length > 0).ThenByDescending(x => x.Value.rssi))
            Log.Info($"  {Format(addr)} {(ours.TryGetValue(addr, out var tag) ? $"[{tag}] " : "")}{(v.kind.Length > 0 ? $"<{v.kind}> " : "")}'{v.name}' rssi {v.rssi} x{v.count}{(v.md.Length > 0 ? $" md [{v.md}]" : "")}");
        foreach (var (addr, tag) in ours)
        {
            using var d = await Windows.Devices.Bluetooth.BluetoothLEDevice.FromBluetoothAddressAsync(addr);
            Log.Info($"{tag} {Format(addr)}: {(seen.ContainsKey(addr) ? "advertising" : "not advertising")}, system status {d?.ConnectionStatus.ToString() ?? "unknown"}");
        }

        string? First(string kind) => seen.Where(x => x.Value.kind == kind).OrderByDescending(x => x.Value.rssi).Select(x => Format(x.Key)).FirstOrDefault();
        var lines = new List<string>();
        if (First("FTMS trainer") is { } t) lines.Add($"  \"TrainerAddress\": \"{t}\"");
        if (First("Zwift Click v2 right") is { } c) lines.Add($"  \"ClickAddress\": \"{c}\"");
        if (lines.Count > 0)
            Console.WriteLine($"\nFor {BridgeConfig.DefaultPath}:\n{{\n{string.Join(",\n", lines)}\n}}");
        else
            Console.WriteLine("\nNo FTMS trainer or right Zwift Click v2 seen: wake them and scan again (TrainerBridge.exe scan 20).");
        return 0;

        static string Format(ulong addr) => string.Join(":", Enumerable.Range(0, 6).Select(i => ((addr >> (8 * (5 - i))) & 0xFF).ToString("X2")));
    }

    static string? Option(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    static int Arg(string[] a, int i, int def) => a.Length > i && int.TryParse(a[i], out var v) ? v : def;
    static double ArgD(string[] a, int i, double def) =>
        a.Length > i && double.TryParse(a[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : def;
}

static class OtherApps
{
    /// <summary>Apps that hold the trainer or the Click when they run: they must not run together with the bridge.</summary>
    public static string? Running()
    {
        foreach (var name in new[] { "BikeControl", "bike_control", "bikecontrol" })
            if (System.Diagnostics.Process.GetProcessesByName(name).Length > 0) return "BikeControl";
        return null;
    }

    public static bool MyWhooshRunning()
    {
        bool found = false;
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            if (!found && p.ProcessName.Contains("whoosh", StringComparison.OrdinalIgnoreCase)) found = true;
            p.Dispose();
        }
        return found;
    }
}
