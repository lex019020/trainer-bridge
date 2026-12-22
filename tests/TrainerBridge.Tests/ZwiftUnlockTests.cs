using System.Text.Json;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

/// <summary>
/// ClickUnlockBy Zwift: the Zwift app pairs the left Click before MyWhoosh when its last pairing is old, found from the
/// app's log; the launcher's start button found by its words.
/// </summary>
public class ZwiftUnlockTests
{
    sealed class FakeApp : IAppLauncher
    {
        public bool Running;
        public int Launches;
        public bool IsRunning => Running;
        public bool Launch() { Launches++; return true; }
    }

    sealed class FakeZwift : IZwiftApp
    {
        public bool Installed = true, Running;
        public DateTime? Logged;
        public int Pairs;
        public TaskCompletionSource<bool> Result = new();
        /// <summary>The game reached a screen that looks for devices (null: not yet).</summary>
        public Action? PressNow;
        public bool IsInstalled => Installed;
        public bool IsRunning => Running;
        public DateTime? LastPairedUtc(string address) => Logged;
        public Task<bool> PairAsync(string address, Action pressNow, CancellationToken ct) { Pairs++; PressNow = pressNow; return Result.Task; }
        /// <summary>The game quits when this ends (its window went at once).</summary>
        public TaskCompletionSource Quit = new();
        public int Closes;
        public Task CloseAsync() { Closes++; return Quit.Task; }
    }

    static readonly TimeSpan Every = TimeSpan.FromHours(20);

    sealed class Setup
    {
        public readonly FakeApp MyWhoosh = new();
        public readonly FakeZwift Zwift = new();
        public DateTime Own, NotEnabled;
        public readonly List<LaunchStage> Stages = [];
        public readonly ZwiftFirst First;

        public Setup()
        {
            First = new ZwiftFirst(MyWhoosh, Zwift, "AA:BB:CC:DD:12:34", Every, () => Own, () => NotEnabled, t => Own = t);
            First.Changed += Stages.Add;
        }
    }

    [Fact]
    public void PairedRecentlyMyWhooshStartsStraightAway()
    {
        var s = new Setup();
        s.Zwift.Logged = DateTime.UtcNow.AddHours(-2);   // the user ran the Zwift app this morning
        Assert.False(s.First.Due(DateTime.UtcNow));
        Assert.True(s.First.Launch());
        Assert.Equal(1, s.MyWhoosh.Launches);
        Assert.Equal(0, s.Zwift.Pairs);
        Assert.Empty(s.Stages);
    }

    [Fact]
    public async Task NeverPairedTheZwiftAppComesFirstThenMyWhoosh()
    {
        var s = new Setup();
        Assert.True(s.First.Due(DateTime.UtcNow));
        Assert.True(s.First.Launch());
        Assert.True(s.First.Busy);
        Assert.True(s.First.AwaitsLeft);                // the right Click is not connected meanwhile either
        Assert.True(s.First.IsRunning);                 // the offer to start MyWhoosh does not come back meanwhile
        Assert.Equal(0, s.MyWhoosh.Launches);
        Assert.True(s.First.Launch());                  // a second start while busy does nothing
        // the step runs on the thread pool: on a busy CI runner 2 s were not always enough (2026-12-04)
        Assert.True(SpinWait.SpinUntil(() => s.Zwift.PressNow is not null, 10_000), "the step did not start within 10 s");
        Assert.Equal([LaunchStage.Zwift], s.Stages);    // "wait": the game is still loading, no press yet
        s.Zwift.PressNow!();                            // the game looks for devices
        Assert.Equal([LaunchStage.Zwift, LaunchStage.ZwiftPress], s.Stages);
        s.Zwift.Result.SetResult(true);
        // the game has the Click: it is closed, and MyWhoosh starts while it is still quitting (out of sight)
        Assert.True(SpinWait.SpinUntil(() => s.MyWhoosh.Launches == 1, 10_000));
        Assert.Equal(1, s.Zwift.Closes);
        Assert.False(s.First.AwaitsLeft);
        Assert.True(s.First.Busy);                      // the left Click stays the Zwift app's until it has quit
        Assert.Equal([LaunchStage.Zwift, LaunchStage.ZwiftPress, LaunchStage.ZwiftDone], s.Stages);
        s.Zwift.Quit.SetResult();
        await s.First.Running!;
        Assert.Equal(1, s.Zwift.Pairs);
        Assert.False(s.First.Busy);
        Assert.Equal(1, s.MyWhoosh.Launches);
        Assert.True(DateTime.UtcNow - s.Own < TimeSpan.FromSeconds(5));
        Assert.Equal([LaunchStage.Zwift, LaunchStage.ZwiftPress, LaunchStage.ZwiftDone, LaunchStage.None], s.Stages);
        Assert.False(s.First.Due(DateTime.UtcNow));     // and not again today
        Assert.True(s.First.Due(DateTime.UtcNow + Every));
    }

