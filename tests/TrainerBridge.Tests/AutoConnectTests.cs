using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

/// <summary>Auto connect on a fake Device Connection screen: which tiles get tapped and when.</summary>
public class AutoConnectTests
{
    sealed class Screen : IScreen
    {
        const int W = 1920, H = 1080;
        public readonly byte[] Px = new byte[W * H * 4];
        public (int Width, int Height) Size => (W, H);
        public void Fill(int x, int y, int w, int h, int rgb)
        {
            for (int yy = y; yy < y + h; yy++)
                for (int xx = x; xx < x + w; xx++)
                {
                    int i = (yy * W + xx) * 4;
                    Px[i] = (byte)rgb; Px[i + 1] = (byte)(rgb >> 8); Px[i + 2] = (byte)(rgb >> 16);
                }
        }
        public byte[] Capture(int x, int y, int width, int height, out int stride)
        {
            stride = width * 4;
            var r = new byte[stride * height];
            for (int row = 0; row < height; row++) Buffer.BlockCopy(Px, ((y + row) * W + x) * 4, r, row * stride, stride);
            return r;
        }
        public string SaveJpeg(string dir, string tag) => throw new NotSupportedException();
    }

    sealed class Pointer : IPointer
    {
        public List<(int X, int Y)> Clicks { get; } = [];
        public void Click(int x, int y) => Clicks.Add((x, y));
        public void Wheel(int x, int y, int notches, bool horizontal = false) { }
        public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { }
    }

    sealed class Front : IForegroundApp { public string ProcessName => "MyWhoosh"; }

    static Screen DevicesScreen()
    {
        var s = new Screen();
        s.Fill(0, 0, 1920, 1080, 0xF3F4F6);
        foreach (var p in MenuScreens.Devices.Probes) s.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        s.Fill(402, 243, 571, 297, 0x3E9A51); // trainer: connected (green)
        s.Fill(210, 555, 367, 252, 0x3A58D2); // heart rate: not connected (blue)
        s.Fill(592, 555, 368, 252, 0x3E9A51); // cadence: connected
        s.Fill(970, 555, 368, 252, 0x3E9A51); // control: connected
        s.Fill(1005, 243, 511, 297, 0xDDE3F9); // secondary power: not connected (light), not in the list
        return s;
    }

