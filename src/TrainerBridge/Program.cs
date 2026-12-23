using System.Reflection;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Setup;
using TrainerBridge.Ui;

namespace TrainerBridge;

static class Program
{
    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    [STAThread]
    static int Main(string[] args)
    {
        LogStrayExceptions();
        var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "run";
        var rest = args.Skip(1).ToArray();
        if (cmd is "run") return BridgeApp.Run(rest);
        if (cmd is "setup") return BridgeApp.Setup();

        AttachConsoleIfNeeded();
        Log.Init(Path.Combine(BridgeConfig.DataDirectory, "logs"), "cli", console: true);
        try
        {
            return cmd switch
            {
                "--version" or "version" => Print($"TrainerBridge {Version}"),
                "overlay-test" => OverlayTest(rest),
                "frames-preview" => FramePreview.Run(rest),
                "hints-preview" => FramePreview.Hints(rest),
                "setup-preview" => SetupPreview(rest),
                "settings-preview" => SettingsPreview(rest),
                "make-icon" => MakeIcon(rest),
                "update" => SelfUpdate(rest),
                "set" => SetConfig(rest),
                "setup-checks" => Print(SystemChecks.Describe(SystemChecks.RunAll().GetAwaiter().GetResult())),
                "overlay-preview" => OverlayPreview(rest),
                "badge-preview" => BadgePreview(rest),
                "trainer-test" => Tests.TrainerTest(rest).GetAwaiter().GetResult(),
                "click-test" => Tests.ClickTest(rest).GetAwaiter().GetResult(),
                "meter-test" => Tests.MeterTest(rest).GetAwaiter().GetResult(),
                "power-report" => PowerReportCommand(rest),
                "cinema-test" => Tests.CinemaTest(rest),
                "dircon-probe" => Tests.DirConProbe(rest).GetAwaiter().GetResult(),
                "scan" => Tests.Scan(rest).GetAwaiter().GetResult(),
                "key" => Print(KeySender.Press(rest.FirstOrDefault() ?? "H", rest.Length > 1 ? int.Parse(rest[1]) : 60)),
                "app" => ControlClient.Send("app " + string.Join(' ', rest)),
                "obc" => ControlClient.Send("obc " + string.Join(' ', rest)),
                "log" => ControlClient.Send("log " + string.Join(' ', rest)),
                "shot" => ControlClient.Send(("shot " + string.Join(' ', rest)).Trim()),
                "junction" => ControlClient.Send("junction " + string.Join(' ', rest)),
                "click" => ControlClient.Send("click " + string.Join(' ', rest)),
                "press" => ControlClient.Send("press " + string.Join(' ', rest)),
                "wheel" => ControlClient.Send("wheel " + string.Join(' ', rest)),
                "drag" => ControlClient.Send("drag " + string.Join(' ', rest)),
                "menu" => ControlClient.Send("menu"),
                "probe" => ControlClient.Send("probe " + string.Join(' ', rest)),
                "--status" or "status" => ControlClient.Send("status"),
                "zwift" => ControlClient.Send("zwift"),
                "--shutdown" or "shutdown" => ControlClient.Send("shutdown"),
                "gear" => ControlClient.Send("gear " + string.Join(' ', rest)),
                _ => Print(Usage, 2),
            };
        }
        catch (Exception ex)
        {
            Log.Error("failed", ex);
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    const string Usage = """
        TrainerBridge [run]                 bridge with overlay (default)
        TrainerBridge setup                 setup wizard (checks, trainer and Click, rider, MyWhoosh)
        TrainerBridge setup-checks          what this computer needs, as text
        TrainerBridge set KEY VALUE         write one setting into config.json (the rest stays; restart to apply)
        TrainerBridge scan N                list Bluetooth trainers and Zwift controllers for N seconds
        TrainerBridge trainer-test info     read trainer features (read-only)
        TrainerBridge trainer-test watch N  print trainer data for N seconds (no commands)
        TrainerBridge trainer-test power W N --yes   hold W watts for N seconds, then release
        TrainerBridge trainer-test sim G N --yes     flat simulation with grade G % for N seconds
        TrainerBridge click-test N [--keepalive none|handshake|battery|get|reset|auto] [--every S]
                                  [--left ADDRESS] [--reset-on-lock] [--frames]   (the left puck: lock experiments)
        TrainerBridge meter-test N [--second]   print power meter data for N seconds (--second: SecondPowerMeterAddress)
        TrainerBridge power-report [DAY|FILE ...] [--block MIN]   the trainer and one or two power meters against each
                                  other in the ride CSVs (LogPowerMeter, SecondPowerMeterAddress): the gaps, their drift
                                  over each ride, offset or scale, the legs' balance (default: the last day)
        TrainerBridge dircon-probe [host] [port] [N]   act like MyWhoosh on a DirCon trainer (reads only)
        TrainerBridge update                install a newer release now (the bridge closed)
        TrainerBridge overlay-test N        show the overlay with sample data
        TrainerBridge status | shutdown | gear up|down|N   talk to the running bridge
        TrainerBridge zwift                 the Zwift app pairs the left Click now (ClickUnlockBy Zwift)
        """;

    static int Print(string s, int code = 0) { Console.WriteLine(s); return code; }

    /// <summary>
    /// power-report [DAY|FILE ...] [--block MIN]: <see cref="PowerReport"/> of ride CSVs: files, or days (2026-12-14:
    /// its ride-2026-12-14*.csv); none: the last day that has one.
    /// </summary>
    static int PowerReportCommand(string[] a)
    {
        double block = 5;
        var picks = new List<string>();
        for (int i = 0; i < a.Length; i++)
            if (a[i] == "--block" && i + 1 < a.Length && double.TryParse(a[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b) && b > 0) block = b;
            else picks.Add(a[i]);
        var dir = Path.Combine(BridgeConfig.DataDirectory, "logs");
        var all = Directory.Exists(dir) ? Directory.GetFiles(dir, "ride-*.csv").OrderBy(f => f, StringComparer.Ordinal).ToList() : [];
        static string Day(string f) => Path.GetFileName(f).Length >= 15 ? Path.GetFileName(f)[5..15] : "";
        var files = picks.Count == 0
            ? all.Where(f => all.Count > 0 && Day(f) == Day(all[^1])).ToList()
            : picks.SelectMany(p => File.Exists(p) ? new[] { p } : all.Where(f => Day(f) == p)).ToList();
        if (files.Count == 0) return Print($"No ride CSV{(picks.Count > 0 ? " for " + string.Join(' ', picks) : "")} in {dir}", 2);
        int rides = 0;
        foreach (var f in files)
        {
            var day = DateTime.TryParseExact(Day(f), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d : File.GetCreationTime(f).Date;
            string[] lines;
            using (var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) lines = r.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries);
            foreach (var ride in PowerReport.Analyse(lines, day, block))
            {
                rides++;
                Console.WriteLine($"{Path.GetFileName(f)}: {PowerReport.Format(ride, block)}");
            }
        }
        if (rides == 0) return Print($"No ride with a power meter's power in {string.Join(", ", files.Select(Path.GetFileName))} (LogPowerMeter, SecondPowerMeterAddress, or PowerSource Auto)", 1);
        Console.WriteLine("A single-sided meter doubles one leg: its gap to the others holds the legs' balance too (a left-only one against a dual-sided meter's \"left x2\" does not).");
        return 0;
    }

    static int OverlayTest(string[] a)
    {
        int seconds = a.Length > 0 ? int.Parse(a[0]) : 15;
        ApplicationConfiguration.Initialize();
        int gear = 12;
        var start = DateTime.UtcNow;
        using var form = new OverlayForm(() =>
        {
            int t = (int)(DateTime.UtcNow - start).TotalSeconds;
            gear = 1 + t % 24;
            return new OverlayState(gear, 24, t % 10 < 5 ? "SIM" : "ERG", t % 10 < 5 ? "3.5 %  212 W" : "target 200 W",
                LinkDot.On, (LinkDot)(t % 3), LinkDot.Off, t % 10 < 3 ? "Click battery 18 %" : null, CanSwitch: true);
        }, "TopRight", Color.FromArgb(70, 120, 230), Color.FromArgb(60, 180, 90));
        var timer = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        timer.Tick += (_, _) => form.Close();
        timer.Start();
        Application.Run(form);
        return 0;
    }

    /// <summary>
    /// Developer tool: "overlay-preview out.png [zoom]" draws the gear window off screen in a few states (SIM, ERG, B
    /// held halfway, switched) side by side, zoom times its size (for the website).
    /// </summary>
    static int OverlayPreview(string[] a)
    {
        string path = a.FirstOrDefault() ?? "overlay.png";
        float zoom = Zoom(a);
        var now = DateTime.UtcNow;
        var states = new (OverlayState State, HoldProgress? Hold)[]
        {
            (new OverlayState(12, 24, "SIM", "1.5 %  145 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true), null),
            (new OverlayState(12, 24, "ERG", "target 146 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "100", "%"), null),
            (new OverlayState(12, 24, "ERG", "target 146 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "105", "%"),
                new HoldProgress("B", HoldStage.Started, now.AddMilliseconds(-1700), 3000, "ERG / SIM")),
            (new OverlayState(12, 24, "SIM", "workout  145 W", LinkDot.On, LinkDot.On, LinkDot.On, "workout with gears", true),
                new HoldProgress("B", HoldStage.Fired, now.AddMilliseconds(-3150), 3000, "ERG / SIM")),
            (new OverlayState(12, 24, "ERG", "now 183 W", LinkDot.On, LinkDot.Reconnecting, LinkDot.On, null, true, "185", "W"), null),
            (new OverlayState(12, 24, "—", "trainer free", LinkDot.On, LinkDot.On, LinkDot.Off, "waiting for MyWhoosh", false), null),
            // both Clicks: "−" steps down, a dot per puck (the left one reconnecting after its RESET)
            (new OverlayState(11, 24, "SIM", "1.5 %  145 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true,
                LeftClick: LinkDot.Reconnecting, DownLetter: "−"), null),
            // FLAT in free ride, and in a workout (no SIM there: MyWhoosh sends no grades with its ERG on)
            (new OverlayState(11, 30, "FLAT", "132 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true,
                LeftClick: LinkDot.On, DownLetter: "−", NextMode: "ERG"), null),
            (new OverlayState(12, 24, "FLAT", "workout  140 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true,
                SimAvailable: false, NextMode: "ERG"), new HoldProgress("B", HoldStage.Started, now.AddMilliseconds(-1900), 3000, "ERG / SIM")),
            (new OverlayState(12, 24, "ERG", "target 180 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "100", "%",
                SimAvailable: false, NextMode: "FLAT"), null),
            // a sprint of the workout in the FLAT gears
            (new OverlayState(24, 30, "SPRINT", "target 844  now 812 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true,
                SimAvailable: false, NextMode: "FLAT"), null),
            // a workout in ERG with both Clicks (the ride picture: docs/screenshots/ride.webp)
            (new OverlayState(12, 24, "ERG", "target 124 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "100", "%",
                LeftClick: LinkDot.On, DownLetter: "−", SimAvailable: false, NextMode: "FLAT"), null),
        };
        var shots = states.Select(x => OverlayForm.Preview(x.State, x.Hold, Color.FromArgb(194, 64, 127), Color.FromArgb(142, 148, 156),
            Color.FromArgb(142, 148, 156), zoom)).ToList();
        using var sheet = new Bitmap(shots.Sum(b => b.Width + 10), shots.Max(b => b.Height));
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(120, 140, 160));
            int x = 0;
            foreach (var b in shots) { g.DrawImage(b, x, 0); x += b.Width + 10; b.Dispose(); }
        }
        sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return Print(path);
    }

    /// <summary>
    /// Developer tool: "badge-preview out.png [zoom]" draws cinema mode's badge in a few states, one under another, zoom
    /// times its size.
    /// </summary>
    static int BadgePreview(string[] a)
    {
        string path = a.FirstOrDefault() ?? "badge.png";
        float zoom = Zoom(a);
        var states = new[]
        {
            new OverlayState(12, 24, "SIM", "3.2 %  245 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, RideTime: "1:23:45"),
            new OverlayState(11, 30, "FLAT", "132 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, RideTime: "24:05"),
            new OverlayState(11, 30, "FLAT", "132 W", LinkDot.On, LinkDot.On, LinkDot.On, "Rider · 70 kg", true, RideTime: "0:07"),
            new OverlayState(12, 24, "ERG", "target 180 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "100", "%", RideTime: "12:30"),
            new OverlayState(12, 24, "ERG", "now 183 W", LinkDot.On, LinkDot.On, LinkDot.On, null, true, "185", "W", RideTime: "1:23:00"),
            new OverlayState(12, 24, "ERG", "now 148 W", LinkDot.On, LinkDot.On, LinkDot.On, "own ERG: + / − ±10 W", true, "150", "W", RideTime: "1:23:00"),
            new OverlayState(24, 30, "SPRINT", "target 844  now 812 W", LinkDot.On, LinkDot.On, LinkDot.On, "SPRINT: gear 24", true),
            new OverlayState(12, 24, "—", "trainer free", LinkDot.On, LinkDot.On, LinkDot.Off, "waiting for MyWhoosh", false),
        };
        var shots = states.Select(st => CinemaBadge.Preview(st, zoom: zoom)).ToList();
        // B held halfway in a workout: the countdown
        shots.Add(CinemaBadge.Preview(states[3] with { NextMode = "FLAT" },
            new HoldProgress("B", HoldStage.Started, DateTime.UtcNow.AddMilliseconds(-1700), 3000, "ERG / SIM"), zoom));
        using var sheet = new Bitmap(shots.Max(b => b.Width) + 20, shots.Sum(b => b.Height + 10) + 10);
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(120, 140, 160));
            int y = 10;
            foreach (var b in shots) { g.DrawImage(b, 10, y); y += b.Height + 10; b.Dispose(); }
        }
        sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return Print(path);
    }

    /// <summary>A preview's zoom: its second argument (1 when there is none).</summary>
    static float Zoom(string[] a) =>
        a.Length > 1 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z) && z > 0
            ? z : 1;

    /// <summary>"set KEY VALUE": one setting (a string, number, true/false or enum name) into config.json, the rest kept.</summary>
    static int SetConfig(string[] a)
    {
        if (a.Length < 2) return Print("usage: set KEY VALUE", 2);
        var prop = typeof(BridgeConfig).GetProperty(a[0]);
        if (prop is null || !prop.CanWrite) return Print($"no setting {a[0]}", 2);
        string text = string.Join(' ', a.Skip(1));
        object? value;
        try
        {
            value = prop.PropertyType == typeof(string) ? text
                : prop.PropertyType.IsEnum ? Enum.Parse(prop.PropertyType, text, ignoreCase: true)
                : Convert.ChangeType(text, prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or ArgumentException)
        {
            return Print($"{prop.Name} takes {prop.PropertyType.Name}: {ex.Message}", 2);
        }
        Core.Setup.ConfigFile.Save(BridgeConfig.DefaultPath, new Dictionary<string, object?> { [prop.Name] = value });
        return Print($"{prop.Name} = {text} in {BridgeConfig.DefaultPath} (restart the bridge to apply)");
    }

    /// <summary>
    /// Developer tool: "setup-preview dir [WxH]" draws the setup wizard's pages off screen with sample checks and devices
    /// (setup-1.png ... setup-6.png), the window WxH pixels if given (a screen's work area, as when maximized there).
    /// </summary>
    static int SetupPreview(string[] a)
    {
        string dir = a.FirstOrDefault() ?? ".";
        Directory.CreateDirectory(dir);
        ApplicationConfiguration.Initialize();
        var cfg = new BridgeConfig { TrainerAddress = "F8:E4:E9:00:00:01" };
        using var form = new SetupForm(cfg, running: true, preview: true);
        var pages = form.RenderPages(withDetails: true, size: PreviewSize(a));
        for (int i = 0; i < pages.Count; i++)
        {
            var path = Path.Combine(dir, $"setup-{i + 1}.png");
            pages[i].Save(path, System.Drawing.Imaging.ImageFormat.Png);
            pages[i].Dispose();
            Console.WriteLine(path);
        }
        return 0;
    }

    /// <summary>
    /// Developer tool: "settings-preview dir [preset] [tall | WxH] [zwift]" draws the settings window's pages off screen (settings-1.png ...),
    /// the gears page with the preset given, the window WxH pixels if given.
    /// </summary>
    static int SettingsPreview(string[] a)
    {
        string dir = a.FirstOrDefault() ?? ".";
        Directory.CreateDirectory(dir);
        ApplicationConfiguration.Initialize();
        var cfg = new BridgeConfig { TrainerAddress = "F8:E4:E9:00:00:01", ClickAddress = "CC:0A:DF:00:00:01", LeftClickAddress = "CC:0A:DF:00:00:02" };
        if (a.Length > 1 && Enum.TryParse<GearPreset>(a[1], ignoreCase: true, out var preset)) { cfg.Gears = preset; cfg.ApplyGears(); }
        // "zwift": the left Click enabled by the Zwift app (whether it is found, or how to get it)
        if (a.Contains("zwift", StringComparer.OrdinalIgnoreCase)) cfg.ClickUnlockBy = ClickUnlockMethod.Zwift;
        using var form = new SetupForm(cfg, running: true, preview: true, settings: true);
        var pages = form.RenderPages(height: a.Contains("tall", StringComparer.OrdinalIgnoreCase) ? 1500 : 0, size: PreviewSize(a));
        for (int i = 0; i < pages.Count; i++)
        {
            var path = Path.Combine(dir, $"settings-{i + 1}.png");
            pages[i].Save(path, System.Drawing.Imaging.ImageFormat.Png);
            pages[i].Dispose();
            Console.WriteLine(path);
        }
        return 0;
    }
    /// <summary>A preview's "1536x826" argument (1920×1080 at 125 %, less the taskbar), or null.</summary>
    static System.Drawing.Size? PreviewSize(string[] a) =>
        a.Skip(1).Select(x => x.Split('x', 'X')).Where(p => p.Length == 2 && int.TryParse(p[0], out _) && int.TryParse(p[1], out _))
            .Select(p => (System.Drawing.Size?)new System.Drawing.Size(int.Parse(p[0]), int.Parse(p[1]))).FirstOrDefault();

    /// <summary>
    /// Developer tool: "make-icon app.ico [logo.png]" writes the logo (Ui/AppIcon.cs) as the exe's icon file, every size,
    /// and optionally a 256 px picture (the README's).
    /// </summary>
    static int MakeIcon(string[] a)
    {
        string ico = a.FirstOrDefault() ?? "app.ico";
        File.WriteAllBytes(ico, AppIcon.Ico(AppIcon.IcoSizes));
        Console.WriteLine(ico);
        if (a.Length > 1)
        {
            using var bmp = AppIcon.Bitmap(256);
            bmp.Save(a[1], System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine(a[1]);
        }
        return 0;
    }

    /// <summary>
    /// "update [--no-start]": looks for a newer release on GitHub and installs it (the single-file build only, the bridge
    /// closed), then starts it unless --no-start.
    /// </summary>
    static int SelfUpdate(string[] a)
    {
        var cfg = BridgeConfig.Load();
        using var updater = new TrainerBridge.Update.Updater(cfg);
        var release = updater.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (release is null) return Print($"TrainerBridge {Version} is the latest");
        if (!TrainerBridge.Update.Updater.CanInstall) return Print($"{release.Version.ToString(3)} is out: {release.Page} (this build is not the single-file one: get the zip there)", 1);
        if (BridgeApp.IsRunning()) return Print($"{release.Version.ToString(3)} is out: close Trainer Bridge first (it installs by itself while no ride is on)", 1);
        var result = updater.InstallAsync(release, mayRestart: () => !BridgeApp.IsRunning(), CancellationToken.None, start: !a.Contains("--no-start")).GetAwaiter().GetResult();
        return result.Outcome switch
        {
            TrainerBridge.Update.InstallOutcome.Restarting => Print($"updated to {release.Version.ToString(3)}"),
            TrainerBridge.Update.InstallOutcome.Later => Print("not updated: Trainer Bridge was started meanwhile", 1),
            _ => Print($"not updated: {result.Error}", 1),
        };
    }

    /// <summary>
    /// An exception nobody caught (a tray menu item, an async void handler, a timer) is logged with its stack. On the UI
    /// thread the app goes on: before, WinForms showed its own error dialog over the game, or the process ended, and the
    /// log said nothing (review 2026-12-04).
    /// </summary>
    static void LogStrayExceptions()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error($"unhandled on the UI thread: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"unhandled{(e.IsTerminating ? ", the app ends" : "")}: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error($"a task failed unobserved: {e.Exception.Flatten().InnerException ?? e.Exception}");
            e.SetObserved();
        };
    }

    /// <summary>A WinExe has no console; attach to the parent's when started from a terminal without redirection.</summary>
    static void AttachConsoleIfNeeded()
    {
        if (GetStdHandle(-11) is var h && h != IntPtr.Zero && h != new IntPtr(-1)) return;
        AttachConsole(-1);
    }

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
}
