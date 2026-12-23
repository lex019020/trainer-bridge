using TrainerBridge.Core;
using TrainerBridge.Core.Menus;

namespace TrainerBridge.Tests;

/// <summary>Auto connect on a fake Device Connection screen: which tiles get tapped and when.</summary>
public class AutoConnectTests
{
    static FakeScreen DevicesScreen()
    {
        var s = new FakeScreen();
        s.Fill(0, 0, 1920, 1080, 0xF3F4F6);
        foreach (var p in MenuScreens.Devices.Probes) s.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        s.Fill(402, 243, 571, 297, 0x3E9A51); // trainer: connected (green)
        s.Fill(210, 555, 367, 252, 0x3A58D2); // heart rate: not connected (blue)
        s.Fill(592, 555, 368, 252, 0x3E9A51); // cadence: connected
        s.Fill(970, 555, 368, 252, 0x3E9A51); // control: connected
        s.Fill(1005, 243, 511, 297, 0xDDE3F9); // secondary power: not connected (light), not in the list
        return s;
    }

    /// <summary>
    /// A fake MyWhoosh, the navigator and the watcher on a fake clock: the setup's steps are run here as its loop runs
    /// them (a second, the watcher's look, one step), with no real waiting.
    /// </summary>
    sealed class Rig
    {
        public readonly FakeScreen Screen;
        public readonly FakePointer Pointer;
        public readonly FakeClock Clock = new();
        public readonly MenuNavigator Menus;
        public readonly ScreenWatcher Watcher;

        /// <param name="onClick">The fake MyWhoosh's answer to a click (gets the rig: plan a screen on its clock).</param>
        public Rig(FakeScreen screen, Action<Rig, (int X, int Y)>? onClick = null)
        {
            Screen = screen;
            Pointer = new FakePointer(p => onClick?.Invoke(this, p));
            Menus = new MenuNavigator(screen, Pointer, new FakeForeground(), clock: Clock);
            Watcher = new ScreenWatcher(Menus, new JunctionChooser(screen, Pointer, new FakeForeground()));
            Watcher.Look();
        }

        public int Clicks { get { lock (Pointer.Clicks) return Pointer.Clicks.Count; } }

        /// <summary>The setup's loop for up to <paramref name="time"/>, until <paramref name="until"/> holds.</summary>
        public void Run(AutoConnect auto, TimeSpan time, Func<bool>? until = null)
        {
            var end = Clock.UtcNow + time;
            while (Clock.UtcNow < end && until?.Invoke() != true)
            {
                Clock.Advance(TimeSpan.FromSeconds(1));
                Watcher.Look();
                auto.Step();
            }
        }
    }

    static readonly TimeSpan HalfAMinute = TimeSpan.FromSeconds(30);

    [Fact]
    public void TurnsOnOpenBikeControlFirstThenTapsTheUnconnectedTileOnce()
    {
        var rig = new Rig(DevicesScreen());
        bool obc = false;
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => obc, ["trainer", "heart rate", "cadence", "speed / control"],
            settle: TimeSpan.Zero, clock: rig.Clock);