    [Fact]
    public void TurnsOnOpenBikeControlFirstThenTapsTheUnconnectedTileOnce()
    {
        var screen = DevicesScreen();
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        bool obc = false;
        var auto = new AutoConnect(menus, watcher, () => obc, ["trainer", "heart rate", "cadence", "speed / control"], settle: TimeSpan.Zero);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 0, 5000);
        Assert.Equal((1581, 80), pointer.Clicks[0]);       // the OpenBikeControl icon (no question appears here)
        obc = true;
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 1, 20000);
        AssertNear((393, 681), pointer.Clicks[1]);         // the heart rate tile (no device found: stays on this screen)
        Thread.Sleep(2500);
        watcher.Look();
        Thread.Sleep(2500);
        Assert.Equal(2, pointer.Clicks.Count);            // nothing else: the other tiles are green, secondary power is not listed
        cts.Cancel();
    }

    [Fact]
    public void HoldingAOnTheDeviceScreenRunsTheSetupThatDoesNotRunByItself()
    {
        var screen = DevicesScreen();
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        var auto = new AutoConnect(menus, watcher, () => true, ["heart rate"], settle: TimeSpan.Zero, automatic: false);
        menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        Thread.Sleep(2500);
        Assert.Empty(pointer.Clicks);                      // not by itself
        Assert.Equal("command auto setup", menus.Handle(MenuKey.HoldA));
        watcher.Look();
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 0, 5000);
        AssertNear((393, 681), pointer.Clicks[0]);         // the heart rate tile
        cts.Cancel();
    }

    [Fact]
    public void TilesWaitUntilMyWhooshIsDoneReconnectingItsSavedDevices()
    {
        var screen = DevicesScreen();
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        var bridgeChanged = DateTime.UtcNow;                // MyWhoosh just connected to the bridge
        var auto = new AutoConnect(menus, watcher, () => true, ["heart rate"], settle: TimeSpan.FromSeconds(3), automatic: false,
            bridgeChanged: () => bridgeChanged);
        menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        menus.Handle(MenuKey.HoldA);                        // asked for right away
        Thread.Sleep(3500);
        Assert.Empty(pointer.Clicks);                       // MyWhoosh may still be connecting its devices: no tile yet
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 0, 10000);
        AssertNear((393, 681), pointer.Clicks[0]);          // then the heart rate tile
        cts.Cancel();
    }

    [Fact]
    public void TheTrainerTileIsLeftAloneWhileMyWhooshIsConnectedToTheBridge()
    {
        var screen = DevicesScreen();
        screen.Fill(402, 243, 571, 297, 0x3A58D2);          // trainer blue: MyWhoosh is still connecting it
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        var auto = new AutoConnect(menus, watcher, () => true, ["trainer", "heart rate"], settle: TimeSpan.Zero, automatic: false,
            bridgeChanged: () => DateTime.UtcNow - TimeSpan.FromSeconds(10), bridgeInUse: () => true);
        menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        menus.Handle(MenuKey.HoldA);
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 0, 8000);
        AssertNear((393, 681), pointer.Clicks[0]);          // heart rate, not the trainer (the first in the list)
        cts.Cancel();
    }

    [Fact]
    public void OpenBikeControlIsTurnedOnWithoutARequestButTheTilesWaitForOne()
    {
        // the devices set up by hand: MyWhoosh left the remote off (no steering, no world list)
        var screen = DevicesScreen();
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        bool obc = false;
        var auto = new AutoConnect(menus, watcher, () => obc, ["heart rate"], settle: TimeSpan.Zero, automatic: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        SpinWait.SpinUntil(() => pointer.Clicks.Count > 0, 6000);
        Assert.Equal((1581, 80), pointer.Clicks.Single());  // the icon, by itself
        obc = true;
        Thread.Sleep(7000);
        watcher.Look();
        Thread.Sleep(2000);
        Assert.Single(pointer.Clicks);                      // the blue heart rate tile is left alone: no request
        cts.Cancel();
    }

    /// <summary>The device screen of a ride (clean-up header) without a power source: what "Forget this device?" leaves.</summary>
    static Screen NoPowerSourceScreen()
    {
        var s = new Screen();
        s.Fill(0, 0, 1920, 1080, 0xF3F4F6);
        foreach (var p in MenuScreens.DevicesInRideCleanUp.Probes) s.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        s.Fill(373, 335, 572, 300, 0x3A58D2);   // Power Source: blue
        s.Fill(470, 380, 160, 100, 0xFFFFFF);
        s.Fill(975, 335, 572, 300, 0xDDE3F9);   // Speed Sensor: light
        return s;
    }

    [Theory]
    [InlineData(60, true)]    // connected for a minute: MyWhoosh forgot the bridge and kept the connection
    [InlineData(5, false)]    // just connected: the tile may still be on its way to green
    public void AForgottenBridgeHasItsConnectionClosedSoThatMyWhooshListsItAgain(int connectedFor, bool closed)
    {
        var screen = NoPowerSourceScreen();
        var pointer = new Pointer();
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        var since = DateTime.UtcNow - TimeSpan.FromSeconds(connectedFor);
        int drops = 0;
        var auto = new AutoConnect(menus, watcher, () => true, ["trainer", "power source"], settle: TimeSpan.Zero, automatic: false,
            bridgeChanged: () => since, bridgeInUse: () => drops == 0, dropBridge: () => { drops++; return 1; });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = auto.RunAsync(cts.Token);

        watcher.Look();
        SpinWait.SpinUntil(() => drops > 0, 5000);
        Assert.Equal(closed ? 1 : 0, drops);
        Assert.Empty(pointer.Clicks);                       // nothing pressed for it
        cts.Cancel();
    }

    static void AssertNear((int X, int Y) expected, (int X, int Y) actual) =>
        Assert.True(Math.Abs(expected.X - actual.X) <= 10 && Math.Abs(expected.Y - actual.Y) <= 10, $"expected about {expected}, got {actual}");

    [Fact]
    public void TilesAreFoundInBothLayoutsOfTheDeviceScreen()
    {
        // with a power source: six tiles
        var menus = new MenuNavigator(DevicesScreen(), new Pointer(), new Front());
        var tiles = menus.Read(MenuScreens.FindDeviceTiles);
        Assert.Equal(["trainer", "secondary power", "heart rate", "cadence", "speed / control"], tiles.Select(t => t.Name));
        Assert.Equal([TileState.Connected, TileState.Optional, TileState.Unconnected, TileState.Connected, TileState.Connected],
            tiles.Select(t => t.State));

        // without one: Power Source and Speed Sensor in the middle, Skip instead of Ride
        var s = new Screen();
        s.Fill(0, 0, 1920, 1080, 0xF3F4F6);
        foreach (var p in MenuScreens.Devices.Probes) s.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        s.Fill(373, 335, 572, 300, 0x3A58D2);
        s.Fill(470, 380, 160, 100, 0xFFFFFF);  // the white bike icon: a hole, not a gap
        s.Fill(975, 335, 572, 300, 0xDDE3F9);
        menus = new MenuNavigator(s, new Pointer(), new Front());
        tiles = menus.Read(MenuScreens.FindDeviceTiles);
        Assert.Equal(["power source", "speed sensor"], tiles.Select(t => t.Name));
        Assert.Equal([TileState.Unconnected, TileState.Optional], tiles.Select(t => t.State));
        Assert.Equal(["power source", "speed sensor", "Next"], menus.Recognize()!.Targets.Select(t => t.Name));
    }
}
