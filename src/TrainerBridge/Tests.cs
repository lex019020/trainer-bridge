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
        await using var trainer = new TrainerClient(cfg.TrainerAddress, takeControl: active);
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
            await trainer.ReleaseAsync();
            cts.Cancel();
            try { await loop; } catch (OperationCanceledException) { }
        }
        return 0;
    }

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
}