        rig.Run(auto, HalfAMinute, until: () => rig.Clicks > 0);
        Assert.Equal((1581, 80), rig.Pointer.Clicks[0]);   // the OpenBikeControl icon (no question appears here)
        obc = true;
        rig.Run(auto, HalfAMinute, until: () => rig.Clicks > 1);
        AssertNear((393, 681), rig.Pointer.Clicks[1]);     // the heart rate tile (no device found: stays on this screen)
        rig.Run(auto, HalfAMinute);
        Assert.Equal(2, rig.Clicks);                       // nothing else: the other tiles are green, secondary power is not listed
    }

    /// <summary>The OpenBikeControl icon asks "OpenBikeControl instance found…": the setup answers Yes.</summary>
    [Fact]
    public void TheOpenBikeControlQuestionIsAnsweredYes()
    {
        var icon = MenuScreens.ObcIcon(MenuScreens.Devices).Area;
        var rig = new Rig(DevicesScreen(), (rig, p) =>
        {
            if (At(icon, p)) rig.Clock.After(TimeSpan.FromMilliseconds(500), () => rig.Screen.Show(MenuScreens.Discard));
        });
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => false, ["heart rate"], settle: TimeSpan.Zero, clock: rig.Clock);

        rig.Run(auto, HalfAMinute, until: () => rig.Clicks > 1);
        Assert.Equal(2, rig.Clicks);
        Assert.True(At(MenuScreens.DiscardYes.Area, rig.Pointer.Clicks[1]), $"Yes expected, got {rig.Pointer.Clicks[1]}");
    }

    [Fact]
    public void HoldingAOnTheDeviceScreenRunsTheSetupThatDoesNotRunByItself()
    {
        var rig = new Rig(DevicesScreen());
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["heart rate"], settle: TimeSpan.Zero, automatic: false,
            clock: rig.Clock);
        rig.Menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };

        rig.Run(auto, HalfAMinute);
        Assert.Equal(0, rig.Clicks);                       // not by itself
        Assert.Equal("command auto setup", rig.Menus.Handle(MenuKey.HoldA));
        rig.Run(auto, TimeSpan.FromSeconds(5), until: () => rig.Clicks > 0);
        AssertNear((393, 681), rig.Pointer.Clicks[0]);     // the heart rate tile
    }

    [Fact]
    public void TilesWaitUntilMyWhooshIsDoneReconnectingItsSavedDevices()
    {
        var rig = new Rig(DevicesScreen());
        var bridgeChanged = rig.Clock.UtcNow;              // MyWhoosh just connected to the bridge
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["heart rate"], settle: TimeSpan.FromSeconds(3), automatic: false,
            bridgeChanged: () => bridgeChanged, clock: rig.Clock);
        rig.Menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };

        rig.Menus.Handle(MenuKey.HoldA);                   // asked for right away
        rig.Run(auto, TimeSpan.FromSeconds(5));
        Assert.Equal(0, rig.Clicks);                       // MyWhoosh may still be connecting its devices: no tile yet
        rig.Run(auto, TimeSpan.FromSeconds(10), until: () => rig.Clicks > 0);
        AssertNear((393, 681), rig.Pointer.Clicks[0]);     // then the heart rate tile
    }

    [Fact]
    public void TheTrainerTileIsLeftAloneWhileMyWhooshIsConnectedToTheBridge()
    {
        var screen = DevicesScreen();
        screen.Fill(402, 243, 571, 297, 0x3A58D2);         // trainer blue: MyWhoosh is still connecting it
        var rig = new Rig(screen);
        var connected = rig.Clock.UtcNow - TimeSpan.FromSeconds(10);
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["trainer", "heart rate"], settle: TimeSpan.Zero, automatic: false,
            bridgeChanged: () => connected, bridgeInUse: () => true, clock: rig.Clock);
        rig.Menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };

        rig.Menus.Handle(MenuKey.HoldA);
        rig.Run(auto, TimeSpan.FromSeconds(8), until: () => rig.Clicks > 0);
        AssertNear((393, 681), rig.Pointer.Clicks[0]);     // heart rate, not the trainer (the first in the list)
    }

    [Fact]
    public void OpenBikeControlIsTurnedOnWithoutARequestButTheTilesWaitForOne()
    {
        // the devices set up by hand: MyWhoosh left the remote off (no steering, no world list)
        var rig = new Rig(DevicesScreen());
        bool obc = false;
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => obc, ["heart rate"], settle: TimeSpan.Zero, automatic: false,
            clock: rig.Clock);

        rig.Run(auto, TimeSpan.FromSeconds(6), until: () => rig.Clicks > 0);
        Assert.Equal((1581, 80), rig.Pointer.Clicks.Single()); // the icon, by itself
        obc = true;
        rig.Run(auto, HalfAMinute);
        Assert.Single(rig.Pointer.Clicks);                 // the blue heart rate tile is left alone: no request
    }

    static readonly string[] BridgeTiles = ["cadence", "speed / control"];
    const int Blue = 0x3A58D2, Green = 0x3E9A51;
    const int CadenceX = 592, ControlX = 970;

    static void Tile(FakeScreen s, int x, int rgb) => s.Fill(x, 555, 368, 252, rgb);

    /// <summary>
    /// A MyWhoosh with cadence and controls (and the heart rate) unconnected: a tap on a tile shows the list of found
    /// devices, a Pair turns the tile green.
    /// </summary>
    /// <param name="lan">The rows of the list, top down: true for a device on the network (the bridge).</param>
    static Rig UnpairedBridge(params bool[] lan)
    {
        var devices = DevicesScreen();
        Tile(devices, CadenceX, Blue);
        Tile(devices, ControlX, Blue);
        var px = devices.Px;
        int tapped = 0;
        return new Rig(devices, (rig, p) =>
        {
            if (rig.Menus.Recognize()?.Screen == MenuScreens.Devices)
            {
                if (p.Y is < 555 or > 807) return;
                tapped = p.X < CadenceX ? 210 : p.X < ControlX ? CadenceX : ControlX;
                rig.Screen.Show(MenuScreens.AvailableDevices);
                for (int i = 0; i < lan.Length; i++)
                {
                    int y = 266 + 120 * i;
                    rig.Screen.Fill(1340, y, 246, 70, 0x20242C);          // the Pair pill
                    if (!lan[i]) continue;
                    rig.Screen.Fill(356, y + 13, 40, 6, 0x20242C);        // the network port icon's edges
                    rig.Screen.Fill(356, y + 50, 40, 6, 0x20242C);
                }
            }
            else
            {
                bool pair = p.X > 1300;
                var back = new FakeScreen(px);
                if (pair) Tile(back, tapped, Green);
                rig.Screen.Show(null);
                back.Px.CopyTo(rig.Screen.Px, 0);
            }
        });
    }

    [Fact]
    public void CadenceAndControlsArePairedWithTheBridgeByThemselvesOnceMyWhooshIsConnectedToIt()
    {
        var rig = UnpairedBridge(false, true);             // a power meter above the bridge in the list
        bool connected = false;
        var since = rig.Clock.UtcNow;
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["heart rate"], automatic: false,
            bridgeChanged: () => since, bridgeInUse: () => connected, clock: rig.Clock, bridgeTiles: BridgeTiles);

        rig.Run(auto, HalfAMinute);
        Assert.Equal(0, rig.Clicks);                       // MyWhoosh has not connected to the bridge yet

        (connected, since) = (true, rig.Clock.UtcNow);
        rig.Run(auto, HalfAMinute, until: () => rig.Clicks >= 4);
        Assert.True(rig.Clock.UtcNow - since < TimeSpan.FromSeconds(20), $"took {rig.Clock.UtcNow - since}");
        rig.Run(auto, HalfAMinute);
        Assert.Equal(4, rig.Clicks);                       // each tile once; the blue heart rate waits for a request
        AssertNear((775, 681), rig.Pointer.Clicks[0]);
        AssertNear((1463, 420), rig.Pointer.Clicks[1]);    // the second row: the bridge, not the meter
        AssertNear((1153, 681), rig.Pointer.Clicks[2]);
        AssertNear((1463, 420), rig.Pointer.Clicks[3]);
    }

    [Fact]
    public void OnlyTheBridgeIsPairedByItself()
    {
        var rig = UnpairedBridge(false);                   // the list has a Bluetooth sensor only
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, [], automatic: false,
            bridgeInUse: () => true, clock: rig.Clock, bridgeTiles: ["cadence"]);

        rig.Run(auto, HalfAMinute);
        Assert.Equal(2, rig.Clicks);                       // the tile, then back
        Assert.True(At(MenuScreens.AvailableDevices.Back!.Area, rig.Pointer.Clicks[1]), $"back expected, got {rig.Pointer.Clicks[1]}");
    }

    /// <summary>A tile the rider disconnected stays so; the next MyWhoosh session starts afresh, whatever was done a moment before.</summary>
    [Fact]
    public void ATileForgottenByHandIsPairedAgainOnlyInTheNextSession()
    {
        var rig = UnpairedBridge(true);
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, [], automatic: false,
            bridgeInUse: () => true, clock: rig.Clock, bridgeTiles: ["cadence"]);

        rig.Run(auto, HalfAMinute);
        Assert.Equal(2, rig.Clicks);                       // paired
        Tile(rig.Screen, CadenceX, Blue);                  // "Forget this device?" → Yes, by the rider
        rig.Run(auto, HalfAMinute);
        Assert.Equal(2, rig.Clicks);

        auto.NewSession();
        rig.Run(auto, HalfAMinute);
        Assert.Equal(4, rig.Clicks);
    }

    static bool At(Area a, (int X, int Y) p) => (a.Cx, a.Cy) == p;

    /// <summary>
    /// Asked for in the pause menu, the setup opens the device screen and presses Next there when done, also when the
    /// rider held A once more on the device screen meanwhile (that hold used to make it forget the pause menu: nobody
    /// pressed Next). It opens the device screen once.
    /// </summary>
    [Fact]
    public void AskedForInThePauseMenuItGoesBackThereWhenDone()
    {
        var rig = new Rig(new FakeScreen(MenuScreens.Paused), (rig, p) =>
        {
            if (At(MenuScreens.Paused.HoldA!.Area, p)) rig.Clock.After(TimeSpan.FromMilliseconds(300), () => rig.Screen.Show(MenuScreens.DevicesInRide));
            if (At(MenuScreens.DevicesInRide.Main!.Area, p)) rig.Clock.After(TimeSpan.FromMilliseconds(300), () => rig.Screen.Show(MenuScreens.Paused));
        });
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["heart rate"], settle: TimeSpan.FromSeconds(3), automatic: false,
            clock: rig.Clock);
        rig.Menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };

        Assert.Equal("command auto setup", rig.Menus.Handle(MenuKey.HoldA));
        rig.Run(auto, TimeSpan.FromSeconds(5), until: () => rig.Watcher.State.Menu?.Screen == MenuScreens.DevicesInRide);
        Assert.Equal(MenuScreens.DevicesInRide, rig.Watcher.State.Menu?.Screen);
        Assert.Equal("command auto setup", rig.Menus.Handle(MenuKey.HoldA));   // asked once more on the device screen
        rig.Run(auto, TimeSpan.FromSeconds(10), until: () => rig.Watcher.State.Menu?.Screen == MenuScreens.Paused);
        Assert.Equal(MenuScreens.Paused, rig.Watcher.State.Menu?.Screen);
        rig.Run(auto, HalfAMinute);
        Assert.Equal(2, rig.Clicks);                       // devices, then Next: the device screen is not opened again
        Assert.True(At(MenuScreens.DevicesInRide.Main!.Area, rig.Pointer.Clicks[1]));
    }

    /// <summary>
    /// The rider leaves the device screen while a setup waits there (Next by hand): the request ends then, not 20 s
    /// later (it would open the device screen again from the pause menu, or tap a tile when the rider comes back).
    /// </summary>
    [Fact]
    public void LeavingTheDeviceScreenEndsTheRequest()
    {
        var devices = NoPowerSourceScreen().Px;
        var rig = new Rig(new FakeScreen(devices, new FakeScreen(MenuScreens.Paused).Px, devices));
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["power source"], settle: TimeSpan.FromSeconds(3), automatic: false,
            clock: rig.Clock);
        rig.Menus.CommandRequested += c => { if (c == MenuScreens.AutoSetup) auto.RunNow(); };

        Assert.Equal("command auto setup", rig.Menus.Handle(MenuKey.HoldA));
        rig.Run(auto, TimeSpan.FromSeconds(1));            // MyWhoosh may still be connecting: the blue tile waits
        rig.Screen.Next();                                 // the pause menu
        rig.Run(auto, TimeSpan.FromSeconds(5));
        rig.Screen.Next();                                 // the device screen again, by hand
        rig.Run(auto, HalfAMinute);
        Assert.Equal(0, rig.Clicks);
    }

    /// <summary>The device screen of a ride (clean-up header) without a power source: what "Forget this device?" leaves.</summary>
    static FakeScreen NoPowerSourceScreen()
    {
        var s = new FakeScreen();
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
        var rig = new Rig(NoPowerSourceScreen());
        var since = rig.Clock.UtcNow - TimeSpan.FromSeconds(connectedFor);
        int drops = 0;
        var auto = new AutoConnect(rig.Menus, rig.Watcher, () => true, ["trainer", "power source"], settle: TimeSpan.Zero, automatic: false,
            bridgeChanged: () => since, bridgeInUse: () => drops == 0, dropBridge: () => { drops++; return 1; }, clock: rig.Clock);

        rig.Run(auto, TimeSpan.FromSeconds(5), until: () => drops > 0);
        Assert.Equal(closed ? 1 : 0, drops);
        Assert.Equal(0, rig.Clicks);                       // nothing pressed for it
    }

    static void AssertNear((int X, int Y) expected, (int X, int Y) actual) =>
        Assert.True(Math.Abs(expected.X - actual.X) <= 10 && Math.Abs(expected.Y - actual.Y) <= 10, $"expected about {expected}, got {actual}");

    [Fact]
    public void TilesAreFoundInBothLayoutsOfTheDeviceScreen()
    {
        // with a power source: six tiles
        var menus = new MenuNavigator(DevicesScreen(), new FakePointer(), new FakeForeground());
        var tiles = menus.Read(MenuScreens.FindDeviceTiles);
        Assert.Equal(["trainer", "secondary power", "heart rate", "cadence", "speed / control"], tiles.Select(t => t.Name));
        Assert.Equal([TileState.Connected, TileState.Optional, TileState.Unconnected, TileState.Connected, TileState.Connected],
            tiles.Select(t => t.State));

        // without one: Power Source and Speed Sensor in the middle, Skip instead of Ride
        var s = new FakeScreen();
        s.Fill(0, 0, 1920, 1080, 0xF3F4F6);
        foreach (var p in MenuScreens.Devices.Probes) s.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        s.Fill(373, 335, 572, 300, 0x3A58D2);
        s.Fill(470, 380, 160, 100, 0xFFFFFF);  // the white bike icon: a hole, not a gap
        s.Fill(975, 335, 572, 300, 0xDDE3F9);
        menus = new MenuNavigator(s, new FakePointer(), new FakeForeground());
        tiles = menus.Read(MenuScreens.FindDeviceTiles);
        Assert.Equal(["power source", "speed sensor"], tiles.Select(t => t.Name));
        Assert.Equal([TileState.Unconnected, TileState.Optional], tiles.Select(t => t.State));
        Assert.Equal(["power source", "speed sensor", "Next"], menus.Recognize()!.Targets.Select(t => t.Name));
    }
}
