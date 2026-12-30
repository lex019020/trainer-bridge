using TrainerBridge.Core;
using TrainerBridge.Core.Menus;

namespace TrainerBridge.Tests;

public class MenuTests(Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>A navigator on a fake screen; its clock moves only when it waits (a press waiting for the last one is instant).</summary>
    static (MenuNavigator Nav, FakePointer Pointer, List<byte> Obc) Make(FakeScreen screen, string front = "MyWhoosh", Func<bool>? obcOn = null,
        FakeClock? clock = null, Action<(int X, int Y)>? onClick = null)
    {
        var pointer = new FakePointer(onClick);
        var obc = new List<byte>();
        return (new MenuNavigator(screen, pointer, new FakeForeground(front), obc.Add, obcOn, clock ?? new FakeClock()), pointer, obc);
    }

    [Fact]
    public void EveryScreenIsRecognisedFromItsProbes()
    {
        foreach (var s in MenuScreens.All)
        {
            var (nav, _, _) = Make(new FakeScreen(s));
            Assert.Equal(s.Name, nav.Recognize()?.Screen.Name);
        }
        Assert.Null(Make(new FakeScreen()).Nav.Recognize());
    }

    /// <summary>
    /// The season's event ended (2026-12-28): its chest left the row under the name, the calendar moved left with the
    /// rider's box, and the home screen was unknown. With the calendar anywhere else the rest still works.
    /// </summary>
    [Fact]
    public void TheHomeScreenIsKnownWithoutTheEventChest()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.HomeNoEvent));
        Assert.Same(MenuScreens.HomeNoEvent, nav.Recognize()?.Screen);
        nav.Handle(MenuKey.HoldZ);
        Assert.Equal((866, 224), pointer.Clicks.Single());                 // the calendar where it is now

        var other = Make(new FakeScreen(MenuScreens.HomeOtherRow));
        Assert.Same(MenuScreens.HomeOtherRow, other.Nav.Recognize()?.Screen);
        Assert.DoesNotContain(other.Nav.Recognize()!.Targets, t => t.Name == "calendar");
        other.Nav.Handle(MenuKey.HoldZ);
        Assert.Empty(other.Pointer.Clicks);
        other.Nav.Handle(MenuKey.HoldA);
        Assert.Single(other.Pointer.Clicks);                               // Workout

        Assert.All([MenuScreens.Home, MenuScreens.HomeNoEvent, MenuScreens.HomeOtherRow], s => Assert.True(MenuScreens.IsHome(s)));
        Assert.False(MenuScreens.IsHome(MenuScreens.Worlds));
        // the rider's weight is read where the box is
        Assert.Equal(RiderText.Regions(MenuScreens.Home)!.Value.Weight.X - 366, RiderText.Regions(MenuScreens.HomeNoEvent)!.Value.Weight.X);
        Assert.Null(RiderText.Regions(MenuScreens.HomeOtherRow));
    }

    [Fact]
    public void ClickPressesWaitWhileTheBridgePressesByItself()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Discard));
        using (nav.Busy("auto setup"))
            Assert.Equal("not done: the auto setup is pressing", nav.Handle(MenuKey.Activate));
        Assert.Empty(pointer.Clicks);
        Assert.Contains("clicked", nav.Handle(MenuKey.Activate));
    }

    /// <summary>
    /// 2026-12-01: after "back" on a device list the device screen of a ride showed a clean-up icon in its header (the
    /// other icons 110 px to the left); unknown, the Clicks steered there and nothing in the menu could be reached.
    /// </summary>
    [Fact]
    public void TheDeviceScreenWithTheCleanUpIconIsTheOneFromThePauseMenu()
    {
        var (nav, _, _) = Make(new FakeScreen(MenuScreens.DevicesInRideCleanUp));
        var s = nav.Recognize()!;
        Assert.Equal("devices (ride)", s.Screen.Name);
        Assert.True(MenuScreens.IsDevices(s.Screen) && MenuScreens.IsDevicesInRide(s.Screen));
        Assert.Equal(new Area(1656, 55, 50, 50), MenuScreens.ObcIcon(s.Screen).Area);   // OpenBikeControl at 1681
        Assert.Equal("Next", s.Screen.Back!.Name);
        // neither of the other two device headers matches it
        var cleanUp = new ProbeReader(new FakeScreen(MenuScreens.DevicesInRideCleanUp));
        Assert.False(MenuScreens.DevicesInRide.Probes.All(p => cleanUp.Matches(p, MenuScreens.Tolerance)));
        Assert.False(MenuScreens.Devices.Probes.All(p => cleanUp.Matches(p, MenuScreens.Tolerance)));
        // a connected tile asks "Forget this device?"
        Assert.Contains("yes / no", ScreenGraph.Find("devices (ride)", "trainer")!.To);
        Assert.Contains("yes / no", ScreenGraph.Find("devices", "secondary power")!.To);
    }

    [Fact]
    public void FoundItemsStayStillWhileMyWhooshPulsesThem()
    {
        var screen = new FakeScreen(MenuScreens.Devices);
        screen.Fill(0, 100, 1920, 850, 0xF3F4F6);
        screen.Fill(975, 335, 572, 300, 0xDDE3F9);                 // Speed Sensor, full size
        var (nav, _, _) = Make(screen);
        var first = nav.Observe()!.Targets.First(t => t.Name == "speed sensor").Area;
        screen.Fill(975, 335, 572, 300, 0xF3F4F6);
        screen.Fill(990, 348, 542, 274, 0xDDE3F9);                 // a little smaller: the same place
        Assert.Equal(first, nav.Observe()!.Targets.First(t => t.Name == "speed sensor").Area);
        screen.Fill(990, 348, 542, 274, 0xF3F4F6);
        screen.Fill(1200, 335, 572, 300, 0xDDE3F9);                // moved for real (an unknown place): the new place
        Assert.Equal(1204, nav.Observe()!.Targets.First(t => t.Name == "device 1").Area.X);
    }

    [Fact]
    public void ClosingMyWhooshFromTheSettingsTakesHoldZThenA()
    {
        foreach (var s in new[] { MenuScreens.Settings, MenuScreens.SettingsEquipment })
        {
            var (nav, pointer, _) = Make(new FakeScreen(s));
            Assert.Contains("confirm", nav.Handle(MenuKey.HoldZ));
            Assert.Empty(pointer.Clicks);                          // asks first
            Assert.Equal("close MyWhoosh", nav.Last!.Pending?.Name);
            nav.Handle(MenuKey.Right);                             // A confirms
            Assert.Equal([(1615, 51)], pointer.Clicks);            // the power icon

            (nav, pointer, _) = Make(new FakeScreen(s));
            nav.Handle(MenuKey.HoldZ);
            Assert.Contains("cancelled", nav.Handle(MenuKey.Activate)); // any other button cancels
            nav.Handle(MenuKey.Right);
            Assert.DoesNotContain((1615, 51), pointer.Clicks);
            Assert.DoesNotContain(nav.Last!.Targets, t => t.Name == "close MyWhoosh"); // not an item to press either
        }
    }

    /// <summary>A probe averages the same part of the picture on every screen: a thin line in it weighs the same.</summary>
    [Fact]
    public void AProbeSeesAsMuchOfThePictureOnABiggerScreen()
    {
        var small = new FakeScreen();
        small.Fill(490, 490, 21, 21, 0xFFFFFF);
        small.Fill(497, 490, 1, 21, 0x000000);                 // an icon's line at the 7×7 probe's left edge
        int native = new ProbeReader(small).Rgb(500, 500) & 0xFF;
        Assert.Equal(218, native);                             // one column of seven
        foreach (var (w, h) in new[] { (2560, 1440), (3840, 2160) })
            Assert.InRange(new ProbeReader(new BiggerScreen(small, w, h)).Rgb(500, 500) & 0xFF, native - 15, native + 15);
    }

    [Fact]
    public void ClosingMyWhooshFromTheProfilesTakesHoldZThenAToo()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.SelectProfile));
        Assert.Contains("press A to confirm", nav.Handle(MenuKey.HoldZ));
        Assert.Empty(pointer.Clicks);
        nav.Handle(MenuKey.Right);
        Assert.Equal((1524, 66), pointer.Clicks.Single());     // the power button
    }

    /// <summary>A workout's card in the calendar's day panel, as MyWhoosh draws it: white, a chart, Reschedule and an orange Load.</summary>
    static void DayCard(FakeScreen screen, int y, bool done = false)
    {
        screen.Fill(1292, y, 594, 410, done ? 0xF0F1F3 : 0xFFFFFF);
        screen.Fill(1317, y + 154, 543, 150, 0xE6E6E6);
        screen.Fill(1660, y + 200, 90, 63, 0xE07030);          // an orange interval as tall as Load
        screen.Fill(1307, y + 325, 262, 63, 0x9CA0AA);
        screen.Fill(1580, y + 325, 289, 63, done ? 0xDEA88E : 0xDB6B2F);
    }

    static FakeScreen DayPanel()
    {
        var screen = new FakeScreen(MenuScreens.CalendarPanel);
        screen.Fill(1257, 100, 663, 980, 0xD1E8F0);
        return screen;
    }

    [Fact]
    public void ADayWithOneWorkoutHasItsLoadAndNothingToScroll()
    {
        var screen = DayPanel();
        DayCard(screen, 122);
        var (nav, pointer, _) = Make(screen);
        Assert.Equal(["Load", "next day", "previous day"], nav.Observe()!.Targets.Select(t => t.Name));
        Assert.Equal("Load", nav.Last!.Current!.Name);         // the frame starts on the workout, not on the day arrows
        nav.Handle(MenuKey.Up);
        Assert.Contains(nav.Last!.Current!.Name, new[] { "next day", "previous day" });
        nav.Handle(MenuKey.Main);
        Assert.Equal(1724, pointer.Clicks.Single().X);
        Assert.InRange(pointer.Clicks.Single().Y, 476, 480);

        // a day done, or an empty one: no Load, no main button
        screen = DayPanel();
        DayCard(screen, 122, done: true);
        (nav, _, _) = Make(screen);
        Assert.Equal(["next day", "previous day"], nav.Observe()!.Targets.Select(t => t.Name));
        Assert.Null(nav.Last!.Screen.Main);
        (nav, _, _) = Make(DayPanel());
        Assert.Null(nav.Observe()!.Screen.Main);
    }

    [Fact]
    public void ADayWithTwoWorkoutsLoadsTheFramedOne()
    {
        var screen = DayPanel();
        DayCard(screen, 122);
        DayCard(screen, 555);
        var (nav, pointer, _) = Make(screen);
        Assert.Equal("calendar day", nav.Observe()?.Screen.Name);   // the second card covers the panel's middle
        Assert.Equal(["Load", "Load 2", "next day", "previous day", "scroll down", "scroll up"], nav.Last!.Targets.Select(t => t.Name));
        nav.Handle(MenuKey.Down);
        Assert.Equal("Load 2", nav.Last!.Current!.Name);
        Assert.Equal("Load 2", nav.Last!.Screen.Main!.Name);          // the Y hint follows the frame
        Assert.Contains("again", nav.Handle(MenuKey.Activate));       // "+" asks for a second press
        Assert.Empty(pointer.Clicks);
        nav.Handle(MenuKey.Main);                                     // hold Y: the framed one at once
        Assert.Equal(1724, pointer.Clicks.Single().X);
        Assert.InRange(pointer.Clicks.Single().Y, 909, 913);
        foreach (var via in nav.Last!.Targets.Select(t => t.Name))
            Assert.NotNull(ScreenGraph.Find("calendar day", via));

        // the first one done: the second is the only Load
        screen = DayPanel();
        DayCard(screen, 122, done: true);
        DayCard(screen, 555);
        (nav, pointer, _) = Make(screen);
        nav.Observe();
        nav.Handle(MenuKey.Main);
        Assert.Equal(1724, pointer.Clicks.Single().X);
        Assert.InRange(pointer.Clicks.Single().Y, 909, 913);
    }

    [Fact]
    public void TheDaysListScrollsPastItsLastCard()
    {
        var screen = DayPanel();
        DayCard(screen, 122);
        DayCard(screen, 555);
        DayCard(screen, 988);                                         // cut off by the bottom edge
        var (nav, pointer, _) = Make(screen);
        nav.Observe();
        nav.Handle(MenuKey.Down);
        Assert.Contains("wheel -6", nav.Handle(MenuKey.Down));
        Assert.Equal("Load 2", nav.Last!.Current!.Name);              // the frame stays at the edge of the list
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void TheScreenGraphKnowsEveryScreen()
    {
        var names = MenuScreens.All.Select(s => s.Name).ToHashSet();
        foreach (var e in ScreenGraph.Edges)
        {
            Assert.Contains(e.From, names);
            foreach (var to in e.To) Assert.True(to == ScreenGraph.Closed || names.Contains(to), $"{e.From} -> {to}: no such screen");
        }
        // (the loading splash has nothing to press: it leaves by itself, and the graph expects it where it shows)
        foreach (var s in MenuScreens.All.Where(s => (s.IsMenu || s == MenuScreens.Ride) && !MenuScreens.IsLoading(s)))
            Assert.True(ScreenGraph.Edges.Any(e => e.From == s.Name), $"{s.Name}: no way out in the graph");
        Assert.Contains("loading", ScreenGraph.Find("routes", "Ride")!.To);
        Assert.Contains("loading", ScreenGraph.Find("ride summary", "Upload")!.To);
        Assert.Contains("loading (logo)", ScreenGraph.Find("devices", "Next")!.To);
        Assert.Contains("loading (map)", ScreenGraph.Find("routes", "Ride")!.To);
        // every item, back, main and held button of every screen says in the graph where it leads
        var missing = new List<string>();
        foreach (var s in MenuScreens.All.Where(s => s.IsMenu))
        {
            var items = s.Targets.Concat(new[] { s.Back, s.Main, s.HoldZ, s.HoldA, s.HoldB }.OfType<MenuTarget>());
            foreach (var t in items.DistinctBy(t => t.Name))
                if (ScreenGraph.Find(s.Name, t.Name) is null) missing.Add($"{s.Name}: {t.Name}");
        }
        Assert.True(missing.Count == 0, "not in the screen graph: " + string.Join("; ", missing));
        Assert.Equal(["worlds"], ScreenGraph.Find("home", "Free Ride")!.To);
        Assert.Equal(["workout"], ScreenGraph.Find("workout list", "card 3")!.To);
        Assert.Equal(["workout list"], ScreenGraph.Find("workout categories", "Endurance")!.To);
        Assert.Equal(["workouts"], ScreenGraph.Find("workout categories", "back")!.To);
    }

    /// <summary>
    /// The question (yes / no) is asked on several screens: No goes back to each of them, and the garage's Yes claims
    /// the item (where it leads was missing: a press there logged an "unexpected" screen with a screenshot).
    /// </summary>
    [Fact]
    public void AQuestionLeadsBackWhereItWasAsked()
    {
        var no = ScreenGraph.Find(MenuScreens.Discard.Name, "No")!;
        foreach (var asked in ScreenGraph.Edges.Where(e => e.To.Contains(MenuScreens.Discard.Name) && e.From != MenuScreens.Discard.Name))
            Assert.True(no.To.Contains(asked.From), $"No on the question asked on {asked.From} leads nowhere in the graph");
        var yes = ScreenGraph.Find(MenuScreens.Discard.Name, "Yes")!;
        Assert.Contains("item claimed", yes.To);
        Assert.Contains("garage", yes.To);
    }

    /// <summary>
    /// The switch of the mode a workout starts in shows where a workout starts from: its own screen, a calendar day with
    /// one, and the world and route choice after their Load (2026-12-05: calendar day, Load, worlds, routes, Ride), not
    /// after Free Ride.
    /// </summary>
    [Fact]
    public void AWorkoutIsAheadOnItsScreensAndOnTheWorldAndRouteAfterItsLoad()
    {
        static MenuState On(MenuScreen s) => new(s, s.Targets, 0, null, 1, 1);
        static List<ScreenVisit> Seen(params string[] screens) =>
            [.. screens.Select((s, i) => new ScreenVisit(s, DateTime.UnixEpoch.AddSeconds(i), null))];

        Assert.True(ScreenGraph.WorkoutAhead(On(MenuScreens.WorkoutDetail), Seen("workout list", "workout")));
        Assert.True(ScreenGraph.WorkoutAhead(On(MenuScreens.CalendarPanel), Seen("calendar", "calendar day")));
        // a day without a workout (no Load) starts nothing
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.CalendarPanel with { Main = null }), Seen("calendar", "calendar day")));

        // the calendar's way, as ridden: loadings, unknown frames and MyWhoosh behind another window in between
        var calendar = Seen("home", "calendar", "calendar day", MenuNavigator.Unknown, "worlds");
        Assert.True(ScreenGraph.WorkoutAhead(On(MenuScreens.Worlds), calendar));
        calendar.AddRange(Seen("routes", MenuNavigator.Away, "routes", "worlds", "loading", "routes"));
        Assert.True(ScreenGraph.WorkoutAhead(On(MenuScreens.Routes), calendar));
        Assert.True(ScreenGraph.WorkoutAhead(On(MenuScreens.Routes), Seen("workout", "loading (logo)", "worlds", "routes")));

        // Free Ride from home: no workout; nor back on home, nor once the ride is on
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.Worlds), Seen("calendar day", "home", "worlds")));
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.Routes), Seen("home", "worlds", "routes")));
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.Home), Seen("calendar day", "worlds", "home")));
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.Ride), Seen("calendar day", "worlds", "routes", "ride")));
        Assert.False(ScreenGraph.WorkoutAhead(null, Seen("workout")));
        Assert.False(ScreenGraph.WorkoutAhead(On(MenuScreens.Worlds), Seen("worlds")));
    }

    [Fact]
    public void GarageItemsShowOnPlusOnlyAndTheScrollStripsAreNoStop()
    {
        var garage = new FakeScreen(MenuScreens.Garage);
        foreach (int y in new[] { 260, 450, 640 })                     // three rows of owned (white) cards, two columns
        {
            garage.Fill(37, y, 258, 170, 0xFFFFFF);
            garage.Fill(309, y, 256, 170, 0xFFFFFF);
        }
        garage.Fill(640, 845, 360, 30, 0xF0C832);                     // the yellow Equip in the description
        var (nav, pointer, _) = Make(garage);
        var s = nav.Recognize()!;
        Assert.Contains(s.Targets, t => t.Name == "Equip");
        Assert.DoesNotContain(s.Targets, t => t.Name == "Unlock");

        // down from item 1 (left column): item 3, only framed; "+" shows it, and on the way right to Equip the right
        // column's card is passed without taking the choice
        nav.Handle(MenuKey.Down);
        Assert.Equal("item 3", nav.Last!.Current!.Name);
        Assert.Empty(pointer.Clicks);
        nav.Handle(MenuKey.Activate);
        Assert.Single(pointer.Clicks);
        nav.Handle(MenuKey.Right);
        Assert.Equal("item 4", nav.Last!.Current!.Name);
        Assert.Single(pointer.Clicks);

        // from the parts along the bottom up: the card above, not the scroll strip right above them
        nav.Handle(MenuKey.Down);                                     // item 6 (the right column)
        nav.Handle(MenuKey.Down);                                     // the bottom card: on down the list scrolls
        Assert.Equal("item 6", nav.Last!.Current!.Name);
        Assert.Single(pointer.Clicks);                                // the card that scrolls in is not clicked either
        int parts = s.Targets.ToList().FindIndex(t => t.Name == "Frame");
        var fromParts = (s with { Index = parts }).Neighbor(MenuKey.Up)!;
        Assert.False(fromParts.IsScroll, fromParts.Name);
        Assert.StartsWith("item ", fromParts.Name);
        Assert.True((s with { Index = 0 }).Scrolls(MenuKey.Up));     // up from the top card scrolls the list
        Assert.Null((s with { Index = 0 }).Neighbor(MenuKey.Up) is { IsScroll: true } strip ? strip : null);
    }

    [Fact]
    public void APressThatLeadsSomewhereUnexpectedIsLoggedWithAScreenshot()
    {
        var screen = new FakeScreen(MenuScreens.Home);
        var (nav, _, _) = Make(screen);
        var shots = new List<string>();
        nav.Snapshot = shots.Add;
        nav.Observe();
        nav.Handle(MenuKey.Main);                        // Free Ride: worlds expected
        Assert.Contains("worlds", nav.Expecting);
        screen.Show(MenuScreens.Garage);
        nav.Observe();                                   // the garage instead
        // the screenshot is taken on the thread pool: on a busy CI runner 2 s were not always enough (2026-12-04)
        Assert.True(SpinWait.SpinUntil(() => shots.Count > 0, 10_000), "no screenshot within 10 s");
        Assert.Equal(["unexpected"], shots);
        Assert.Null(nav.Expecting);
        Assert.Equal(["home", "garage"], nav.History.Select(v => v.Screen));
    }

    /// <summary>Only the looks that count (the watcher's, a press's) are remembered; Recognize is for the control port and tools.</summary>
    [Fact]
    public void RecognizeRemembersNothing()
    {
        var (nav, _, _) = Make(new FakeScreen(MenuScreens.Home));
        Assert.Equal("home", nav.Recognize()?.Screen.Name);
        Assert.Empty(nav.History);
        Assert.Null(nav.Last);
        nav.Observe();
        Assert.Equal(["home"], nav.History.Select(v => v.Screen));
        Assert.Equal("home", nav.Last?.Screen.Name);
    }

    /// <summary>
    /// A toast or a fade hides the screen a moment (it is unknown for a frame or two): the screen is not entered anew
    /// when it shows again, the frame stays. Unknown for longer, it was left: the frame starts on the first item.
    /// </summary>
    [Fact]
    public void AShortUnknownScreenKeepsTheFrame()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen(MenuScreens.Home);
        var (nav, _, _) = Make(screen, clock: clock);
        nav.Observe();
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Next);
        Assert.Equal("calendar", nav.Last!.Current!.Name);
        screen.Show(null);
        nav.Observe();
        clock.Advance(TimeSpan.FromMilliseconds(300));
        screen.Show(MenuScreens.Home);
        Assert.Equal("calendar", nav.Observe()!.Current!.Name);
        screen.Show(null);
        nav.Observe();
        clock.Advance(MenuTiming.UnknownBlip);
        screen.Show(MenuScreens.Home);
        Assert.Equal("Free Ride", nav.Observe()!.Current!.Name);
        Assert.Equal(["home", "unknown", "home", "unknown", "home"], nav.History.Select(v => v.Screen));
    }

    /// <summary>Settings' Cancel (like a dialog's No or Okay) goes back where they were opened: the frame is still there.</summary>
    [Fact]
    public void ABackLikeExitKeepsTheFrameWhereItWas()
    {
        var screen = new FakeScreen(MenuScreens.Home);
        var (nav, _, _) = Make(screen);
        nav.Observe();
        for (int i = 0; i < 20 && nav.Last!.Current!.Name != "settings"; i++) nav.Handle(MenuKey.Next);
        Assert.Contains("clicked settings", nav.Handle(MenuKey.Activate));
        screen.Show(MenuScreens.Settings);
        nav.Observe();
        for (int i = 0; i < 20 && nav.Last!.Current!.Name != "Cancel"; i++) nav.Handle(MenuKey.Next);
        Assert.Contains("clicked Cancel", nav.Handle(MenuKey.Activate));
        screen.Show(MenuScreens.Home);
        Assert.Equal("settings", nav.Observe()!.Current!.Name);
        Assert.Equal(["home", "settings", "home"], nav.History.Select(v => v.Screen));
        Assert.Equal("Cancel", nav.History[^1].Via);
    }

    /// <summary>
    /// 2026-12-01 kind of wrong pairing: the auto setup pairs the second device of the list; the rider's "+" right
    /// after it (the frame still on the first device, MyWhoosh still showing the list) waits until MyWhoosh has gone
    /// back to the device screen and presses there, not the first device's Pair.
    /// </summary>
    [Fact]
    public void APressRightAfterTheBridgesOwnWaitsUntilThatOneShows()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen(MenuScreens.AvailableDevices);
        screen.Fill(1332, 300, 262, 70, 0x3B4252);      // two found devices: their Pair pills
        screen.Fill(1332, 420, 262, 70, 0x3B4252);
        // MyWhoosh pairs and goes back to the device screen 300 ms after the click on Pair 2
        var (nav, pointer, _) = Make(screen, clock: clock, onClick: _ => clock.After(TimeSpan.FromMilliseconds(300), () => screen.Show(MenuScreens.Devices)));
        var list = nav.Observe()!;
        Assert.Equal(["Pair 1", "Pair 2"], list.Targets.Select(t => t.Name));
        Assert.Equal("Pair 1", list.Current!.Name);
        var pair1 = list.OnScreen(list.Targets[0]);
        var pair2 = list.Targets[1];
        var asked = clock.UtcNow;
        using (nav.Busy("auto setup")) Assert.True(nav.ClickAt(pair2));
        nav.Handle(MenuKey.Activate);
        Assert.Equal(2, pointer.Clicks.Count);
        Assert.NotEqual((pair1.Cx, pair1.Cy), pointer.Clicks[1]);
        Assert.True(clock.UtcNow - asked >= TimeSpan.FromMilliseconds(300), "the press did not wait for the device screen");
        Assert.Equal(["available devices", "devices"], nav.History.Select(v => v.Screen));
    }

    /// <summary>A press that may stay on its screen (a scroll, a tab) holds the next one only a moment.</summary>
    [Fact]
    public void APressThatStaysOnItsScreenHoldsTheNextOneAMoment()
    {
        var clock = new FakeClock();
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Settings), clock: clock);
        var start = clock.UtcNow;
        nav.Handle(MenuKey.Activate);                    // the General tab: the settings stay
        nav.Handle(MenuKey.Next);
        Assert.InRange(clock.UtcNow - start, MenuTiming.PressSettle, MenuTiming.PressCap - TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, pointer.Clicks.Count);           // (a tab is clicked twice)
    }

    /// <summary>A press that seems lost is pressed again as a press of its own: the next press looks at the screen anew.</summary>
    [Fact]
    public void ALostPressIsPressedAgainAndTheNextPressLooksAgain()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen(MenuScreens.Home);
        var (nav, pointer, obc) = Make(screen, clock: clock);
        int clicked = 0;
        nav.Clicked += () => clicked++;
        nav.Observe();
        nav.Handle(MenuKey.Activate);                    // Free Ride; MyWhoosh drops the click
        clock.Advance(TimeSpan.FromSeconds(3));
        nav.Observe();                                   // still home: pressed again
        Assert.Equal(2, pointer.Clicks.Count);
        Assert.Equal(pointer.Clicks[0], pointer.Clicks[1]);
        Assert.Equal(2, clicked);
        screen.Show(MenuScreens.Worlds);                 // this time it went through
        Assert.Contains("clicked back", nav.Handle(MenuKey.Back));
        Assert.Equal((60, 60), pointer.Clicks[^1]);
    }

    /// <summary>The look a press takes finds the last press lost: that one is pressed again and shows before this one acts.</summary>
    [Fact]
    public void APressWhoseLookFindsTheLastOneLostWaitsForItToo()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen(MenuScreens.Home);
        int clicks = 0;
        var (nav, pointer, _) = Make(screen, clock: clock, onClick: _ => { if (++clicks == 2) screen.Show(MenuScreens.Worlds); });
        nav.Observe();
        nav.Handle(MenuKey.Activate);                    // Free Ride; MyWhoosh drops the click
        clock.Advance(TimeSpan.FromSeconds(3));          // (no look of the watcher meanwhile)
        Assert.Contains("clicked back", nav.Handle(MenuKey.Back)); // Free Ride again, then back on the worlds it opened
        Assert.Equal(3, pointer.Clicks.Count);
    }

    [Fact]
    public void EveryMenuScreenHasAPlaceForTheLegend()
    {
        foreach (var s in MenuScreens.All.Where(s => s.IsMenu && !MenuScreens.IsLoading(s)))   // loading: nothing to explain
        {
            Assert.True(s.Legend is not null, $"{s.Name}: no legend place");
            Assert.InRange(s.Legend!.X, 0, MenuScreens.Width);
            Assert.InRange(s.Legend.Y, 0, MenuScreens.Height);
        }
    }

    [Fact]
    public void PlusAndBWalkThroughTheItemsAndAPressesTheSelectedOne()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Home));
        Assert.Equal("Free Ride", nav.Recognize()!.Current!.Name);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Next);
        Assert.Equal("calendar", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Prev);
        Assert.Equal("Workout", nav.Last!.Current!.Name);
        Assert.Empty(pointer.Clicks);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((851, 439), pointer.Clicks.Single());
        // Y: the main button (Free Ride), Z: nothing on the home screen
        Assert.Contains("clicked Free Ride", nav.Handle(MenuKey.Main));
        Assert.Equal("no back here", nav.Handle(MenuKey.Back));
        Assert.Equal(2, pointer.Clicks.Count);
    }

    [Fact]
    public void ArrowButtonsMoveTheFrameToTheNearestItemThatWay()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Home));
        Assert.Equal("Free Ride", nav.Observe()!.Current!.Name);
        Assert.Equal("Garage", nav.Last!.Neighbor(MenuKey.Right)?.Name); // MyBunch is left out
        Assert.Null(nav.Last!.Neighbor(MenuKey.Left));
        nav.Handle(MenuKey.Up);
        Assert.Equal("Events", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Right);
        Assert.Equal("Workout", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Down);              // Training Plans / Arcade are left out (not supported): Garage, within 45°
        Assert.Equal("Garage", nav.Last!.Current!.Name);
        Assert.Contains("nothing down", nav.Handle(MenuKey.Down));
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void ClosingMyWhooshNeedsASecondPress()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.SelectProfile));
        nav.Recognize();
        nav.Handle(MenuKey.Prev); // from the first item back to the last one: close MyWhoosh
        Assert.Equal("close MyWhoosh", nav.Last!.Current!.Name);
        Assert.Contains("again", nav.Handle(MenuKey.Activate));
        Assert.Empty(pointer.Clicks);
        Assert.Equal("close MyWhoosh", nav.Last!.Pending?.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1524, 66), pointer.Clicks.Single());
        // another button in between cancels the waiting press
        nav.Handle(MenuKey.Activate);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Activate);
        Assert.Single(pointer.Clicks);
    }

    [Fact]
    public void ProfileCardsAreFoundWhereverTheyAre()
    {
        // two profiles and the "+" card, centred as a group (the places are made up: only one profile was seen)
        var screen = new FakeScreen(MenuScreens.SelectProfile);
        screen.Fill(423, 592, 250, 40, 0x3C5CD7);       // Level bars
        screen.Fill(600, 600, 40, 20, 0xFFFFFF);        // "13" on the first bar
        screen.Fill(835, 592, 250, 40, 0x3C5CD7);
        screen.Fill(1250, 466, 84, 84, 0x3B4350);       // the "+" circle
        var (nav, pointer, _) = Make(screen);
        var s = nav.Recognize()!;
        Assert.Equal(["profile 1", "profile 2", "add profile", "close MyWhoosh"], s.Targets.Select(t => t.Name));
        Assert.Equal(547, s.Targets[0].Area.Cx);
        nav.Handle(MenuKey.Main);                       // Y enters the first profile, where it was found
        Assert.Equal((547, 498), pointer.Clicks.Single());
        nav.Handle(MenuKey.Right);
        nav.Handle(MenuKey.Right);
        Assert.Equal("add profile", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1291, 498), pointer.Clicks[^1]);
        // Y held with the frame on a profile: that profile, not the first (2026-12-01)
        nav.Handle(MenuKey.Left);
        Assert.Equal("profile 2", nav.Last!.Current!.Name);
        Assert.Equal("profile 2", nav.Last!.Screen.Main!.Name);   // the Y hint follows the frame at once
        Assert.Contains("clicked profile 2", nav.Handle(MenuKey.Main));
        // nothing found: the one-profile layout
        var (plain, _, _) = Make(new FakeScreen(MenuScreens.SelectProfile));
        Assert.Equal(763, plain.Recognize()!.Targets.First(t => t.Name == "profile 1").Area.Cx);
    }

    [Fact]
    public void TheRideHudMeansTheRidingView()
    {
        // the world behind the HUD looked like a milestone (its probes matched): the Menu button says it is the ride
        var screen = new FakeScreen(MenuScreens.Milestone);
        foreach (var p in MenuScreens.Ride.Probes) screen.Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        var (nav, pointer, _) = Make(screen);
        Assert.Equal("ride", nav.Recognize()?.Screen.Name);
        nav.Handle(MenuKey.Back);
        Assert.Empty(pointer.Clicks);                   // not Claim Rewards in the middle of the ride
    }

    [Fact]
    public void SettingsOpenFromThePauseMenu()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Paused));
        Assert.Equal("Resume Ride", nav.Recognize()!.Current!.Name);
        nav.Handle(MenuKey.Up);
        Assert.Equal("devices", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Right);
        Assert.Equal("settings", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1732, 180), pointer.Clicks.Single());
        Assert.Contains(ScreenGraph.Edges, e => e.Matches("paused", "settings") && e.To.Contains("settings: equipment"));
        Assert.Contains(ScreenGraph.Edges, e => e.Matches("settings: equipment", "Save") && e.To.Contains("paused"));
    }

    [Fact]
    public void LoginFieldsAreOnlyClicked()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Login));
        var s = nav.Recognize()!;
        Assert.Equal("Email", s.Current!.Name);
        nav.Handle(MenuKey.Down);
        Assert.Equal("Password", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Right);
        Assert.Equal("show password", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Left);
        nav.Handle(MenuKey.Down);
        Assert.Equal("Remember Me", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Down);
        Assert.Equal("Login", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((551, 598), pointer.Clicks.Single());
        Assert.Contains(ScreenGraph.Edges, e => e.Matches("select profile", "add profile") && e.To.Contains("login"));
    }

    [Fact]
    public void ScreensWithMyWhooshFocusUseOpenBikeControlButtons()
    {
        var (nav, pointer, obc) = Make(new FakeScreen(MenuScreens.Worlds));
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Activate);
        Assert.Equal(new byte[] { 0x13, 0x12, 0x14 }, obc);
        nav.Handle(MenuKey.Back);
        Assert.Equal((60, 60), pointer.Clicks.Single());
    }

    /// <summary>A held Z, A or B on the worlds or routes does only that screen's hold: neither "select" nor Ride.</summary>
    [Fact]
    public void HeldButtonsOnMyWhooshFocusScreensDoNotSelect()
    {
        foreach (var s in new[] { MenuScreens.Worlds, MenuScreens.Routes })
            foreach (var key in new[] { MenuKey.HoldZ, MenuKey.HoldA, MenuKey.HoldB })
            {
                var (nav, pointer, obc) = Make(new FakeScreen(s));
                Assert.Equal("nothing on that hold here", nav.Handle(key));
                Assert.Empty(obc);
                Assert.Empty(pointer.Clicks);
            }
    }

    /// <summary>
    /// The engine fires a hold a while after the press: when another screen shows by then (Free Ride pressed just
    /// before), the hold offered on the home screen is not done on the worlds.
    /// </summary>
    [Fact]
    public void AHoldIsDoneOnlyOnTheScreenItWasOfferedOn()
    {
        var screen = new FakeScreen(MenuScreens.Worlds);
        var (nav, pointer, obc) = Make(screen);
        Assert.StartsWith("not done: held on home", nav.Handle(MenuKey.HoldB, heldOn: MenuScreens.Home));
        Assert.Empty(obc);
        Assert.Empty(pointer.Clicks);
        screen.Show(MenuScreens.Home);
        (nav, pointer, _) = Make(screen);
        Assert.Contains("clicked settings", nav.Handle(MenuKey.HoldB, heldOn: MenuScreens.Home));
    }

    /// <summary>"select" through OpenBikeControl is a press like a click: the watcher looks often, the next press looks again.</summary>
    [Fact]
    public void SelectWithMyWhooshFocusIsAPress()
    {
        var screen = new FakeScreen(MenuScreens.Worlds);
        var (nav, pointer, obc) = Make(screen);
        int clicked = 0;
        nav.Clicked += () => clicked++;
        nav.Handle(MenuKey.Activate);
        Assert.Equal(new byte[] { 0x14 }, obc);
        Assert.Equal(1, clicked);
        Assert.Contains("routes", nav.Expecting);
        screen.Show(MenuScreens.Routes);                 // MyWhoosh opened the world
        Assert.Contains("clicked Ride", nav.Handle(MenuKey.Main));
        Assert.Equal((1710, 1025), pointer.Clicks.Single());
        Assert.Single(obc);                              // not "select" again on the worlds it no longer shows
    }

    [Fact]
    public void NothingIsClickedWhenMyWhooshIsNotInFront()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Paused), front: "explorer");
        Assert.Contains("explorer is in front", nav.Handle(MenuKey.Main));
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void TheRideViewIsNotAMenuButLongYOpensThePauseMenu()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Ride));
        Assert.Equal("not in a menu", nav.Handle(MenuKey.Next));
        Assert.True(nav.OpenRideMenu());
        Assert.Equal((92, 1030), pointer.Clicks.Single());
        Assert.False(Make(new FakeScreen(MenuScreens.Home)).Nav.OpenRideMenu());
    }

    /// <summary>The device tiles as found on a real screen: the two rows overlap a few pixels at their edges.</summary>
    [Fact]
    public void TheFrameMovesToTheTileMostInLine()
    {
        MenuTarget T(string n, int x, int y, int w, int h) => new(n, new Area(x, y, w, h));
        MenuTarget[] tiles =
        [
            T("trainer", 406, 244, 570, 300), T("secondary power", 1006, 244, 516, 300),
            T("heart rate", 214, 556, 372, 252), T("cadence", 592, 556, 372, 258),
            T("speed / control", 970, 556, 372, 258), T("steering", 1348, 556, 372, 252), T("Next", 1585, 970, 282, 80),
        ];
        string Go(string from, MenuKey k) =>
            new MenuState(MenuScreens.Devices, tiles, Array.FindIndex(tiles, t => t.Name == from), null, 1, 1).Neighbor(k)?.Name ?? "-";
        Assert.Equal("secondary power", Go("trainer", MenuKey.Right));
        Assert.Equal("secondary power", Go("speed / control", MenuKey.Up));   // right above it, not the trainer it touches
        Assert.Equal("speed / control", Go("secondary power", MenuKey.Down));
        Assert.Equal("cadence", Go("trainer", MenuKey.Down));
        Assert.Equal("trainer", Go("cadence", MenuKey.Up));
    }

    [Fact]
    public void CalendarItemsAreThePlannedWorkoutCards()
    {
        var screen = new FakeScreen(MenuScreens.Calendar);
        foreach (var (x, y, icon) in new[] { (513, 344, 0x3B465A), (1419, 549, 0x3B465A), (60, 755, 0x3A5DDA) }) // Wednesday of the first full row, Sunday of the next, today (blue icon)
        {
            screen.Fill(x + 19, y + 63, 178, 113, 0xFFFFFF);
            screen.Fill(x + 30, y + 84, 26, 26, icon);
        }
        screen.Fill(287 + 19, 755 + 63, 178, 113, 0xFFFFFF);
        screen.Fill(287 + 30, 755 + 84, 26, 26, 0x78AF68);   // a ride done (green icon): not a card
        screen.Fill(60 + 30, 960 + 60, 300, 100, 0x2A2A30); // something dark that is not a card
        var (nav, pointer, _) = Make(screen);
        var s = nav.Recognize()!;
        Assert.Equal(3 + 2, s.Targets.Count); // three cards, then the month arrows
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1419 + 19 + 89, 549 + 63 + 56), pointer.Clicks.Single());
    }

    [Fact]
    public void TheWorkoutGridScrollsWithOpenBikeControlButtons()
    {
        var screen = new FakeScreen(MenuScreens.WorkoutList);
        foreach (int x in new[] { 69, 605, 1137 }) screen.Fill(x, 305, 500, 310, 0xFFFFFF); // three cards in the first row
        var (nav, pointer, obc) = Make(screen);
        var s = nav.Recognize()!;
        Assert.Equal(["card 1", "card 2", "card 3", "scroll >", "< scroll"], s.Targets.Select(t => t.Name));
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Prev);              // from card 1 back over "< scroll" to "scroll >"
        Assert.Equal("scroll >", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal(new byte[] { 0x13, 0x13, 0x13 }, obc);
        Assert.Empty(pointer.Clicks);
        // after scrolling more cards show: the frame stays on "scroll >" (to press it again)
        screen.Fill(1600, 305, 250, 310, 0xFFFFFF);
        Assert.Equal("scroll >", nav.Recognize()!.Current!.Name);

        // OpenBikeControl not turned on in MyWhoosh: the mouse wheel instead
        bool on = true;
        (nav, pointer, obc) = Make(screen, obcOn: () => on);
        on = false;
        nav.Recognize();
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Activate);
        Assert.Empty(obc);
        Assert.Equal(["wheel 960,460 -3"], pointer.Other);
    }

    [Fact]
    public void PressingOnPastTheLastCardScrollsAndTheFrameStaysThere()
    {
        var screen = new FakeScreen(MenuScreens.WorkoutList);
        foreach (int x in new[] { 69, 605, 1137 }) screen.Fill(x, 305, 500, 310, 0xFFFFFF); // three cards in the first row
        var (nav, pointer, obc) = Make(screen);
        nav.Recognize();
        nav.Handle(MenuKey.Right);
        nav.Handle(MenuKey.Right);
        Assert.Equal("card 3", nav.Last!.Current!.Name);
        Assert.Contains("frame stays on card 3", nav.Handle(MenuKey.Right));   // the last card: A scrolls on
        Assert.Equal(new byte[] { 0x13, 0x13, 0x13 }, obc);
        screen.Fill(1137, 400, 500, 100, 0xF0A000);                           // MyWhoosh scrolled: other cards
        nav.Handle(MenuKey.Right);                                            // and again
        Assert.Equal(6, obc.Count);
        Assert.Contains("at its end", nav.Handle(MenuKey.Right));             // nothing moved: the end of the list
        Assert.Equal(6, obc.Count);
        Assert.Equal("card 3", nav.Recognize()!.Current!.Name);
        nav.Handle(MenuKey.Left);
        Assert.Equal("card 2", nav.Last!.Current!.Name);                      // inside the list the frame moves as before
        nav.Handle(MenuKey.Left);
        Assert.Contains("frame stays on card 1", nav.Handle(MenuKey.Left));   // the first card: Z scrolls back (a new direction)
        Assert.Equal(0x12, obc[^1]);
        Assert.Empty(pointer.Clicks);

        // a vertical list scrolls with the wheel: a world's routes without OpenBikeControl
        var routes = new FakeScreen(MenuScreens.Routes);
        routes.Fill(79, 215, 590, 865, 0x3A5AD4);
        routes.Fill(79, 231, 590, 255, 0x806040);
        routes.Fill(79, 501, 590, 281, 0x608040);
        (nav, pointer, _) = Make(routes, obcOn: () => false);
        nav.Recognize();
        nav.Handle(MenuKey.Down);
        Assert.Equal("route 2", nav.Last!.Current!.Name);
        Assert.Contains("frame stays on route 2", nav.Handle(MenuKey.Down));
        Assert.Equal(["wheel 374,630 -4"], pointer.Other);
        nav.Handle(MenuKey.Up);
        Assert.Contains("frame stays on route 1", nav.Handle(MenuKey.Up));
        Assert.Equal("wheel 374,630 4", pointer.Other[^1]);

        // the event list: at its top, a second press up goes on past the scroll strip to the tabs above
        var events = new FakeScreen(MenuScreens.Events);
        (nav, pointer, _) = Make(events);
        var tabs = nav.Recognize()!.Targets;
        if (tabs.Any(x => x.Name == "scroll up") && tabs.Any(x => x.Name.StartsWith("event ")))
        {
            Assert.Contains("frame stays on", nav.Handle(MenuKey.Up));
            Assert.StartsWith("-> ", nav.Handle(MenuKey.Up));
        }
    }

    /// <summary>
    /// A quick second press at the edge of a list: it waits until the first scroll had time to show before it tells
    /// whether the list moved (it took a list still on its way for one at its end and went on past the scroll strip).
    /// </summary>
    [Fact]
    public void AQuickSecondScrollWaitsForTheFirstToShow()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen(MenuScreens.WorkoutList);
        foreach (int x in new[] { 69, 605, 1137 }) screen.Fill(x, 305, 500, 310, 0xFFFFFF);
        var (nav, _, obc) = Make(screen, clock: clock);
        nav.Handle(MenuKey.Right);
        nav.Handle(MenuKey.Right);
        Assert.Contains("frame stays on card 3", nav.Handle(MenuKey.Right));  // the last card: A scrolls
        // MyWhoosh moves the list a moment after the scroll
        clock.After(TimeSpan.FromMilliseconds(300), () => screen.Fill(1137, 400, 500, 100, 0xF0A000));
        Assert.Contains("frame stays on card 3", nav.Handle(MenuKey.Right));  // pressed at once: the list moved, scroll on
        Assert.Equal(6, obc.Count);
    }

    /// <summary>An arrow that scrolled the list pressed into MyWhoosh: the next press looks at the screen again.</summary>
    [Fact]
    public void AnArrowThatScrolledLooksAgainBeforeTheNextPress()
    {
        var screen = new FakeScreen(MenuScreens.WorkoutList);
        foreach (int x in new[] { 69, 605, 1137 }) screen.Fill(x, 305, 500, 310, 0xFFFFFF);
        var (nav, _, obc) = Make(screen);
        nav.Handle(MenuKey.Right);
        nav.Handle(MenuKey.Right);
        Assert.Contains("frame stays on card 3", nav.Handle(MenuKey.Right));  // the last card: A scrolls
        Assert.Equal(3, obc.Count);
        screen.Fill(1660, 305, 230, 310, 0xFFFFFF);                          // a fourth card came into view
        Assert.Equal("-> card 4", nav.Handle(MenuKey.Right));                // not the old look: no second scroll
        Assert.Equal(3, obc.Count);
    }

    [Fact]
    public void WithoutOpenBikeControlTheWorldsAndRoutesAreClicked()
    {
        // MyWhoosh moves its own focus there with OpenBikeControl buttons; it has not turned the remote on (devices
        // set up by hand): the bridge frames the cards and clicks them
        bool on = false;
        var worlds = new FakeScreen(MenuScreens.Worlds);
        foreach (var (x, w) in new[] { (99, 398), (512, 387), (919, 386), (1327, 386), (1733, 187) }) worlds.Fill(x, 686, w, 114, 0xFFFFFF);
        var (nav, pointer, obc) = Make(worlds, obcOn: () => on);
        var s = nav.Recognize()!;
        Assert.Null(s.Screen.Obc);
        Assert.Equal(["world 1", "world 2", "world 3", "world 4", "scroll >", "< scroll"], s.Targets.Select(t => t.Name)); // the cut 5th card: too little of it
        nav.Handle(MenuKey.Right);
        Assert.Equal("world 2", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((512 + 387 / 2, 500), pointer.Clicks.Single());
        Assert.Empty(obc);
        Assert.Equal("routes", nav.Expecting?.Split(' ')[0]);

        var routes = new FakeScreen(MenuScreens.Routes);
        routes.Fill(79, 215, 590, 865, 0x3A5AD4);               // the list's blue
        routes.Fill(79, 231, 590, 255, 0x806040);               // two route cards
        routes.Fill(50, 501, 647, 281, 0x608040);
        (nav, pointer, obc) = Make(routes, obcOn: () => on);
        s = nav.Recognize()!;
        Assert.Equal(["route 1", "route 2", "scroll down", "scroll up"], s.Targets.Select(t => t.Name));
        nav.Handle(MenuKey.Down);
        nav.Handle(MenuKey.Activate);                           // selects the route (its map shows)
        Assert.Equal((79 + 295, 501 + 140), pointer.Clicks.Single());
        nav.Handle(MenuKey.Main);                               // hold Y: Ride
        Assert.Equal((1710, 1025), pointer.Clicks[1]);

        on = true;                                              // turned on: MyWhoosh's focus again
        s = nav.Recognize()!;
        Assert.NotNull(s.Screen.Obc);
        nav.Handle(MenuKey.Activate);
        Assert.Equal(new byte[] { 0x14 }, obc);
    }

    /// <summary>
    /// A world's routes with OpenBikeControl: cards 283 px apart, the framed one, and the chosen one's name on the right.
    /// A name is a row of bars, white on the card and dark on the right, in the places measured on the screenshots.
    /// </summary>
    static void Routes(FakeScreen screen, int framed, string chosen, params string[] names)
    {
        screen.Show(MenuScreens.Routes);
        screen.Fill(0, 206, 748, 780, 0x3A5AD4);                              // the list's blue
        for (int i = 0; i < names.Length; i++)
        {
            int middle = 359 + i * 283;
            screen.Fill(79, middle - 126, 590, 252, 0x406040);
            if (i != framed) continue;
            screen.Fill(50, middle - 138, 647, 276, 0xF7CF3A);                // the frame, its corners round
            screen.Fill(53, middle - 135, 641, 270, 0x406040);
            foreach (int x in new[] { 50, 694 })
                foreach (int y in new[] { middle - 138, middle + 131 }) screen.Fill(x, y, 3, 7, 0x3A5AD4);
            Name(names[i], 71, middle - 107, 0xFFFFFF);
        }
        Name(chosen, 779, 147, 0x3B4254);

        void Name(string name, int x, int y, int rgb)
        {
            foreach (char c in name) { screen.Fill(x, y + (c % 3) * 5, 4 + c % 7, 22, rgb); x += 16; }
        }
    }

    /// <summary>
    /// The route list with MyWhoosh's focus: up and down only move its frame, and Ride started the route shown on the
    /// right, the one clicked last (2026-12-30). Now the framed route is clicked once the frame rests.
    /// </summary>
    [Fact]
    public void TheFramedRouteIsChosenOnceTheFocusRests()
    {
        string[] names = ["Ardennes", "Bruges", "Ghent"];
        var clock = new FakeClock();
        var screen = new FakeScreen();
        int framed = 0;
        string chosen = names[0];
        void Draw() => Routes(screen, framed, chosen, names);
        Draw();
        // MyWhoosh chooses the card that is clicked, whichever is framed
        var (nav, pointer, obc) = Make(screen, clock: clock, onClick: p =>
        {
            if (p.X < 748) { chosen = names[(p.Y - 221) / 283]; Draw(); }
        });
        void Look(int ms) { for (int t = 0; t < ms; t += 40) { clock.Advance(TimeSpan.FromMilliseconds(40)); nav.Observe(); } }
        void Down() { nav.Handle(MenuKey.Down); framed = Math.Min(framed + 1, 2); Draw(); }

        nav.Observe();
        Down();
        Look(200);
        Down();                                                               // walking on: nothing is clicked on the way
        Assert.Empty(pointer.Clicks);
        Look(1000);
        Assert.Equal((373, 925), pointer.Clicks.Single());                    // the route it stopped on, once
        Assert.Equal("Ghent", chosen);
        Down();                                                               // the end of the list: it is chosen already
        Look(2000);
        Assert.Single(pointer.Clicks);
        nav.Handle(MenuKey.Activate);                                         // "+" on the chosen route: "select" as before
        Assert.Equal(0x14, obc[^1]);

        // Ride right after an arrow: the framed route first, then Ride
        nav.Handle(MenuKey.Up);
        framed = 1; Draw();
        Assert.Contains("clicked Ride", nav.Handle(MenuKey.Main));
        Assert.Equal([(373, 925), (373, 642), (1710, 1025)], pointer.Clicks);
        Assert.Equal("Bruges", chosen);
    }

    /// <summary>A lost click on the framed route is clicked once more, and never more than that; Ride still goes on.</summary>
    [Fact]
    public void ALostClickOnTheFramedRouteIsClickedOnceMore()
    {
        var clock = new FakeClock();
        var screen = new FakeScreen();
        Routes(screen, 0, "Ardennes", "Ardennes", "Bruges");
        var (nav, pointer, _) = Make(screen, clock: clock);
        nav.Observe();
        nav.Handle(MenuKey.Down);
        Routes(screen, 1, "Ardennes", "Ardennes", "Bruges");                  // the frame moved, no click changes the right side
        nav.Handle(MenuKey.Main);
        Assert.Equal([(373, 642), (373, 642), (1710, 1025)], pointer.Clicks);

        // back drops the choice: nothing is clicked on the screen it leads to
        (nav, pointer, _) = Make(screen, clock: clock);
        nav.Observe();
        nav.Handle(MenuKey.Down);
        nav.Handle(MenuKey.Back);
        screen.Show(MenuScreens.Worlds);
        for (int i = 0; i < 50; i++) { clock.Advance(TimeSpan.FromMilliseconds(40)); nav.Observe(); }
        Assert.Equal((60, 60), pointer.Clicks.Single());
    }

    /// <summary>A route whose name begins like the chosen one's is another route.</summary>
    [Fact]
    public void ALongerRouteNameIsNotTheChosenOne()
    {
        var choice = MenuScreens.Routes.Choice!;
        bool Shown(string framed, string chosen)
        {
            var screen = new FakeScreen();
            Routes(screen, 0, chosen, framed);
            var r = new ProbeReader(screen);
            return choice.Shown(r, choice.Framed(r)!.Value);
        }
        Assert.True(Shown("Arctic Trail", "Arctic Trail"));
        Assert.False(Shown("Arctic Trail Reverse", "Arctic Trail"));
        Assert.False(Shown("Arctic Trail", "Arctic Trail Reverse"));
        Assert.Null(choice.Framed(new ProbeReader(new FakeScreen(MenuScreens.Routes))));
    }

    [Fact]
    public void SliderStepsDragTheHandle()
    {
        var screen = new FakeScreen(MenuScreens.SettingsEquipment);
        screen.Fill(1251, 240, 109, 18, 0x3B4252);  // Gradient handle at 0 % (right edge at x 1359)
        screen.Fill(1305, 330, 245, 18, 0x3B4252);  // Gear Step: filled track and handle at 50 % (right edge 1549)
        var (nav, pointer, _) = Make(screen);
        Assert.Equal("Gradient 0 %", nav.Recognize()!.Current!.Name);
        nav.Handle(MenuKey.Next);              // Gradient 50 %
        Assert.Contains("0 -> 50 %", nav.Handle(MenuKey.Activate));
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Next);              // Gear Step -10 %
        Assert.Equal("Gear Step -10 %", nav.Last!.Current!.Name);
        Assert.Contains("50 -> 40 %", nav.Handle(MenuKey.Activate));
        Assert.Equal(["drag 1305,249 1496,249", "drag 1495,339 1457,339"], pointer.Other);
    }

    /// <summary>The probes against the real screenshots of the menu walk (only on the developer's PC: not in git).</summary>
    [ScreenshotsFact]
    public void RealScreenshotsAreRecognised()
    {
        var dir = FindScreenshots()!;
        int checkedFiles = 0;
        var expected = new Dictionary<string, string?>
        {
            ["00-start"] = "home", ["00b-home-no-event"] = "home", ["01-freeride"] = "worlds", ["03-belgium-select"] = "routes", ["07-routes-select"] = "routes", ["09-click-bruges"] = "routes",
            ["11-ride"] = "ride", ["ride-hud-2"] = "ride", ["13-ride-menu"] = "paused", ["13b-ride-menu-stats"] = "paused", ["13c-pause"] = "paused", ["28b-devices-ride"] = "devices (ride)", ["28c-devices-ride-cleanup"] = "devices (ride)", ["28d-devices-ride-cleanup-empty"] = "devices (ride)",["14-end-ride"] = "ride summary", ["17b-workout-summary"] = "workout summary", ["18b-favorites-empty"] = "favorites (empty)", ["16c-milestone"] = "milestone", ["16e-streak-intro-1"] = "streak intro", ["16f-streak-intro-2"] = "streak intro", ["16g-my-streak"] = "my streak", ["16d-ride-reward-claimed"] = "ride reward", ["14b-end-ride-secondary"] = "ride summary (secondary power)", ["16b-ride-reward"] = "ride reward",
            ["15-discard"] = "yes / no", ["17-workout"] = "workouts", ["18-all-workouts"] = "workout list",
            ["37-categories"] = "workout categories", ["39-workout-card"] = "workout", ["22-calendar"] = "calendar", ["22b-calendar-wednesday"] = "calendar", ["01b-worlds-workout"] = "worlds",
            ["23-cal-workout"] = "calendar day", ["w-walk-calendar-day"] = "calendar day", ["w-walk-calendar-day-prev"] = "calendar day", ["w-walk-calendar-day-next"] = "calendar day", ["25-settings"] = "settings", ["26-settings-equipment"] = "settings: equipment",
            ["28-devices"] = "devices", ["32-cadence-tap"] = "available devices", ["10-ride-start"] = null,
            ["50-select-profile"] = "select profile", ["50b-select-profile-two"] = "select profile", ["51-login"] = "login",
            ["25b-settings-ride"] = "settings", ["26b-settings-equipment-ride"] = "settings: equipment",   // opened from the pause menu
            ["86-no-device-found"] = "no device found",
            // dark night frames where the old milestone probes matched three of four (the white stats bar)
            ["ride-night-1"] = "ride", ["ride-night-2"] = "ride", ["ride-night-3"] = "ride", ["ride-night-4"] = "ride",
            ["54-devices-pairing"] = "devices", ["72-devices-connected"] = "devices", ["71-obc-question"] = "yes / no",
            ["93-events"] = "events", ["93b-events-empty"] = "events (empty)", ["96-events-scrolled"] = "events", ["94-event-detail"] = "event", ["98-garage"] = "garage", ["g08-item-claimed"] = "item claimed",
            // "Save your Ride (Unsaved)" after rides on The Sprinter's Paradise, and LEVEL UP after a ride reward
            ["09b-loading"] = "loading", ["29b-loading-logo"] = "loading (logo)", ["10b-loading-map"] = "loading (map)", ["14c-unsaved-ride"] = "unsaved ride", ["14d-unsaved-ride-2"] = "unsaved ride", ["16i-level-up"] = "level up",
        };
        foreach (var (name, screen) in expected)
        {
            var file = Directory.GetFiles(dir, name + ".*").FirstOrDefault();
            if (file is null) continue;
            checkedFiles++;
            if (name is "01-freeride" or "01b-worlds-workout" or "07-routes-select")
            {
                // without OpenBikeControl: the cards are found (the bridge's window covers part of the old screenshots)
                var (mouse, _, _) = Make(FakeScreen.FromFile(file), obcOn: () => false);
                var found = mouse.Recognize()!.Targets.Where(t => !t.Name.Contains("scroll")).ToList();
                Assert.True(found.Count == (name == "07-routes-select" ? 3 : 4), $"{name}: {string.Join(", ", found.Select(t => $"{t.Name} {t.Area}"))}");
            }
            if (name is "03-belgium-select" or "07-routes-select" or "09-click-bruges")
            {
                // the framed card and whether the right side shows it: Ardennes twice, Bruges framed over Ardennes, Bruges chosen
                foreach (var source in new TrainerBridge.Core.Platform.IScreen[] { FakeScreen.FromFile(file), new BiggerScreen(FakeScreen.FromFile(file), 2560, 1440) })
                {
                    var r = new ProbeReader(source);
                    var card = MenuScreens.Routes.Choice!.Framed(r);
                    Assert.InRange(card!.Value.Cy, name == "03-belgium-select" ? 356 : 639, name == "03-belgium-select" ? 361 : 644);
                    Assert.True(MenuScreens.Routes.Choice!.Shown(r, card.Value) == (name != "07-routes-select"), $"{name}: the chosen route");
                }
            }
            var (nav, _, _) = Make(FakeScreen.FromFile(file));
            var s = nav.Recognize();
            Assert.True(screen == s?.Screen.Name, $"{name}: expected {screen ?? "none"}, got {s?.Screen.Name ?? "none"}");
            // the same picture at 2560×1440 (2026-12-23: the profile selection and the devices were unknown there)
            var big = new MenuNavigator(new BiggerScreen(FakeScreen.FromFile(file), 2560, 1440), new FakePointer(_ => { }), new FakeForeground());
            Assert.True(screen == big.Recognize()?.Screen.Name, $"{name} at 1440p: expected {screen ?? "none"}, got {big.Last?.Screen.Name ?? "another"}");
            if (name is "22-calendar" or "22b-calendar-wednesday") Assert.Equal(4 + 2, s!.Targets.Count); // cards on the 25th (today's on Wednesday), 26th, 28th, 29th + month arrows
            if (name is "23-cal-workout" or "w-walk-calendar-day") Assert.Equal(["Load", "next day", "previous day"], s!.Targets.Select(t => t.Name));
            if (name is "w-walk-calendar-day-prev" or "w-walk-calendar-day-next") Assert.Null(s!.Screen.Main);   // done; empty
            if (name == "23-cal-workout")
            {
                // no screenshot of a day with two workouts yet: the real card copied to where MyWhoosh's picture has the next
                var two = FakeScreen.FromFile(file);
                two.Copy(1284, 114, 610, 426, 1284, 547);
                var (day, _, _) = Make(two);
                Assert.Equal(["Load", "Load 2"], day.Observe()!.Targets.Where(t => t.Name.StartsWith("Load")).Select(t => t.Name));
                Assert.InRange(day.Last!.Targets[1].Area.Cy, 909, 913);
            }
            if (name == "32-cadence-tap") Assert.Single(s!.Targets);    // one device found: one Pair button
            if (name == "50-select-profile")
            {
                Assert.Equal(["profile 1", "add profile", "close MyWhoosh"], s!.Targets.Select(t => t.Name));
                Assert.InRange(s.Targets[0].Area.Cx, 755, 771);        // the card at 586..941
                Assert.InRange(s.Targets[1].Area.Cx, 1160, 1176);      // the "+" at 1168
            }
            if (name == "50b-select-profile-two")                    // a second account signed in: the group moved left
            {
                Assert.Equal(["profile 1", "profile 2", "add profile", "close MyWhoosh"], s!.Targets.Select(t => t.Name));
                Assert.InRange(s.Targets[0].Area.Cx, 560, 580);        // cards at 393..745, 782..1135, the "+" card 1193..1532
                Assert.InRange(s.Targets[1].Area.Cx, 950, 970);
                Assert.InRange(s.Targets[2].Area.Cx, 1352, 1372);
            }
            if (name.StartsWith("ride-night"))                       // the milestone probes alone tell it apart too
                Assert.False(MenuScreens.Milestone.Probes.All(p => new ProbeReader(FakeScreen.FromFile(file)).Matches(p, MenuScreens.Tolerance)), name);
            if (name == "18-all-workouts") Assert.Equal(6 + 2, s!.Targets.Count); // 3 x 2 whole cards (the 4th column shows too little) + scroll items
            if (name == "22-calendar") Assert.Contains(s!.Targets, t => t.Name.StartsWith("next month"));
            if (name == "93-events") Assert.Equal(4, s!.Targets.Count(t => t.Name.StartsWith("event ")));
            if (name == "98-garage") Assert.True(s!.Targets.Count(t => t.Name.StartsWith("item ")) >= 4, "garage items");
        }
        output.WriteLine($"{checkedFiles} of {expected.Count} screenshots checked in {dir}");
        Assert.True(checkedFiles > 0, $"none of the screenshots is in {dir}");
    }

    /// <summary>
    /// Developer tool: every target's outline in every reference screenshot, to a TSV (TB_SHAPES_DUMP=path), to be
    /// drawn over the screenshots and looked at.
    /// </summary>
    [ScreenshotsFact("TB_SHAPES_DUMP")]
    public void DumpShapes()
    {
        var dump = Environment.GetEnvironmentVariable("TB_SHAPES_DUMP")!;
        var dir = FindScreenshots()!;
        var lines = new List<string>();
        foreach (var file in Directory.GetFiles(dir).Order())
        {
            var screen = FakeScreen.FromFile(file);
            var (nav, _, _) = Make(screen, obcOn: () => false);
            if (nav.Recognize() is not { } s) continue;
            var all = s.Targets.Concat(new[] { s.Screen.Back, s.Screen.Main }.OfType<MenuTarget>()).DistinctBy(t => (t.Name, t.Area));
            foreach (var t in all)
            {
                var a = s.OnScreen(t);
                var shape = ShapeFinder.Find(screen.Px, FakeScreen.W * 4, FakeScreen.W, FakeScreen.H, a);
                lines.Add($"{Path.GetFileName(file)}	{s.Screen.Name}	{t.Name}	{a.X},{a.Y},{a.W},{a.H}	" +
                          (shape is { } sh ? $"{sh.X},{sh.Y},{sh.W},{sh.H},{sh.TopLeft},{sh.TopRight},{sh.BottomRight},{sh.BottomLeft}" : "-"));
            }
        }
        File.WriteAllLines(dump, lines);
    }

    /// <summary>
    /// screenshots\menus next to a TrainerBridge.sln up from the test's folder (not in git). The first checkout up that has
    /// it wins: a git worktree nested in the main checkout (.claude\worktrees\…) uses the main checkout's screenshots.
    /// </summary>
    internal static string? FindScreenshots()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "screenshots", "menus");
            if (File.Exists(Path.Combine(d.FullName, "TrainerBridge.sln")) && Directory.Exists(candidate)) return candidate;
        }
        return null;
    }
}

/// <summary>A test on the real menu screenshots: skipped (not green) where there are none (CI, a fresh clone).</summary>
public sealed class ScreenshotsFactAttribute : FactAttribute
{
    public ScreenshotsFactAttribute(string? env = null)
    {
        if (MenuTests.FindScreenshots() is null) Skip = "no screenshots\\menus folder next to TrainerBridge.sln";
        else if (env is not null && Environment.GetEnvironmentVariable(env) is null) Skip = $"{env} is not set";
    }
}