    [Fact]
    public async Task AFailureAfterThePairingStillEndsTheStep()
    {
        var myWhoosh = new FakeApp();
        var zwift = new FakeZwift();
        var stages = new List<LaunchStage>();
        // saving the pairing throws (the state was being changed meanwhile): Busy once stayed true for good
        var first = new ZwiftFirst(myWhoosh, zwift, "AA:BB:CC:DD:12:34", Every, () => default, () => default,
            _ => throw new InvalidOperationException("Collection was modified"));
        first.Changed += s => { lock (stages) stages.Add(s); };
        Assert.True(first.Launch());
        zwift.Result.SetResult(true);
        zwift.Quit.SetResult();
        await first.Running!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(first.Busy);
        Assert.False(first.AwaitsLeft);
        Assert.Equal(1, myWhoosh.Launches);
        lock (stages) Assert.Equal(LaunchStage.None, stages[^1]);
    }

    [Fact]
    public async Task MyWhooshStartsEvenWhenTheZwiftAppDidNotPair()
    {
        var s = new Setup();
        s.First.Launch();
        s.Zwift.Result.SetResult(false);
        s.Zwift.Quit.SetResult();
        await s.First.Running!;
        Assert.Equal(1, s.MyWhoosh.Launches);
        Assert.Equal(1, s.Zwift.Closes);                // closed either way
        Assert.DoesNotContain(LaunchStage.ZwiftDone, s.Stages);
        Assert.Equal(default, s.Own);
        Assert.True(s.First.Due(DateTime.UtcNow));
    }

    [Fact]
    public void SeenNotEnabledSinceTheLastPairingMakesItDue()
    {
        var s = new Setup();
        s.Own = DateTime.UtcNow.AddHours(-3);
        Assert.False(s.First.Due(DateTime.UtcNow));
        s.NotEnabled = DateTime.UtcNow.AddHours(-1);
        Assert.True(s.First.Due(DateTime.UtcNow));
        s.Zwift.Logged = DateTime.UtcNow.AddMinutes(-30); // paired in the Zwift app after that
        Assert.False(s.First.Due(DateTime.UtcNow));
    }

    [Fact]
    public void NoZwiftAppOrOneRunningAlreadyMyWhooshStartsStraightAway()
    {
        var s = new Setup();
        s.Zwift.Installed = false;
        s.First.Launch();
        Assert.Equal(1, s.MyWhoosh.Launches);
        s.Zwift.Installed = true;
        s.Zwift.Running = true;
        s.First.Launch();
        Assert.Equal(2, s.MyWhoosh.Launches);
        Assert.Equal(0, s.Zwift.Pairs);
    }

    [Fact]
    public async Task PairNowLeavesMyWhooshAlone()
    {
        var s = new Setup();
        s.MyWhoosh.Running = true;
        Assert.StartsWith("not now", s.First.PairNow());
        s.MyWhoosh.Running = false;
        Assert.StartsWith("the Zwift app is starting", s.First.PairNow());
        s.Zwift.Result.SetResult(true);
        s.Zwift.Quit.SetResult();
        await s.First.Running!;
        Assert.Equal(0, s.MyWhoosh.Launches);
        Assert.Contains("paired in the Zwift app", s.First.Describe(DateTime.UtcNow));
    }

    [Fact]
    public void TheClickIsNamedByTheEndOfItsAddress()
    {
        Assert.Equal("1234", ZwiftLog.Suffix("AA:BB:CC:DD:12:34"));
        Assert.Equal("567F", ZwiftLog.Suffix("ab-cd-ef-01-56-7f"));
        Assert.Equal("", ZwiftLog.Suffix(""));
    }

    static readonly string[] Log1 =
    [
        "[15:15:15] Log Time: 15:15:15 2026-12-03",
        "[15:16:31] INFO LEVEL: [GameState] ZSF_POST_LOGIN_INIT -> ZSF_PAIRING_SCREEN",
        "[15:17:39] INFO LEVEL: [ZwiftProtocol] Comms established with D500V2-0000.",
        "[15:18:25] INFO LEVEL: [BLE] Device selected for role (device: Zwift Click 1234, role: ZP User Input)",
        "[15:18:29] INFO LEVEL: [ZwiftProtocol] Comms established with Zwift Click 1234.",
        "              a line without a time",
        "[15:20:02] INFO LEVEL: [GameState] ZSF_PAIRING_SCREEN -> ZSF_DROPIN_SCREEN",
    ];

    [Fact]
    public void TheLogSaysWhenTheAppConnectedTheClick()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal(new DateTime(2026, 12, 3, 15, 18, 29, DateTimeKind.Utc), ZwiftLog.LastConnected(Log1, "1234", utc));
        Assert.Null(ZwiftLog.LastConnected(Log1, "567F", utc));
        Assert.Equal("ZSF_DROPIN_SCREEN", ZwiftLog.LastState(Log1));
        // without the "Log Time" line there is no date: nothing is guessed
        Assert.Null(ZwiftLog.LastConnected(Log1.Skip(1), "1234", utc));
    }

    [Fact]
    public void ThePressIsAskedForOnceTheAppLooksForDevices()
    {
        // 2026-12-04 18:11: launcher, then sign-in and loading (~60 s), then its home screen, which reconnects devices
        foreach (var early in new[] { null, "ZSF_TOKEN_LOGIN", "ZSF_EULA", "ZSF_TRAINING_PLAN", "ZSF_POST_LOGIN_INIT" })
            Assert.False(ZwiftLog.LooksForDevices(early));
        Assert.True(ZwiftLog.LooksForDevices("ZSF_PAIRING_SCREEN"));
        Assert.True(ZwiftLog.LooksForDevices("ZSF_DROPIN_SCREEN"));
        // right after the start Log.txt can still be the last run's: its home screen must not count
        var utc = TimeZoneInfo.Utc;
        DateTime At(int h, int m, int s) => new(2026, 12, 3, h, m, s, DateTimeKind.Utc);
        Assert.Null(ZwiftLog.LastState(Log1, At(15, 30, 0), utc));
        Assert.Equal("ZSF_DROPIN_SCREEN", ZwiftLog.LastState(Log1, At(15, 16, 0), utc));
        Assert.Equal("ZSF_DROPIN_SCREEN", ZwiftLog.LastState(Log1, At(15, 20, 3), utc));   // the log's whole seconds
        Assert.Null(ZwiftLog.LastState(Log1, At(15, 20, 5), utc));
    }

    [Fact]
    public void TheGamesLogIsReadAsItGrows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-logtail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "Log.txt");
        try
        {
            var tail = new LogTail(path);
            Assert.False(tail.Read());                                  // not there yet
            void Append(string text)
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var b = System.Text.Encoding.UTF8.GetBytes(text);
                fs.Write(b);
            }
            Append("\uFEFF[15:15:15] Log Time: 15:15:15 2026-12-03\r\n[15:16:31] INFO LEVEL: [GameState] ZSF_POST_LOGIN_INIT -> ZSF_DROPIN_SCREEN\r\n[15:18:2");
            Assert.True(tail.Read());
            Assert.Equal(2, tail.Lines.Count);                          // the line being written waits
            Assert.StartsWith("[15:15:15] Log Time", tail.Lines[0]);    // no mark, no \r
            Assert.Equal("ZSF_DROPIN_SCREEN", ZwiftLog.LastState(tail.Lines));
            Assert.False(tail.Read());                                  // nothing new
            Append("9] INFO LEVEL: [ZwiftProtocol] Comms established with Zwift Click 1234.\r\n");
            Assert.True(tail.Read());
            Assert.Equal(new DateTime(2026, 12, 3, 15, 18, 29, DateTimeKind.Utc), ZwiftLog.LastConnected(tail.Lines, "1234", TimeZoneInfo.Utc));
            // the next run: the game moves the file aside and begins a new one
            File.Move(path, Path.Combine(dir, "Log (old 1).txt"));
            Append("[16:00:00] Log Time: 16:00:00 2026-12-03\n[16:00:05] INFO LEVEL: [GameState] ZSF_TOKEN_LOGIN -> ZSF_EULA\n");
            Assert.True(tail.Read());
            Assert.Equal(2, tail.Lines.Count);
            Assert.Null(ZwiftLog.LastConnected(tail.Lines, "1234", TimeZoneInfo.Utc));
            Assert.Equal("ZSF_EULA", ZwiftLog.LastState(tail.Lines));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void TheLauncherIsFoundWhereWindowsListsZwiftOrInTheUsualFolders()
    {
        // as the laptop's registry lists it (the Inno Setup entry of Zwift's own installer, winget's too)
        var zwift = new ZwiftInstall.Listed("Zwift version 1.2.0", "Zwift, LLC", @"C:\Program Files (x86)\Zwift\", @"C:\Program Files (x86)\Zwift\ZwiftLauncher.exe");
        Assert.Equal(@"C:\Program Files (x86)\Zwift\ZwiftLauncher.exe", ZwiftInstall.FromListing(zwift));
        // an icon in quotes with an index, or none at all: the folder
        Assert.Equal(@"E:\Apps\Zwift\ZwiftLauncher.exe", ZwiftInstall.FromListing(zwift with { Icon = @"""E:\Apps\Zwift\ZwiftLauncher.exe"",0" }));
        Assert.Equal(@"E:\Apps\Zwift\ZwiftLauncher.exe", ZwiftInstall.FromListing(zwift with { Location = @"""E:\Apps\Zwift""", Icon = null }));
        // something else with Zwift in its name
        Assert.Null(ZwiftInstall.FromListing(new("Zwift Companion Helper", "Someone Else", @"C:\X", null)));
        Assert.Null(ZwiftInstall.FromListing(new("MyWhoosh", "MyWhoosh", @"C:\X", null)));

        var usual = ZwiftInstall.UsualFolders(@"C:\Program Files (x86)", @"C:\Program Files", @"C:\Users\u\AppData\Local", [@"C:\", @"D:\"]).ToList();
        Assert.Equal(@"C:\Program Files (x86)\Zwift", usual[0]);                 // Zwift's own default first
        Assert.Contains(@"D:\Zwift", usual);
        Assert.Contains(@"D:\Games\Zwift", usual);
        Assert.Equal(usual.Count, usual.Distinct(StringComparer.OrdinalIgnoreCase).Count());   // C:\Program Files… once

        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\Games\Zwift\ZwiftLauncher.exe" };
        Assert.Equal(@"D:\Games\Zwift\ZwiftLauncher.exe", ZwiftInstall.Find(null, [], usual, there.Contains));
        Assert.Null(ZwiftInstall.Find(null, [zwift], usual.Take(3), there.Contains));          // not installed
        // the chosen one first (a folder will do); gone, the others count
        there.Add(@"F:\Z\ZwiftLauncher.exe");
        Assert.Equal(@"F:\Z\ZwiftLauncher.exe", ZwiftInstall.Find(@"F:\Z", [], usual, there.Contains));
        Assert.Equal(@"D:\Games\Zwift\ZwiftLauncher.exe", ZwiftInstall.Find(@"G:\Old\ZwiftLauncher.exe", [], usual, there.Contains));
    }

    [Fact]
    public void APickedFileMeansTheLauncherNextToIt()
    {
        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"E:\Zwift\ZwiftLauncher.exe", @"E:\Zwift\ZwiftApp.exe" };
        Assert.Equal(@"E:\Zwift\ZwiftLauncher.exe", ZwiftInstall.LauncherFor(@"E:\Zwift\ZwiftLauncher.exe", there.Contains));
        // the game picked: the launcher next to it (the bridge never starts the game itself)
        Assert.Equal(@"E:\Zwift\ZwiftLauncher.exe", ZwiftInstall.LauncherFor(@"E:\Zwift\ZwiftApp.exe", there.Contains));
        Assert.Null(ZwiftInstall.LauncherFor(@"E:\Other\Setup.exe", there.Contains));
        Assert.Null(ZwiftInstall.LauncherFor("", there.Contains));
    }

    [Fact]
    public void PastMidnightTheDateMovesOn()
    {
        string[] log =
        [
            "[23:58:00] Log Time: 23:58:00 2026-12-03",
            "[23:59:30] INFO LEVEL: [ZwiftProtocol] Comms established with Zwift Click 1234.",
            "[00:01:10] INFO LEVEL: [ZwiftProtocol] Comms established with Zwift Click 1234.",
        ];
        Assert.Equal(new DateTime(2026, 12, 4, 0, 1, 10, DateTimeKind.Utc), ZwiftLog.LastConnected(log, "1234", TimeZoneInfo.Utc));
    }

    static TextLine Line(params (string Text, int X)[] words) =>
        new(string.Join(' ', words.Select(w => w.Text)), words.Select(w => new TextWord(w.Text, w.X, 500, w.Text.Length * 12, 24)).ToList());

    [Fact]
    public void TheStartButtonIsFoundByItsWords()
    {
        var lines = new[] { Line(("CHANGE", 700), ("USER", 790)), Line(("Let's", 1000), ("Go", 1070), ("now", 1200)) };
        var go = TextFind.Phrase(lines, "LET'S GO");
        Assert.NotNull(go);
        Assert.Equal((1000, 500, 1070 + 24 - 1000, 24), (go!.Value.X, go.Value.Y, go.Value.Width, go.Value.Height));
        Assert.Null(TextFind.Phrase(lines, "UPDATE LATER"));
        // read as one word, or without the apostrophe
        Assert.NotNull(TextFind.Phrase([Line(("LETSGO", 1000))], "LET'S GO"));
        Assert.NotNull(TextFind.Phrase([Line(("LETS", 1000), ("GO", 1060))], "LET'S GO"));
        // not two words far apart in a line of other words
        Assert.Null(TextFind.Phrase([Line(("LET'S", 100), ("RIDE", 160), ("GO", 220))], "LET'S GO"));
    }

    [Fact]
    public void EachWayToEnableTheLeftClickIsExplained()
    {
        Assert.Equal(Enum.GetValues<ClickUnlockMethod>().Order(), ClickUnlockChoice.Order.Order());
        Assert.Contains("free", ClickUnlockChoice.Explain(ClickUnlockMethod.Zwift));
        Assert.Contains(ClickUnlockChoice.HelperContact, ClickUnlockChoice.Explain(ClickUnlockMethod.Helper));
        Assert.Contains("@", ClickUnlockChoice.HelperContact);
        Assert.Equal(3, ClickUnlockChoice.Order.Select(ClickUnlockChoice.Title).Distinct().Count());
    }

    [Fact]
    public void TheUnlockMethodIsAHelperUnlessSetOtherwise()
    {
        Assert.Equal(ClickUnlockMethod.Helper, new BridgeConfig().ClickUnlockBy);
        var cfg = new BridgeConfig { ClickUnlockBy = (ClickUnlockMethod)7, ZwiftUnlockHours = 40 };
        cfg.Validate();
        Assert.Equal(ClickUnlockMethod.Helper, cfg.ClickUnlockBy);
        Assert.Equal(23, cfg.ZwiftUnlockHours);
        Assert.Contains("\"ClickUnlockBy\": \"Helper\"", new BridgeConfig().ToJson());
        var read = JsonSerializer.Deserialize<BridgeConfig>("{\"ClickUnlockBy\": \"Zwift\"}", BridgeConfig.Json)!;
        Assert.Equal(ClickUnlockMethod.Zwift, read.ClickUnlockBy);
    }

    [Fact]
    public void AHelperDroppedNextToTheBridgeIsFoundByItsName()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tb-helper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string Touch(string name, int minutesAgo)
            {
                string f = Path.Combine(dir, name);
                File.WriteAllText(f, "");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-minutesAgo));
                return f;
            }

            Assert.Null(UnlockHelperFile.Find("", dir));
            Touch("other-program.exe", 0);
            Touch("click-unlock-helper.txt", 0);
            Assert.Null(UnlockHelperFile.Find("", dir));         // only that name, and only something it can run

            var cmd = Touch("click-unlock-helper.cmd", 0);
            Assert.Equal(cmd, UnlockHelperFile.Find("", dir));
            var exe = Touch("click-unlock-helper.exe", 10);
            Assert.Equal(exe, UnlockHelperFile.Find(null, dir));   // an exe before a script
            var again = Touch("click-unlock-helper (1).exe", 1);
            Assert.Equal(again, UnlockHelperFile.Find("", dir));  // the newest download

            var elsewhere = Touch("my-own-name.exe", 0);
            Assert.Equal(elsewhere, UnlockHelperFile.Find(elsewhere, dir));                          // the configured one first
            Assert.Equal(again, UnlockHelperFile.Find(Path.Combine(dir, "gone.exe"), dir));         // not there: next to the bridge
            Assert.Null(UnlockHelperFile.Find("", Path.Combine(dir, "no-such-folder")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Unlock_helper_file_unix_and_multi_folder_search()
    {
        string primary = Path.Combine(Path.GetTempPath(), "tb-helper-u1-" + Guid.NewGuid().ToString("N"));
        string fallback = Path.Combine(Path.GetTempPath(), "tb-helper-u2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(primary);
        Directory.CreateDirectory(fallback);
        try
        {
            var exec = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string Touch(string dir, string name, int minutesAgo, bool executable = false)
            {
                string f = Path.Combine(dir, name);
                File.WriteAllText(f, "");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-minutesAgo));
                if (executable) exec.Add(f);
                return f;
            }
            bool IsExec(FileInfo f) => exec.Contains(f.FullName);

            Touch(fallback, "click-unlock-helper.txt", 0, executable: true);
            Touch(fallback, "click-unlock-helper.exe", 0, executable: true);
            Touch(fallback, "click-unlock-helper-not-exec", 0, executable: false);
            Assert.Null(UnlockHelperFile.FindCore("", windows: false, IsExec, primary, fallback));

            var script = Touch(fallback, "click-unlock-helper.sh", 0);
            Assert.Equal(script, UnlockHelperFile.FindCore("", windows: false, IsExec, primary, fallback));

            var versioned = Touch(fallback, "click-unlock-helper-osx-arm64-0.4.8", 5, executable: true);
            Assert.Equal(versioned, UnlockHelperFile.FindCore("", windows: false, IsExec, primary, fallback));

            var exact = Touch(fallback, "click-unlock-helper", 10, executable: true);
            Assert.Equal(exact, UnlockHelperFile.FindCore("", windows: false, IsExec, primary, fallback));

            // Earlier folder (e.g. data/config folder) wins over fallback folder (e.g. .app parent / BaseDirectory)
            var inPrimary = Touch(primary, "click-unlock-helper", 20, executable: true);
            Assert.Equal(inPrimary, UnlockHelperFile.FindCore("", windows: false, IsExec, primary, fallback));

            // Explicit configured path still wins over everything
            var configured = Touch(fallback, "custom-helper", 30, executable: true);
            Assert.Equal(configured, UnlockHelperFile.FindCore(configured, windows: false, IsExec, primary, fallback));
        }
        finally
        {
            Directory.Delete(primary, recursive: true);
            Directory.Delete(fallback, recursive: true);
        }
    }
}
