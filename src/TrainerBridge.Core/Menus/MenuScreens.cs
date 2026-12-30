namespace TrainerBridge.Core.Menus;

/// <summary>A rectangle in reference pixels (1920×1080; scaled to the real screen when used).</summary>
public readonly record struct Area(int X, int Y, int W, int H)
{
    public int Cx => X + W / 2;
    public int Cy => Y + H / 2;
    public static Area Around(int cx, int cy, int w, int h) => new(cx - w / 2, cy - h / 2, w, h);
    public Area Scale(double sx, double sy) => new((int)Math.Round(X * sx), (int)Math.Round(Y * sy), (int)Math.Round(W * sx), (int)Math.Round(H * sy));
}

/// <summary>Pressing an OpenBikeControl button <see cref="Times"/> times (scrolling lists that follow MyWhoosh's own focus).</summary>
public readonly record struct ObcPress(byte Id, int Times);

/// <summary>
/// Dragging a MyWhoosh slider's handle (track at height <see cref="Y"/>) by <see cref="Step"/> percent,
/// or to <see cref="To"/> percent when that is set.
/// </summary>
public readonly record struct SliderMove(int Y, int Step, int? To = null);

/// <summary>
/// Something on a MyWhoosh screen. A press clicks it, or presses an OpenBikeControl button (<see cref="Obc"/>), or
/// drags a slider (<see cref="Slider"/>), or turns the mouse wheel (<see cref="Wheel"/> notches, + = up) at
/// <see cref="WheelAt"/> (a list that scrolls with the wheel). <see cref="Confirm"/>: needs a second press.
/// <see cref="Command"/>: a bridge command instead of a click (a held button's "auto setup"); the area only places the hint.
/// <see cref="ConfirmWith"/>: a held button that asks first; this other button confirms, any other cancels.
/// </summary>
public sealed record MenuTarget(string Name, Area Area, bool Confirm = false, ObcPress? Obc = null, SliderMove? Slider = null,
    int? Wheel = null, Area? WheelAt = null, string? Command = null, MenuKey? ConfirmWith = null, bool Twice = false,
    Area? NavArea = null)
{
    /// <summary>
    /// A strip at a list's edge that scrolls it: pressed on past the edge card, never a place for the frame (the list
    /// goes on by itself when the edge card is selected and the arrow is pressed again).
    /// </summary>
    public bool IsScroll => Name is "scroll >" or "< scroll" or "scroll down" or "scroll up";

    /// <summary>The name of the scroll strip that scrolls a list towards <paramref name="dir"/>.</summary>
    public static string ScrollStrip(MenuKey dir) =>
        dir switch { MenuKey.Right => "scroll >", MenuKey.Left => "< scroll", MenuKey.Down => "scroll down", _ => "scroll up" };
}
// Twice: clicked twice in a row (a tab: MyWhoosh drops the first click on a tab bar, and choosing a tab again does nothing)
// NavArea: where the item counts as lying for the arrows, when that is more than the button itself (the garage's Equip at
// the bottom of the description: the whole description, so A from any card of the right column reaches it)

/// <summary>What a device tile's colour says: blue = not connected, light = not connected (an optional sensor),
/// green = connected, purple = on (Virtual Steering).</summary>
public enum TileState { Unknown, Unconnected, Optional, Connected, On }

/// <summary>A sensor tile on MyWhoosh's device screen, found by its colour.</summary>
public sealed record DeviceTile(string Name, Area Area, TileState State)
{
    /// <summary>The tile as an item to press (a method: the record's text, in the logs, stays as it was).</summary>
    public MenuTarget ToTarget() => new(Name, Area);
}

/// <summary>Screens where MyWhoosh shows its own focus and moves it with OpenBikeControl buttons.</summary>
public sealed record ObcNav(byte Next, byte Prev, byte Select);

/// <summary>
/// A list where MyWhoosh's own focus only frames a card and a click chooses it (the routes: the map and Ride stay with
/// the route clicked last). <paramref name="Framed"/> finds the framed card, <paramref name="Shown"/> tells whether the
/// screen shows what is on it as chosen.
/// </summary>
public sealed record FocusChoice(Func<ProbeReader, Area?> Framed, Func<ProbeReader, Area, bool> Shown);

/// <summary>
/// Where the legend of the Click buttons goes on a screen: its centre in reference pixels, laid out in a row or a
/// column. A centre past an edge puts the panel against that edge (X = 1920: at the right edge).
/// </summary>
public sealed record LegendPlace(int X, int Y, bool Column = false);

/// <summary>A colour that identifies a screen: the 7×7 average around (X, Y) in reference pixels, ± the tolerance.</summary>
public readonly record struct Probe(int X, int Y, int Rgb);

/// <summary>
/// A MyWhoosh screen: how to recognise it and what the Click buttons do on it. Targets are in the order "+" walks
/// through them; <see cref="Back"/> is what Z clicks, <see cref="Main"/> what Y clicks. <see cref="Dynamic"/> finds
/// targets that move (calendar cards, found devices). <see cref="IsMenu"/> is false for the riding view.
/// <see cref="Legend"/> is the place chosen for the legend on this screen (from its screenshots: free space near the
/// buttons, or over pictures and items the bridge does not use).
/// </summary>
public sealed record MenuScreen(
    string Name,
    Probe[] Probes,
    MenuTarget[] Targets,
    MenuTarget? Back = null,
    MenuTarget? Main = null,
    ObcNav? Obc = null,
    Func<ProbeReader, IReadOnlyList<MenuTarget>>? Dynamic = null,
    bool IsMenu = true,
    MenuTarget? HoldZ = null,
    MenuTarget? HoldA = null,
    MenuTarget? HoldB = null,
    LegendPlace? Legend = null,
    Func<ProbeReader, IReadOnlyList<MenuTarget>>? WithoutObc = null,
    bool MainFound = false,
    bool NoRetry = false,
    FocusChoice? Choice = null)
{
    // MainFound: the main button is on the screen only when it is among the found items (Load on a calendar day with a
    // workout to ride); otherwise there is none
    // WithoutObc: on a screen with OpenBikeControl focus (Obc), the items to click instead while MyWhoosh has not
    // turned the OpenBikeControl remote on (that is done on the device screen, once per session)
    // NoRetry: a second press could undo or confirm something here (a pairing, a question, a field, closing MyWhoosh):
    // a press that seems lost is never pressed again by itself
    // Choice: MyWhoosh's focus (Obc) only frames a card here; the bridge clicks the framed one once the focus rests

    /// <summary>The target a held letter clicks (holding Y: the main button), or null.</summary>
    public MenuTarget? Hold(MenuKey key) => key switch
    {
        MenuKey.Main => Main, MenuKey.HoldZ => HoldZ, MenuKey.HoldA => HoldA, MenuKey.HoldB => HoldB, _ => null,
    };
}

/// <summary>
/// MyWhoosh 6.3 screens, mapped on 2026-11-24 at 1920×1080 (PLAN.md, "Menu map"); the probes were checked against
/// 49 screenshots (each recognised as exactly its screen at tolerances 12 to 50). Order matters: overlays and
/// sub-screens come before the screens they cover.
/// </summary>
public static class MenuScreens
{
    public const int Width = 1920, Height = 1080;
    public const int Tolerance = 30;

    /// <summary>MyWhoosh sliders (Settings → Equipment): the handle's centre runs from SliderLeft (0 %) to SliderRight (100 %).</summary>
    public const int SliderLeft = 1305, SliderRight = 1686, SliderHandleHalf = 54;

    static Probe P(int x, int y, int rgb) => new(x, y, rgb);
    static MenuTarget T(string name, int x, int y, int w, int h, bool confirm = false) => new(name, new Area(x, y, w, h), confirm);
    /// <summary>A tab: clicked twice (MyWhoosh drops the first click on a tab bar; a tab chosen again stays as it is).</summary>
    static MenuTarget Tab(string name, int x, int y, int w, int h) => new(name, new Area(x, y, w, h), Twice: true);

    // Shared targets first: static fields are initialised in the order they are written.
    /// <summary>The round back arrow in the top left corner (most screens).</summary>
    static readonly MenuTarget BackArrow = T("back", 0, 0, 120, 120);
    /// <summary>The devices icon among the pause menu's icons (statistics, garage, devices, settings, link).</summary>
    public static readonly MenuTarget PausedDevices = T("devices", 1600, 145, 70, 70);
    /// <summary>The settings icon among the pause menu's icons (Gradient can be changed during a ride).</summary>
    static readonly MenuTarget PausedSettings = T("settings", 1697, 145, 70, 70);
    /// <summary>Ride (with a power source) or Skip (without): both lie under this part of the corner.</summary>
    static readonly MenuTarget DevicesNext = T("Next", 1585, 970, 282, 80);
    /// <summary>The command of holding A on the device screen.</summary>
    public const string AutoSetup = "auto setup";
    /// <summary>The bridge command that ends the ride, uploads it and goes on to the home screen (<see cref="RideFinisher"/>).</summary>
    public const string SaveAndExit = "save and exit";
    /// <summary>The item that closes MyWhoosh, and the bridge command that gets there from a screen without it (<see cref="MyWhooshCloser"/>).</summary>
    public const string CloseMyWhoosh = "close MyWhoosh";
    static readonly MenuTarget SettingsCancel = T("Cancel", 1246, 964, 286, 82);
    static readonly MenuTarget SettingsSave = T("Save", 1578, 964, 285, 82);
    /// <summary>Settings: closing MyWhoosh takes two different buttons: hold Z, then A (MyWhoosh closes without asking).</summary>
    static readonly MenuTarget CloseNow = new(CloseMyWhoosh, new Area(1584, 19, 63, 64), ConfirmWith: MenuKey.Right);
    /// <summary>The settings icon of the device screen at the start (the way to the power button from there).</summary>
    public static readonly MenuTarget DevicesSettings = T("settings", 1781, 40, 80, 80);
    /// <summary>Settings: along the bottom bar, over Reset H/W Save Data (the bridge does not press it).</summary>
    static readonly LegendPlace SettingsLegend = new(650, 1005);
    /// <summary>The question's No / Yes (the auto setup answers Yes to "OpenBikeControl instance found…").</summary>
    public static readonly MenuTarget DiscardNo = T("No", 1237, 777, 286, 80), DiscardYes = T("Yes", 1573, 777, 287, 80);
    /// <summary>The pause menu's End Ride (save and exit presses it).</summary>
    public static readonly MenuTarget PausedEndRide = T("End Ride", 920, 850, 424, 80);

    /// <summary>A question with No / Yes ("Discard Ride?", "OpenBikeControl instance found…"): Z = No, Y is left free.</summary>
    public static readonly MenuScreen Discard = new(ScreenName.Question,
        [P(1716, 817, 0xB1B3B6), P(1300, 817, 0xFFFFFF), P(215, 405, 0xEEDA8D), P(40, 300, 0xFFFFFF)],
        [DiscardNo, DiscardYes],
        Back: DiscardNo,
        NoRetry: true,
        Legend: new(830, 817));            // left of No / Yes, past "Are you sure?"

    static readonly MenuTarget WorkoutSummaryClose = T("close", 1802, 112, 76, 76);

    /// <summary>
    /// A workout's result, over the ride when the workout ends: the workout's name, distance, power, TSS, three tabs and a
    /// close cross. Probes away from the name and the active tab: the sheet icon, the cross, white between the rows.
    /// </summary>
    public static readonly MenuScreen WorkoutSummary = new(ScreenName.WorkoutSummary,
        [P(72, 150, 0x414954), P(50, 150, 0xCED5D8), P(1840, 150, 0x494D58), P(960, 300, 0xFFFFFF)],
        [Tab("Power Distribution", 120, 325, 560, 60), Tab("HR & Power Zones", 680, 325, 560, 60), Tab("Intervals", 1240, 325, 560, 60),
         WorkoutSummaryClose],
        Back: WorkoutSummaryClose,
        Main: WorkoutSummaryClose,
        // hold B, then A: end the ride, upload it and go to the home screen
        HoldB: WorkoutSummaryClose with { Name = "save and exit", Command = SaveAndExit, ConfirmWith = MenuKey.Right },
        Legend: new(960, 1035));           // under the sheet, over the blurred ride

    static readonly MenuTarget SummaryUpload = T("Upload", 1296, 879, 423, 78);

    public static readonly MenuScreen Summary = new(ScreenName.RideSummary,
        [P(1400, 918, 0x5E5D49), P(960, 918, 0x9DA3AF), P(1839, 162, 0x404D5E), P(40, 150, 0xF3F4F6)],
        [SummaryUpload, T("Discard", 850, 879, 424, 78)],
        Main: SummaryUpload,
        HoldB: SummaryUpload with { Name = "save and exit", Command = SaveAndExit },
        Legend: new(420, 918));            // left of Discard / Upload

    static readonly MenuTarget SummarySecondaryUpload = T("Upload", 1296, 831, 423, 78);

    /// <summary>The ride summary with a secondary power source paired: a line about it under the buttons, which sit 48 px higher.</summary>
    public static readonly MenuScreen SummarySecondary = new(ScreenName.RideSummarySecondary,
        [P(1600, 845, 0xE9BC07), P(960, 870, 0x9DA3AF), P(1839, 162, 0x404D5E), P(40, 150, 0xF3F4F6)],
        [SummarySecondaryUpload, T("Discard", 850, 831, 424, 78)],
        Main: SummarySecondaryUpload,
        HoldB: SummarySecondaryUpload with { Name = "save and exit", Command = SaveAndExit },
        Legend: new(420, 870));

    /// <summary>
    /// MyWhoosh's loading splash (a forest road, the logo, "LOADING..." with a spinner) before a ride, after it and at
    /// start-up: a screen with nothing to press, and not the ride either (no gear window; the buttons do nothing). The
    /// picture never changes: probes on the two yellow signs, the sky and the dark forest either side.
    /// </summary>
    public static readonly MenuScreen Loading = new(ScreenName.Loading,
        [P(575, 640, 0xA49010), P(1555, 640, 0x99881E), P(1360, 80, 0xA3E1EE), P(40, 120, 0x25301F), P(1880, 640, 0x243524)],
        []);

    /// <summary>
    /// MyWhoosh's other loader: white, the cyclist logo with yellow wheels in the middle and a percentage under it (seen
    /// after Next on the device screen, on the way to the home screen). Probes on the wheels, the rider and the white
    /// around; the percentage and its spinner change.
    /// </summary>
    public static readonly MenuScreen LoadingLogo = new(ScreenName.LoadingLogo,
        [P(820, 555, 0xF9B61E), P(1100, 555, 0xF6B61E), P(940, 420, 0x282828), P(600, 300, 0xFFFFFF), P(1500, 200, 0xFFFFFF),
         P(1700, 900, 0xFFFFFF)],
        []);

    /// <summary>
    /// A world loading after Ride / Load (seen 2026-11-28 for Endurance Climb, 14 s): the world's own picture, the
    /// route's name on a purple label at the top left, its description on a dark band, "Loading <route>..." and a
    /// spinner. The picture and the name change: probes on the purple label's left end only (its padding before the
    /// first letter and above and under the name), the same for every route.
    /// </summary>
    public static readonly MenuScreen LoadingMap = new(ScreenName.LoadingMap,
        [P(378, 207, 0x7A01FC), P(378, 255, 0x7A00FE), P(378, 305, 0x7A00FD), P(420, 205, 0x7801FB), P(420, 305, 0x7801FB)],
        []);

    /// <summary>The loading screens: nothing to press, and not the ride.</summary>
    public static bool IsLoading(MenuScreen s) => s == Loading || s == LoadingLogo || s == LoadingMap;

    static readonly MenuTarget UnsavedRideUpload = T("Upload", 1355, 845, 395, 73);

    /// <summary>
    /// "Save your Ride (Unsaved)" over the home screen (seen after rides on UCI 2025 – The Sprinter's Paradise): a taller
    /// sheet than the ride summary, no route map, "Rewards claimed" and the buttons 34 px lower. Probes on the orange "!"
    /// of the title, Upload's yellow, the close cross and the dimmed home above and below the sheet. The cross is left out
    /// (what it does to an unsaved ride is not known).
    /// </summary>
    public static readonly MenuScreen UnsavedRide = new(ScreenName.UnsavedRide,
        [P(66, 200, 0xDE6B28), P(1590, 860, 0xF7C808), P(1842, 202, 0x444D5F), P(1500, 120, 0xC9C9C9), P(1500, 1000, 0xC5C5C5)],
        [UnsavedRideUpload, T("Discard", 942, 845, 393, 73)],
        Main: UnsavedRideUpload,
        HoldB: UnsavedRideUpload with { Name = "save and exit", Command = SaveAndExit },
        Legend: new(480, 882));            // left of Discard / Upload, over "Rewards claimed"

    static readonly MenuTarget LevelUpClaim = new("Claim", new Area(760, 985, 400, 50), Obc: new ObcPress(0x14, 1));

    /// <summary>
    /// "LEVEL UP" after the ride reward: the new level in a white circle, the rewards (which differ by level) on the
    /// dimmed home screen, "Tap anywhere to Claim". Probes on the green arrow after the title, the white circle either
    /// side of the number and the dimmed home screen (the home screen itself is light grey there). It takes no mouse
    /// clicks at all (three were tried, anywhere): OpenBikeControl's select claims it.
    /// </summary>
    public static readonly MenuScreen LevelUp = new(ScreenName.LevelUp,
        [P(1117, 355, 0x34C07D), P(900, 183, 0xFFFFFF), P(1020, 183, 0xFFFFFF), P(1700, 120, 0xB5B5B5)],
        [LevelUpClaim],                    // "Tap anywhere to Claim"
        Back: LevelUpClaim,
        Main: LevelUpClaim,
        Legend: new(1500, 1010));          // right of "Tap anywhere to Claim" (under it the legend hid the frame)

    static readonly MenuTarget MilestoneClaim = T("Claim Rewards", 843, 948, 234, 52);

    /// <summary>
    /// "Milestone Reached" (a streak of days and the like) after the ride reward: a badge and the rewards on the dimmed home
    /// screen, one button. Probes on the fixed title, the button's text and the dark around, not on the badge.
    /// </summary>
    // the title is white where the ride's white stats bar is: the dark (dimmed) background either side of the title
    // tells them apart (in the ride those two points are on the bar)
    public static readonly MenuScreen Milestone = new(ScreenName.Milestone,
        [P(820, 103, 0xFEFEFE), P(960, 103, 0xE9E8E8), P(720, 112, 0x353638), P(1200, 112, 0x353638), P(900, 974, 0x78797B),
         P(30, 500, 0x353638)],
        [MilestoneClaim],
        Back: MilestoneClaim,
        Main: MilestoneClaim,
        Legend: new(960, 1045));           // under the button

    static readonly MenuTarget StreakIntroClose = T("close", 1700, 232, 60, 60);

    /// <summary>The streak rules after the first streak milestone: a purple card, two pages (‹ ›) and a cross.</summary>
    public static readonly MenuScreen StreakIntro = new(ScreenName.StreakIntro,
        [P(960, 280, 0xF0E8F3), P(1730, 262, 0xF3EDF4), P(1500, 200, 0x702BC4), P(150, 250, 0x330490)],
        [T("‹ page", 930, 780, 145, 78), T("page ›", 1625, 780, 145, 78), StreakIntroClose],
        Back: StreakIntroClose,
        Main: StreakIntroClose,
        Legend: new(1350, 960));           // under the card

    /// <summary>
    /// The streak and its milestones (behind the streak rules). Only back and Info: the "+" of the coins and the energy
    /// at the top lead to the shop and are left out on purpose.
    /// </summary>
    public static readonly MenuScreen MyStreak = new(ScreenName.MyStreak,
        [P(30, 30, 0x3B4254), P(1700, 985, 0x010101), P(700, 163, 0x191916), P(200, 70, 0x606575)],
        [T("Info", 1655, 950, 190, 70)],
        Back: BackArrow,
        Main: BackArrow,
        Legend: new(1250, 870));           // between the milestone cards and Streak Repair

    static readonly MenuTarget RideRewardClose = T("close", 760, 980, 400, 60);   // "Tap anywhere to close"

    /// <summary>After an upload: the ride reward (XP, coins) over the home screen; a tap anywhere closes it.</summary>
    public static readonly MenuScreen RideReward = new(ScreenName.RideReward,
        [P(1200, 357, 0x4863D8), P(720, 350, 0x4863D8), P(400, 600, 0xFFFFFF), P(1500, 760, 0xF3F4F6)],
        [RideRewardClose],
        Back: RideRewardClose,
        Main: RideRewardClose,
        Legend: new(960, 700));            // the empty part of the panel, above "Claimed rewards"

    static readonly MenuTarget PausedResume = T("Resume Ride", 1395, 850, 423, 80);

    // the yellow Resume Ride, the white End Ride, the dark header and the blue "Current" row of the stats table, right
    // of the Calories column where no value reaches (the first probes also matched the turning 3D rider in the garage;
    // one on the distance value failed once the ride had covered some distance)
    public static readonly MenuScreen Paused = new(ScreenName.Paused,
        [P(1780, 890, 0xE8BE2C), P(1132, 860, 0xF3F4F6), P(80, 640, 0x3B4254), P(1100, 700, 0x3C5CD7)],
        [PausedResume, PausedEndRide, PausedDevices, PausedSettings],
        Back: PausedResume,
        Main: PausedResume,
        // hold A: open the device screen, connect what is unconnected (OpenBikeControl first) and come back here
        HoldA: PausedDevices with { Name = "auto setup", Command = AutoSetup },
        // hold B, then A: End Ride, Upload and on to the home screen
        HoldB: PausedEndRide with { Name = "save and exit", Command = SaveAndExit, ConfirmWith = MenuKey.Right },
        Legend: new(960, 1019));           // under End Ride / Resume Ride, at the bottom edge of the panel

    static readonly MenuTarget CalendarDayLoad = T("Load", 1580, 447, 289, 63);
    static readonly MenuTarget CalendarNextDay = T("next day", 1778, 32, 55, 55), CalendarPreviousDay = T("previous day", 1344, 32, 56, 55);

    public static readonly MenuScreen CalendarPanel = new(ScreenName.CalendarDay,
        // the panel's own colour is read left of the cards: a second workout's card covers the free space below the first
        [P(30, 30, 0x3B4254), P(1270, 900, 0xD1E8F0), P(1371, 59, 0xA7ACB1), P(1805, 59, 0xA4A7AB)],
        [],
        Back: BackArrow,
        Main: CalendarDayLoad,
        Dynamic: DayWorkouts,
        Legend: new(620, 1018),            // over the bottom week of the calendar beside the panel
        MainFound: true);                  // no Load on an empty day (dashed "+") nor on a past one (faded)

    // not on the day headers (today's is blue) nor on the month's name: the month buttons and the line under Week Result
    public static readonly MenuScreen Calendar = new(ScreenName.Calendar,
        [P(30, 30, 0x3B4254), P(744, 70, 0xA1A6B0), P(1234, 70, 0xA2A7AF), P(1750, 200, 0x7288D9)],
        [T("next month (down arrow)", 715, 42, 56, 56), T("previous month (up arrow)", 1205, 42, 56, 56)],
        Back: BackArrow,
        Dynamic: CalendarCards,
        Legend: new(890, 1018));           // over the week cut by the bottom edge

    static readonly MenuTarget WorkoutLoad = T("Load", 1485, 975, 399, 80);

    public static readonly MenuScreen WorkoutDetail = new(ScreenName.Workout,
        // the "ERG" label, not the interval list (a short list left the old spot on the blue background)
        [P(30, 30, 0x3B4254), P(1600, 1015, 0x45504A), P(760, 1015, 0xC8CDD1), P(1142, 920, 0x576075)],
        // the frame starts on ERG; Load (it starts the workout) asks for a second press, hold Y loads at once
        [T("ERG", 1192, 891, 110, 59), T("FTP +", 1002, 891, 59, 59), T("FTP -", 802, 891, 59, 59),
         WorkoutLoad with { Confirm = true }],
        Back: BackArrow,
        Main: WorkoutLoad,
        Legend: new(1250, 60));            // above the title (Load and FTP / ERG are at the bottom)

    /// <summary>Favorite Workouts with none marked: the list header without search and "No Workouts Added Here".</summary>
    public static readonly MenuScreen FavoritesEmpty = new(ScreenName.FavoritesEmpty,
        [P(30, 30, 0x3B4254), P(700, 600, 0x3B4254), P(1100, 630, 0xBCC5CB), P(90, 180, 0xBABCC0)],
        [],
        Back: BackArrow,
        Legend: new(960, 1050));

    /// <summary>
    /// A grid of workout cards (all workouts, a category, favourites) that scrolls sideways. The mouse does not scroll
    /// it; MyWhoosh scrolls it to follow its own (invisible) focus, so the scroll items press OpenBikeControl left/right.
    /// The visible cards are found on the screen (<see cref="WorkoutCards"/>).
    /// </summary>
    public static readonly MenuScreen WorkoutList = new(ScreenName.WorkoutList,
        [P(30, 30, 0x3B4254), P(1100, 180, 0xE3E3E3), P(90, 180, 0xBABCC0), P(330, 450, 0xFFFFFF), P(1515, 172, 0x9C9BA5)],
        // the wheel only while OpenBikeControl is off
        [new("scroll >", new Area(1856, 305, 60, 648), Obc: new ObcPress(0x13, 3), Wheel: -3, WheelAt: new Area(860, 430, 200, 60)),
         new("< scroll", new Area(4, 305, 60, 648), Obc: new ObcPress(0x12, 3), Wheel: +3, WheelAt: new Area(860, 430, 200, 60))],
        Back: BackArrow,
        Dynamic: WorkoutCards,
        Legend: new(960, 1016));           // under the cards

    public static readonly MenuScreen WorkoutCategories = new(ScreenName.WorkoutCategories,
        [P(30, 30, 0x3B4254), P(290, 450, 0x8C6DB1), P(735, 450, 0x34C17D), P(1630, 450, 0xF8B30D)],
        [T("Beginner", 70, 290, 439, 294), T("Fast Fitness", 520, 290, 434, 294), T("Anaerobic", 965, 290, 433, 294),
         T("Sprint", 1410, 290, 434, 294), T("Under 35 min", 70, 596, 439, 294), T("Testing", 520, 596, 434, 294),
         T("Endurance", 965, 596, 433, 294), T("Sweet Spot", 1410, 596, 434, 294)],
        Back: BackArrow,
        Legend: new(960, 985));            // under the cards

    static readonly MenuTarget WorkoutsAll = T("ALL Workouts", 968, 593, 412, 377);

    public static readonly MenuScreen Workouts = new(ScreenName.Workouts,
        [P(30, 30, 0x3B4254), P(300, 400, 0xFEC91A), P(745, 600, 0xFCFCFB), P(1605, 600, 0x535854)],
        [WorkoutsAll, T("Categories", 108, 593, 413, 377), T("Favorite Workouts", 108, 198, 413, 378)],
        Back: BackArrow,
        Main: WorkoutsAll,
        Legend: new(930, 62));             // the free strip above the cards

    public static readonly MenuScreen Routes = new(ScreenName.Routes,
        [P(30, 30, 0x3B4254), P(650, 150, 0xCCD2E3), P(1600, 1024, 0x827445), P(700, 1000, 0x3554C8)],
        [],
        Back: BackArrow,
        Main: T("Ride", 1530, 990, 360, 70),
        Obc: new ObcNav(Next: 0x11, Prev: 0x10, Select: 0x14),
        Legend: new(1320, 62),             // above the route name and the map
        WithoutObc: RouteCards,
        Choice: new FocusChoice(FramedRoute, ShowsRoute));

    public static readonly MenuScreen Worlds = new(ScreenName.Worlds,
        [P(30, 30, 0x3B4254), P(1000, 900, 0xA5ACB0), P(1060, 900, 0xECECEC), P(960, 960, 0xF2F3F5)],
        [],
        Back: BackArrow,
        Obc: new ObcNav(Next: 0x13, Prev: 0x12, Select: 0x14),
        Legend: new(960, 1012),            // under Manage Worlds
        WithoutObc: WorldCards);

    public static readonly MenuScreen SettingsEquipment = new(ScreenName.SettingsEquipment,
        [P(67, 51, 0xCDD6D9), P(435, 142, 0x806E34), P(800, 1005, 0x585B48), P(1720, 1005, 0xAE993A)],
        [
            // Gradient: presets (0 % flat for a second rider, 50 %, 100 % real climbs)
            new("Gradient 0 %", new Area(1275, 225, 60, 48), Slider: new SliderMove(249, 0, To: 0)),
            new("Gradient 50 %", new Area(1465, 225, 60, 48), Slider: new SliderMove(249, 0, To: 50)),
            new("Gradient 100 %", new Area(1656, 225, 60, 48), Slider: new SliderMove(249, 0, To: 100)),
            new("Gear Step +10 %", new Area(1640, 315, 70, 48), Slider: new SliderMove(339, +10)),
            new("Gear Step -10 %", new Area(1236, 315, 70, 48), Slider: new SliderMove(339, -10)),
            .. SettingsTargets(),
        ],
        Back: SettingsCancel, Main: SettingsSave, HoldZ: CloseNow,
        NoRetry: true,
        Legend: SettingsLegend);

    public static readonly MenuScreen Settings = new(ScreenName.Settings,
        [P(67, 51, 0xCDD6D9), P(174, 142, 0x8F7B38), P(800, 1005, 0x585B48), P(1720, 1005, 0xAE993A)],
        SettingsTargets(), Back: SettingsCancel, Main: SettingsSave, HoldZ: CloseNow,
        NoRetry: true,
        Legend: SettingsLegend);

    static MenuTarget[] SettingsTargets() =>
    [
        // the other tabs hold switches the bridge does not handle: only General and Equipment
        Tab("General", 44, 120, 260, 46), Tab("Equipment", 305, 120, 260, 46), SettingsCancel, SettingsSave,
        // the power button is not an item: MyWhoosh closes at once, so it takes hold Z + A (CloseNow)
    ];

    public static readonly MenuScreen AvailableDevices = new(ScreenName.AvailableDevices,
        [P(87, 80, 0x89919F), P(1281, 80, 0xF3F4F6), P(88, 1006, 0xA9ADB1), P(1711, 80, 0x395BD5)],
        [],
        Back: T("back", 49, 967, 80, 79),
        Dynamic: PairButtons,
        NoRetry: true,
        Legend: new(960, 1005));           // the bottom edge (the list grows down from the top)

    /// <summary>The tabs over the event list (with events or without).</summary>
    static readonly MenuTarget[] EventTabs =
        [Tab("Upcoming", 460, 37, 248, 65), Tab("Live", 710, 37, 250, 65), Tab("Group Workout", 962, 37, 247, 65), Tab("My Events", 1211, 37, 247, 65)];

    /// <summary>Events: tabs, the featured carousel, and the list of events (found on the screen, scrolls with the wheel).</summary>
    public static readonly MenuScreen Events = new(ScreenName.Events,
        [P(30, 30, 0x3B4254), P(90, 1003, 0x80878E), P(532, 1003, 0x989FA5), P(1440, 95, 0xFDFDFB)],
        [
            .. EventTabs,
            T("featured <", 60, 975, 60, 60), T("featured >", 501, 975, 60, 60),
            new("scroll down", new Area(624, 1012, 1212, 36), Wheel: -6, WheelAt: new Area(624, 600, 1212, 80)),
            new("scroll up", new Area(624, 236, 1212, 16), Wheel: +6, WheelAt: new Area(624, 600, 1212, 80)),
        ],
        Back: BackArrow,
        Dynamic: EventRows,
        Legend: new(310, 620, Column: true)); // over the featured card (the bridge does not open it)

    /// <summary>
    /// Events on a day without any: "Apologies, there are no events on this day." in the middle, no featured card, no
    /// list; only the tabs and back. Probes on the back arrow, the dark "i" circle and its white letter, the tab bar and
    /// the empty sheet.
    /// </summary>
    public static readonly MenuScreen EventsEmpty = new(ScreenName.EventsEmpty,
        [P(30, 30, 0x3B4254), P(415, 652, 0x36425C), P(470, 652, 0x36425C), P(442, 652, 0xFEFEFD), P(1440, 95, 0xFDFDFB),
         P(1000, 560, 0xF3F4F8), P(1700, 400, 0xF3F4F8)],
        EventTabs,
        Back: BackArrow,
        Legend: new(960, 860));           // under the message, on the empty sheet

    static readonly MenuTarget EventParticipate = T("Participate", 1545, 970, 318, 80);

    /// <summary>An event: Participate (the main button) or Watch.</summary>
    public static readonly MenuScreen EventDetail = new(ScreenName.Event,
        [P(30, 30, 0x3B4254), P(1703, 1000, 0x374350), P(1368, 1000, 0xFFFFFF), P(650, 150, 0x3A5AD5)],
        [EventParticipate with { Confirm = true }],   // it joins the event: a second press
        Back: BackArrow,
        Main: EventParticipate,
        Legend: new(1920, 640, Column: true)); // the right edge of the map, under the compass

    static readonly MenuTarget GarageDone = T("Done", 1567, 970, 320, 80);

    /// <summary>
    /// Garage: tabs Bike / Avatar / Apparel, the item cards (found on the screen, scroll with the wheel; choosing one puts
    /// it on at once), the parts of the tab along the bottom (they differ per tab), Unlock (buys the item for coins:
    /// a second press is needed) and Done. The probes do not depend on the tab.
    /// </summary>
    public static readonly MenuScreen Garage = new(ScreenName.Garage,
        [P(30, 30, 0x3B4254), P(1600, 1010, 0x3B4254), P(1657, 70, 0xEEC804), P(1356, 70, 0xB8D90A)],
        [
            Tab("Bike", 640, 37, 197, 68), Tab("Avatar", 838, 37, 200, 68), Tab("Apparel", 1040, 37, 200, 68),
            GarageDone,
            new("scroll down", new Area(37, 922, 528, 16), Wheel: -8, WheelAt: new Area(37, 560, 528, 80)),
            new("scroll up", new Area(37, 226, 528, 12), Wheel: +8, WheelAt: new Area(37, 560, 528, 80)),
        ],
        Back: BackArrow,
        Main: GarageDone,
        Dynamic: GarageDynamic,
        Legend: new(1920, 520, Column: true)); // the right side shows only the 3D rider

    static readonly MenuTarget ItemClaimedOkay = T("Okay", 1344, 614, 328, 78);

    /// <summary>
    /// After Unlock in the garage: "Congratulations! You have successfully claimed the …" over the dimmed garage, the
    /// item on a coloured panel and Okay (it also closes by itself after about 3 s). Probes on Okay either side of its
    /// word, the white card and the dimmed garage; not on the panel (its colours may follow the item).
    /// </summary>
    public static readonly MenuScreen ItemClaimed = new(ScreenName.ItemClaimed,
        [P(1380, 653, 0x394251), P(1600, 653, 0x394251), P(800, 650, 0xFFFFFF), P(1300, 560, 0xFFFFFF), P(100, 150, 0xB9B9B9)],
        [ItemClaimedOkay],
        Back: ItemClaimedOkay,
        Main: ItemClaimedOkay,
        Legend: new(960, 800));           // under the card

    static readonly MenuTarget NoDeviceFoundSkip = T("Skip", 1248, 940, 279, 80);

    /// <summary>MyWhoosh's search found nothing: Skip (back to the devices) or Re-Scan.</summary>
    public static readonly MenuScreen NoDeviceFound = new(ScreenName.NoDeviceFound,
        [P(1620, 960, 0x394351), P(1840, 980, 0x3B4254), P(1275, 365, 0xA4D8EC), P(1566, 688, 0x2AAADF)],
        [NoDeviceFoundSkip, T("Re-Scan", 1582, 940, 278, 80)],
        Back: NoDeviceFoundSkip,
        NoRetry: true,
        Legend: new(800, 980));            // left of Skip / Re-Scan

    static readonly MenuTarget SelectProfileClose = T(CloseMyWhoosh, 1485, 27, 78, 78);

    /// <summary>
    /// After MyWhoosh starts: the profile cards (Y enters the first), the dashed card with a "+" (another account: the
    /// login screen) and the power button. The cards are found on the screen (<see cref="ProfileCards"/>): their number
    /// and place change with the profiles, so the probes are the header and the background only.
    /// </summary>
    public static readonly MenuScreen SelectProfile = new(ScreenName.SelectProfile,
        [P(82, 65, 0x6A737E), P(1523, 64, 0xBCBEC1), P(300, 500, 0xF3F4F6), P(1732, 64, 0xD1D4D7)],
        [SelectProfileClose with { Confirm = true }],
        Main: T("profile 1", 586, 217, 355, 563),
        // hold Z, then A: the same way out as from the settings
        HoldZ: SelectProfileClose with { ConfirmWith = MenuKey.Right },
        Dynamic: ProfileCards,
        NoRetry: true,
        Legend: new(960, 895));            // between the profile card and "Tap to enter your profile"

    static readonly MenuTarget LoginButton = T("Login", 201, 558, 700, 80);

    /// <summary>
    /// MyWhoosh's login (the "+" card on the profile screen, or a profile whose sign-in ran out): the fields are only
    /// clicked, so the keyboard types into them; Login is the main button. Nothing on it is pressed twice by itself.
    /// The probes avoid the Login button (it turns blue once the fields are filled) and the fields' text.
    /// </summary>
    public static readonly MenuScreen Login = new(ScreenName.Login,
        [P(30, 30, 0x1D2530), P(100, 400, 0xF6F6F6), P(880, 806, 0x3C5CD7), P(1000, 150, 0xF6F6F6), P(880, 248, 0xFFFFFF)],
        [T("Email", 200, 214, 700, 70), T("Password", 200, 306, 610, 70), T("show password", 810, 306, 90, 70),
         T("Remember Me", 196, 495, 220, 40), T("Forgot password?", 690, 497, 215, 36), LoginButton,
         T("Create an account", 201, 766, 700, 80)],
        Back: BackArrow,
        Main: LoginButton,
        // hold Z, then A: back to the profiles and their power button (MyWhooshCloser)
        HoldZ: BackArrow with { Name = CloseMyWhoosh, Command = CloseMyWhoosh, ConfirmWith = MenuKey.Right },
        NoRetry: true,
        Legend: new(550, 950));            // under Create an account

    /// <summary>Holding A on a device screen: the auto setup (the area only places the hint, over the tiles).</summary>
    static readonly MenuTarget DevicesAutoSetup = new("auto setup", new Area(210, 243, 1506, 564), Command: AutoSetup);

    /// <summary>
    /// Device Connection. The tiles depend on what is connected (with a power source: trainer, secondary power, heart
    /// rate, cadence, speed / control, steering; without one: Power Source and Speed Sensor), so they are found on the
    /// screen (<see cref="FindDeviceTiles"/>). The button at the bottom right is Ride or Skip: "Next" presses either.
    /// </summary>
    public static readonly MenuScreen Devices = new(ScreenName.Devices,
        [P(87, 80, 0x89919F), P(1281, 80, 0x546CCC), P(1711, 80, 0x6D7F9B), P(1821, 80, 0xFEFDFA)],
        [DevicesNext],
        Back: DevicesNext,
        Main: DevicesNext,
        // hold Z, then A: the settings and their power button (MyWhooshCloser); there is none on this screen
        HoldZ: DevicesSettings with { Name = CloseMyWhoosh, Command = CloseMyWhoosh, ConfirmWith = MenuKey.Right },
        // hold A: connect what is still unconnected (OpenBikeControl, the blue tiles), see AutoConnect
        HoldA: DevicesAutoSetup,
        Dynamic: r => [.. FindDeviceTiles(r).Select(t => t.ToTarget())],
        NoRetry: true,
        Legend: new(920, 1010));           // the bottom edge, between the sport icons and Ride / Skip

    /// <summary>
    /// The device screen opened from the pause menu: the same tiles, but the header has no clean-up and settings icons
    /// (the others move right: the OpenBikeControl icon is at 1791) and there are no sport icons; Ride goes back to the
    /// pause menu.
    /// </summary>
    public static readonly MenuScreen DevicesInRide = new(ScreenName.DevicesInRide,
        [P(87, 80, 0x89919F), P(1281, 80, 0xF3F4F6), P(1491, 80, 0x526CD3), P(88, 1006, 0xF3F4F6)],
        [DevicesNext],
        Back: DevicesNext,
        Main: DevicesNext,
        HoldA: DevicesAutoSetup,
        Dynamic: r => [.. FindDeviceTiles(r).Select(t => t.ToTarget())],
        NoRetry: true,
        Legend: new(760, 1010));

    /// <summary>
    /// The device screen from the pause menu as it also shows (seen 2026-12-01 after "back" on a device list and after
    /// "Forget this device?"): its header has the clean-up icon at 1811, so the other icons sit 110 px further left
    /// (ANT+ at 1281, LAN at 1381, OpenBikeControl at 1681). The same screen otherwise, with the same name: unknown,
    /// the Clicks steered there instead of moving the frame.
    /// </summary>
    public static readonly MenuScreen DevicesInRideCleanUp = DevicesInRide with
    {
        Probes = [P(87, 80, 0x89919F), P(1281, 80, 0x555E6B), P(1381, 80, 0x526CD6), P(88, 1006, 0xF3F4F6)],
    };

    /// <summary>Is this one of the device screens (from the start, or from the pause menu in either of its headers)?</summary>
    public static bool IsDevices(MenuScreen? s) => s == Devices || IsDevicesInRide(s);

    /// <summary>Is this the device screen opened from the pause menu (either header)?</summary>
    public static bool IsDevicesInRide(MenuScreen? s) => s == DevicesInRide || s == DevicesInRideCleanUp;

    /// <summary>The OpenBikeControl icon in the header of the device screen at the start.</summary>
    static readonly MenuTarget ObcIconDevices = T("OpenBikeControl icon", 1556, 55, 50, 50);
    /// <summary>The same icon in the header of the device screen of a ride, and of its header with the clean-up icon.</summary>
    static readonly MenuTarget ObcIconInRide = ObcIconDevices with { Area = new Area(1766, 55, 50, 50) },
        ObcIconInRideCleanUp = ObcIconDevices with { Area = new Area(1656, 55, 50, 50) };

    /// <summary>The OpenBikeControl icon of a device screen (its place depends on the header).</summary>
    public static MenuTarget ObcIcon(MenuScreen s) =>
        s == DevicesInRide ? ObcIconInRide : s == DevicesInRideCleanUp ? ObcIconInRideCleanUp : ObcIconDevices;

    static readonly MenuTarget HomeFreeRide = T("Free Ride", 75, 615, 294, 309), HomeWorkout = T("Workout", 705, 285, 293, 309),
        HomeCalendar = T("calendar", 1197, 189, 71, 71), HomeSettings = T("settings", 1785, 35, 69, 69);

    /// <summary>
    /// What every home screen shows: the yellow Training Plans and blue Arcade tiles, the white circle of the settings
    /// and the white box of the energy points. Nothing of the row under the name: it moves (<see cref="HomeNoEvent"/>).
    /// </summary>
    static readonly Probe[] HomeProbes = [P(750, 640, 0xFACF35), P(720, 800, 0x2980CF), P(1820, 69, 0xFEFDFD), P(1060, 69, 0xFFFFFF)];

    public static readonly MenuScreen Home = new(ScreenName.Home,
        [P(1231, 223, 0x7A6210), .. HomeProbes],
        // only what the bridge can work with (Live Coach, MyBunch, Training Plans, Arcade are left out)
        [HomeFreeRide, HomeWorkout, HomeCalendar, T("devices", 1520, 37, 133, 65), HomeSettings, T("Events", 75, 285, 609, 309),
         T("Garage", 1021, 615, 293, 309)],
        Main: HomeFreeRide,
        // quick ways out of the home screen: hold Z calendar, A workouts, B settings (Y: Free Ride)
        HoldZ: HomeCalendar, HoldA: HomeWorkout, HoldB: HomeSettings,
        Legend: new(960, 1018));           // the bottom edge, over Missions (the legend is long here: four held buttons)

    /// <summary>How far left the rider's box and the calendar move when the season's event chest is not in their row.</summary>
    public const int HomeEventWidth = 366;
    static readonly MenuTarget HomeCalendarNoEvent = HomeCalendar with { Area = HomeCalendar.Area with { X = HomeCalendar.Area.X - HomeEventWidth } };

    /// <summary>
    /// The home screen between two seasonal events (seen 2026-12-28): the event's chest ("Ends Dec 25, 2026") between My
    /// Streak and the rider's FTP / Weight / W/kg box is gone, so that box and the calendar sit further left. The same
    /// screen otherwise, with the same name: unknown, the Clicks steered there.
    /// </summary>
    public static readonly MenuScreen HomeNoEvent = Home with
    {
        Probes = [P(1231 - HomeEventWidth, 223, 0x7A6210), .. HomeProbes],
        Targets = [.. Home.Targets.Select(t => t == HomeCalendar ? HomeCalendarNoEvent : t)],
        HoldZ = HomeCalendarNoEvent,
    };

    /// <summary>The home screen with its calendar somewhere else (an event of another width): all but the calendar works.</summary>
    public static readonly MenuScreen HomeOtherRow = Home with
    {
        Probes = HomeProbes,
        Targets = [.. Home.Targets.Where(t => t != HomeCalendar)],
        HoldZ = null,
    };

    /// <summary>Is this the home screen (whatever its row under the name shows)?</summary>
    public static bool IsHome(MenuScreen? s) => s?.Name == ScreenName.Home;

    /// <summary>The riding view: not a menu; long Y opens the pause menu with its Menu button.</summary>
    public static readonly MenuScreen Ride = new(ScreenName.Ride,
        [P(40, 1030, 0x3C5CD7), P(150, 1030, 0x3C5CD7), P(93, 1012, 0x3C5CD7), P(203, 1010, 0x39434F), P(267, 1010, 0x384351)],
        [],
        Main: T("Menu", 20, 1004, 145, 53),
        IsMenu: false);

    /// <summary>The first screen named <paramref name="name"/> (the device screen of a ride has two headers, one name), or null.</summary>
    public static MenuScreen? Named(string? name) => All.FirstOrDefault(s => s.Name == name);

    public static readonly IReadOnlyList<MenuScreen> All =
    [
        Loading, LoadingLogo, LoadingMap, Discard, WorkoutSummary, Summary, SummarySecondary, UnsavedRide, RideReward, LevelUp, Milestone, StreakIntro, MyStreak, Paused, CalendarPanel, Calendar, EventDetail, WorkoutDetail, FavoritesEmpty, WorkoutList, WorkoutCategories, Workouts,
        Events, EventsEmpty, ItemClaimed, Garage,
        Routes, Worlds, SettingsEquipment, Settings, NoDeviceFound, AvailableDevices, Login, SelectProfile, Devices, DevicesInRide, DevicesInRideCleanUp, Home, HomeNoEvent, HomeOtherRow, Ride,
    ];

    // How light or dark each UI element the finders look for is (measured on the screenshots): Rgb.IsWhite is every
    // channel at least the value, Rgb.IsDark every channel under it; the others say their comparison where used
    /// <summary>A planned workout's card above its icon (the day cell around is ~245), and beside and under it.</summary>
    const int CalendarCardPure = 250, CalendarCardWhite = 240;
    /// <summary>A card's icon: every channel at most this (or today's blue).</summary>
    const int CalendarIconMax = 110;
    const int WorkoutCardWhite = 246, WorldNameWhite = 249, EventCardWhite = 245, GarageCardWhite = 245;
    /// <summary>The "+" card's dark circle on the profile screen: every channel at most this.</summary>
    const int AddProfileMax = 0x60;
    /// <summary>The garage's open tab (dark), and an item option's button (lighter than the description in red or blue).</summary>
    const int GarageTabDark = 110, GarageOptionLight = 246;
    /// <summary>A found device's Pair pill (#3B4252), and the lines of the network port icon in its row.</summary>
    const int PairPillDark = 100, PortIconDark = 110;
    /// <summary>White icons and words inside a device tile: every channel above this.</summary>
    const int TileWordsOver = 240;

    /// <summary>The middle of a run (its first and last index averaged).</summary>
    static int Mid(int start, int length) => (start + start + length - 1) / 2;

    /// <summary>
    /// The runs of indices 0 to <paramref name="n"/> - 1 that pass <paramref name="hit"/>, gaps of up to
    /// <paramref name="gap"/> misses bridged, at least <paramref name="minLength"/> long: (start, length), in order.
    /// </summary>
    static List<(int Start, int Length)> Runs(int n, Func<int, bool> hit, int gap = 0, int minLength = 1)
    {
        var runs = new List<(int, int)>();
        int start = -1, last = -1;
        for (int i = 0; i <= n; i++)
        {
            if (i < n && hit(i))
            {
                if (start < 0) start = i;
                last = i;
                continue;
            }
            if (start >= 0 && (i == n || i - last > gap))
            {
                if (last - start + 1 >= minLength) runs.Add((start, last - start + 1));
                start = -1;
            }
        }
        return runs;
    }

    /// <summary>Planned workouts in the month view: a card with a dark icon in a day cell, a blue one on today's (4 full weeks are visible).</summary>
    static IReadOnlyList<MenuTarget> CalendarCards(ProbeReader r)
    {
        int[] colX = [60, 287, 513, 740, 966, 1193, 1419]; // left edges of the day cells
        var cards = new List<(int Row, int Col, Area Area)>();
        for (int c = 0; c < colX.Length; c++)
        {
            // down the column of the card icons: the top edge of a dark (today: blue) icon with white card just above it;
            // the rows move with the month arrows, so they are found, not assumed
            int x = colX[c] + 34;
            for (int y = 220; y < Height - 24; y += 2)
            {
                if (!Icon(r.Rgb(x, y, 1))) continue;
                // the card is pure white above it (the day cell around is ~245: a dark day number there is no card)
                if (!Rgb.IsWhite(r.Rgb(x, y - 14, 1), CalendarCardPure)) continue;
                // a ~26 px square on the card: white left of it, its solid left margin goes down, white under it (not
                // the top edge of today's blue cell, nor the blue strip under today's card)
                if (!Rgb.IsWhite(r.Rgb(x - 8, y + 12, 1), CalendarCardWhite) || !Icon(r.Rgb(x - 2, y + 20, 0))) continue;
                if (y + 34 < Height && !Rgb.IsWhite(r.Rgb(x, y + 32, 1), CalendarCardWhite)) continue;
                int top = y;
                while (top > y - 3 && Icon(r.Rgb(x, top - 1, 0))) top--;          // the exact top edge
                // the icon's top is 84 px into the cell, the card's 63; a card cut off by the bottom edge is pressed in
                // the part that shows (this week sits there after the month arrows)
                int cardTop = top - 21;
                cards.Add((top, c, new Area(colX[c] + 19, cardTop, 178, Math.Min(113, Height - 4 - cardTop))));
                y += 150;   // the next card is at least a row further down
            }
        }
        static bool Icon(int c) =>   // dark, or today's blue
            Rgb.Max(c) <= CalendarIconMax || (Rgb.R(c) <= 110 && Rgb.G(c) <= 130 && Rgb.B(c) >= 170);
        // named by row (top to bottom) and day of the week
        var rows = cards.Select(k => k.Row).Distinct().OrderBy(y => y).ToList();
        var merged = new List<int>();
        foreach (int y in rows) if (merged.Count == 0 || y - merged[^1] > 60) merged.Add(y);
        int RowOf(int y) => merged.FindLastIndex(m => m <= y + 60) + 1;
        return [.. cards.OrderBy(k => k.Row).ThenBy(k => k.Col).Select(k => new MenuTarget($"day {k.Col + 1} of row {RowOf(k.Row)}", k.Area))];
    }

    /// <summary>
    /// The day beside the calendar: its workouts are cards one under the other, each with its own Load (the second about
    /// 433 px below the first), in a list that scrolls. The orange Loads that show are found on the screen; the scroll
    /// strips are there only when there is more than one card or part of one (a single workout needs none).
    /// </summary>
    static IReadOnlyList<MenuTarget> DayWorkouts(ProbeReader r)
    {
        const int top = 100, loadX = 1700, gapX = 1574, cardX = 1300, firstCard = 127;
        var loads = new List<MenuTarget>();
        foreach (var (start, length) in Runs(Height - top, i => LoadOrange(r.Rgb(loadX, top + i, 1)), gap: 2, minLength: DayLoadMin))
        {
            // the white gap between Reschedule and Load beside it: an orange interval of the workout's chart has none
            if (length > DayLoadMax || !Rgb.IsWhite(r.Rgb(gapX, top + Mid(start, length), 1), CalendarCardPure)) continue;
            loads.Add(CalendarDayLoad with
            {
                Name = loads.Count == 0 ? CalendarDayLoad.Name : $"{CalendarDayLoad.Name} {loads.Count + 1}",
                Area = CalendarDayLoad.Area with { Y = top + start }, Confirm = true,
            });
        }
        // the cards' white left margin (a past day's is greyer, the panel around is light blue)
        var cards = Runs(Height - top, i => DayCard(r.Rgb(cardX, top + i, 1)), gap: 4, minLength: 30);
        bool more = cards.Count > 1
            || cards.Count == 1 && (Math.Abs(top + cards[0].Start - firstCard) > 8 || top + cards[0].Start + cards[0].Length > Height - 8);
        return [.. loads, CalendarNextDay, CalendarPreviousDay, .. more ? DayScroll : []];

        static bool LoadOrange(int c) => Rgb.R(c) >= 190 && Rgb.G(c) is >= 80 and <= 135 && Rgb.B(c) <= 95;
        static bool DayCard(int c) => Rgb.IsWhite(c, 230) && Rgb.B(c) - Rgb.R(c) <= 8;
    }

    /// <summary>How tall a day's Load is, a little either way.</summary>
    const int DayLoadMin = 52, DayLoadMax = 74;
    /// <summary>The day's list under its header (how far one notch moves it is not known yet).</summary>
    static readonly MenuTarget[] DayScroll =
    [
        new("scroll down", new Area(1292, 1052, 593, 24), Wheel: -6, WheelAt: new Area(1292, 560, 593, 80)),
        new("scroll up", new Area(1292, 100, 593, 16), Wheel: +6, WheelAt: new Area(1292, 560, 593, 80)),
    ];

    /// <summary>Visible workout cards: white boxes in the two rows of the grid (partly hidden ones count when at least 200 px show).</summary>
    static IReadOnlyList<MenuTarget> WorkoutCards(ProbeReader r)
    {
        var cards = new List<MenuTarget>();
        foreach (int top in new[] { 305, 642 })
        {
            var row = r.Row(top + 6, 30, 1890);
            foreach (var (start, length) in Runs(row.Length, i => Rgb.IsWhite(row[i], WorkoutCardWhite), minLength: 200))
                cards.Add(new MenuTarget($"card {cards.Count + 1}", new Area(30 + start, top, length, 310)));
        }
        return cards;
    }

    /// <summary>
    /// The profile screen's cards, left to right: each profile card by its blue Level bar (y 592–631; the row crosses
    /// "Level" and the number, so short gaps are bridged), the "+" card by its dark circle (y 466–550). The cards are
    /// centred as a group, so their places depend on how many there are. Nothing found: the one-profile layout.
    /// </summary>
    static IReadOnlyList<MenuTarget> ProfileCards(ProbeReader r)
    {
        static bool Blue(int c) => Math.Abs(Rgb.R(c) - 0x3C) <= 40 && Math.Abs(Rgb.G(c) - 0x5C) <= 40 && Math.Abs(Rgb.B(c) - 0xD7) <= 40;
        var cards = new List<(int Cx, bool Add)>();
        var level = r.Row(612, 0, Width);
        foreach (var (start, w) in Runs(level.Length, x => Blue(level[x]), gap: 70)) if (w >= 200) cards.Add((Mid(start, w), false));
        var circle = r.Row(490, 0, Width);
        foreach (var (start, w) in Runs(circle.Length, x => Rgb.Max(circle[x]) <= AddProfileMax, gap: 12))
            if (w is >= 50 and <= 100) cards.Add((Mid(start, w), true));
        if (!cards.Any(c => !c.Add)) cards.Add((763, false));
        var list = new List<MenuTarget>();
        int n = 0;
        foreach (var (cx, add) in cards.OrderBy(c => c.Cx))
            list.Add(add ? new MenuTarget("add profile", new Area(cx - 170, 217, 340, 563))
                         : new MenuTarget($"profile {++n}", new Area(cx - 177, 217, 355, 563)));
        return list;
    }

    /// <summary>
    /// The world carousel without OpenBikeControl: the cards (columns with white in the band of the name and the route
    /// count, under the picture), at least 200 px of them on screen, then the wheel to scroll it.
    /// </summary>
    static IReadOnlyList<MenuTarget> WorldCards(ProbeReader r)
    {
        var white = new bool[Width];
        for (int y = 686; y < 800; y += 3)
        {
            var row = r.Row(y, 0, Width);
            for (int x = 0; x < Width; x++)
                if (Rgb.IsWhite(row[x], WorldNameWhite)) white[x] = true;
        }
        var list = new List<MenuTarget>();
        foreach (var (start, length) in Runs(Width, x => white[x], minLength: 200))
            list.Add(new MenuTarget($"world {list.Count + 1}", new Area(start, 200, length, 600)));
        // wheel down moves the carousel on to the right (seen live)
        list.Add(new MenuTarget("scroll >", new Area(1860, 200, 56, 600), Wheel: -3, WheelAt: new Area(860, 420, 200, 60)));
        list.Add(new MenuTarget("< scroll", new Area(4, 200, 56, 600), Wheel: +3, WheelAt: new Area(860, 420, 200, 60)));
        return list;
    }

    /// <summary>
    /// A world's route list without OpenBikeControl: the cards (rows that are not the list's blue across the column;
    /// a click selects the route and shows its map), the wheel to scroll; Ride is the main button.
    /// </summary>
    static IReadOnlyList<MenuTarget> RouteCards(ProbeReader r)
    {
        static bool Blue(int c) => Rgb.R(c) <= 72 && Rgb.G(c) is >= 60 and <= 100 && Rgb.B(c) >= 165 && Rgb.B(c) - Rgb.R(c) >= 110;
        int[][] cols = [.. new[] { 110, 250, 374, 500, 640 }.Select(x => Column(r, x, 215, Height))];
        var list = new List<MenuTarget>();
        // a card: a row where not every column shows the list's blue
        foreach (var (start, length) in Runs(Height - 215, i => !cols.All(c => Blue(c[i])), minLength: 150))
            list.Add(new MenuTarget($"route {list.Count + 1}", new Area(79, 215 + start, 590, length)));
        list.Add(new MenuTarget("scroll down", new Area(79, 1062, 590, 14), Wheel: -4, WheelAt: new Area(274, 600, 200, 60)));
        list.Add(new MenuTarget("scroll up", new Area(79, 206, 590, 8), Wheel: +4, WheelAt: new Area(274, 600, 200, 60)));
        return list;
    }

    const int RouteListTop = 206, RouteFrameCorner = 7;

    /// <summary>
    /// The route card in MyWhoosh's yellow frame, or null. The frame's sides (x 51 and 696) lie outside the other cards
    /// (79 to 669), on the list's blue: nothing else is yellow on both at once. Its corners are round.
    /// </summary>
    static Area? FramedRoute(ProbeReader r)
    {
        static bool Yellow(int c) => Rgb.R(c) >= 215 && Rgb.G(c) is >= 165 and <= 225 && Rgb.B(c) <= 130;
        int[][] left = [.. Enumerable.Range(49, 5).Select(x => Column(r, x, RouteListTop, Height))];
        int[][] right = [.. Enumerable.Range(693, 6).Select(x => Column(r, x, RouteListTop, Height))];
        var sides = Runs(Height - RouteListTop, i => left.Any(c => Yellow(c[i])) && right.Any(c => Yellow(c[i])), gap: 8, minLength: 200);
        if (sides.Count == 0) return null;
        var (start, length) = sides.MaxBy(s => s.Length);
        return new Area(51, RouteListTop + start - RouteFrameCorner, 645, length + 2 * RouteFrameCorner);
    }

    /// <summary>
    /// The route on the right is the one on the framed card: its name there (dark, at the top) and on the card (white)
    /// are written in the same size, so they are laid over each other. On the screenshots 98 % of the letters' pixels
    /// meet for the same route, 58 % for another. A longer name that starts the same leaves white past the title's end.
    /// </summary>
    static bool ShowsRoute(ProbeReader r, Area card)
    {
        const int x0 = 775, x1 = 1435, y0 = 138, rows = 52;   // the name on the right
        const int left = 708, middle = 254;                   // the same letter on the card: 708 px to the left, 254 px less one card's middle down
        const int cardEnd = 560;                              // (then the frame's arrow)
        var title = new List<(int X, int Y)>();
        for (int y = 0; y < rows; y++)
        {
            var row = r.Row(y0 + y, x0, x1);
            for (int x = 0; x < row.Length; x++)
                if (Rgb.IsDark(row[x], 110)) title.Add((x, y));
        }
        if (title.Count < 200) return false;
        int end = title.Max(p => p.X);
        int top = y0 + card.Cy - middle;
        const int slack = 3;                                  // the frame's middle is found to a pixel or two
        var white = new int[rows + 2 * slack][];
        for (int y = 0; y < white.Length; y++) white[y] = r.Row(top + y - slack, x0 - left - slack, x1 - left + slack);
        bool White(int x, int y) => Rgb.IsWhite(white[y + slack][x + slack], 215);
        for (int dy = -slack; dy <= slack; dy++)
            for (int dx = -slack; dx <= slack; dx++)
            {
                if (title.Count(p => White(p.X + dx, p.Y + dy)) < 0.85 * title.Count) continue;
                int past = 0;
                for (int y = 0; y < rows; y++)
                    for (int x = end + 12; x < cardEnd; x++)
                        if (White(x, y)) past++;
                return past <= 0.05 * title.Count;
            }
        return false;
    }

    /// <summary>Runs of "card" pixels down the column at <paramref name="x"/> from y0 to y1 (min length), as (top, height).</summary>
    static List<(int Top, int Height)> RunsDown(ProbeReader r, int x, int y0, int y1, Func<int, bool> isCard, int minLength)
    {
        var column = Column(r, x, y0, y1);
        return [.. Runs(column.Length, i => isCard(column[i]), minLength: minLength).Select(run => (y0 + run.Start, run.Length))];
    }

    static int[] Column(ProbeReader r, int x, int y0, int y1)
    {
        var col = new int[y1 - y0];
        for (int y = y0; y < y1; y++) col[y - y0] = r.Rgb(x, y, 0);
        return col;
    }

    /// <summary>Events in the list: white cards down the right edge of the list (x 1828).</summary>
    static IReadOnlyList<MenuTarget> EventRows(ProbeReader r)
    {
        var rows = RunsDown(r, 1828, 240, 1045, c => Rgb.IsWhite(c, EventCardWhite), 100);
        return rows.Select((row, i) => new MenuTarget($"event {i + 1}", new Area(624, row.Top, 1212, row.Height))).ToList();
    }

    /// <summary>Garage items: white (owned) or bluish grey (locked) cards in two columns, on a neutral grey background.</summary>
    static IReadOnlyList<MenuTarget> GarageCards(ProbeReader r)
    {
        // white (owned), or bluish grey (locked)
        static bool Card(int c) => Rgb.IsWhite(c, GarageCardWhite) || (Rgb.B(c) - Rgb.R(c) > 10 && Rgb.Min(c) > 195);
        var cards = new List<MenuTarget>();
        var cols = new[] { (X: 37, W: 258, Scan: 52), (X: 309, W: 256, Scan: 324) }; // scan inside the yellow frame of the chosen card
        var perCol = cols.Select(c => RunsDown(r, c.Scan, 232, 930, Card, 110)).ToList(); // partly shown cards count too
        int rowsCount = perCol.Max(p => p.Count);
        for (int row = 0; row < rowsCount; row++)
            for (int c = 0; c < cols.Length; c++)
                if (row < perCol[c].Count)
                    // (only "+" shows an item: clicked as the frame passed over it, the right column's card took the choice
                    // on the way from the left column to Equip, and a left one could not be put on)
                    cards.Add(new MenuTarget($"item {cards.Count + 1}", new Area(cols[c].X, perCol[c][row].Top, cols[c].W, perCol[c][row].Height)));
        return cards;
    }

    /// <summary>Garage: the cards, the parts of the open tab along the bottom, and Unlock when the item can be bought.</summary>
    static IReadOnlyList<MenuTarget> GarageDynamic(ProbeReader r)
    {
        var list = new List<MenuTarget>(GarageCards(r));
        // the open tab is dark: Avatar, Apparel, else Bike
        string[] parts = Rgb.IsDark(r.Rgb(855, 70), GarageTabDark) ? ["Head", "Hair", "Facial Hair"]
            : Rgb.IsDark(r.Rgb(1052, 70), GarageTabDark) ? ["Jersey", "Head gear", "Shoes", "Socks", "Gloves", "Eyewear"]
            : ["Frame", "Wheelset"];
        double w = (1530 - 33) / (double)parts.Length;
        for (int i = 0; i < parts.Length; i++)
            list.Add(new MenuTarget(parts[i], new Area((int)Math.Round(33 + i * w), 970, (int)Math.Round(w), 80), Twice: true));
        // options of the item (sock length): three buttons in the description when shown
        var options = new[] { (X: 618, Name: "long"), (X: 765, Name: "medium"), (X: 910, Name: "short") };
        foreach (var o in options)
            if (r.Rgb(o.X + 68, 500, 2) is var c && Math.Min(Rgb.R(c), Rgb.B(c)) < GarageOptionLight)
                list.Add(new MenuTarget(o.Name, new Area(o.X, 478, 137, 100)));
        // the button in the description: blue Unlock (buys the item: a second press is needed) or, for an item already
        // bought that is not on, yellow Equip (puts it on)
        int button = r.Rgb(650, 858);
        int red = Rgb.R(button), green = Rgb.G(button), blue = Rgb.B(button);
        // (for the arrows the button is the whole description: from the top cards A went to the Bike tab instead)
        var description = new Area(600, 165, 470, 760);
        var place = new Area(624, 820, 417, 76);   // one button, Unlock or Equip
        if (blue > 190 && red < 90)
            list.Add(new MenuTarget("Unlock", place, Confirm: true, NavArea: description));
        else if (red > 200 && green > 160 && blue < 110)
            list.Add(new MenuTarget("Equip", place, NavArea: description));
        return list;
    }

    /// <summary>
    /// The Pair buttons of the devices MyWhoosh found (dark pills at x≈1463, one per row); a device on the network (the bridge itself, DirCon) is named "… LAN": its
    /// row starts with the network port icon, a dark rounded square outline with solid top and bottom edges (a
    /// Bluetooth or ANT+ icon has no long horizontal lines).
    /// </summary>
    static IReadOnlyList<MenuTarget> PairButtons(ProbeReader r)
    {
        var found = new List<MenuTarget>();
        for (int y = 260; y < 940 && found.Count < 6; y += 6)
        {
            if (!Rgb.IsDark(r.Rgb(1463, y, 1), PairPillDark)) continue;
            // the pill's top is about at y; the icon's edges run at y+13..y+20 and y+48..y+58, x 356..396
            int Run(int iy)   // the longest dark run along the row
            {
                var row = r.Row(iy, 345, 405);
                return Runs(row.Length, i => Rgb.IsDark(row[i], PortIconDark)).Select(run => run.Length).DefaultIfEmpty(0).Max();
            }
            bool top = Enumerable.Range(0, 6).Any(k => Run(y + 10 + 2 * k) >= 24);
            bool bottom = Enumerable.Range(0, 8).Any(k => Run(y + 44 + 2 * k) >= 24);
            string lan = top && bottom ? " LAN" : "";
            found.Add(new MenuTarget($"Pair {found.Count + 1}{lan}", new Area(1332, y - 6, 262, 80)));
            y += 80;
        }
        return found;
    }

    /// <summary>Tiles of the device screen in the layouts seen so far (their top left corners); others are "device N".</summary>
    static readonly (string Name, int X, int Y)[] KnownTiles =
    [
        (TileName.Trainer, 406, 244), (TileName.SecondaryPower, 1006, 244), (TileName.HeartRate, 214, 556), (TileName.Cadence, 592, 556),
        (TileName.SpeedControl, 970, 556), (TileName.Steering, 1348, 556), (TileName.PowerSource, 376, 340), (TileName.SpeedSensor, 976, 340),
    ];

    /// <summary>
    /// The sensor tiles of the device screen: coloured blocks on the light grey page (white icons and words inside them
    /// count as page, so they leave holes, not bridges), at least 240×160, in reading order, with their state.
    /// </summary>
    public static IReadOnlyList<DeviceTile> FindDeviceTiles(ProbeReader r)
    {
        const int X0 = 100, X1 = 1820, Y0 = 160, Y1 = 900, Step = 6;
        int nx = (X1 - X0) / Step, ny = (Y1 - Y0) / Step;
        var tile = new bool[nx, ny];
        for (int j = 0; j < ny; j++)
        {
            var row = r.Row(Y0 + j * Step, X0, X1);
            for (int i = 0; i < nx; i++)
            {
                int c = row[i * Step];
                bool white = Rgb.Min(c) > TileWordsOver;
                // not the page's light grey #F3F4F6
                tile[i, j] = !white && Math.Abs(Rgb.R(c) - 0xF3) + Math.Abs(Rgb.G(c) - 0xF4) + Math.Abs(Rgb.B(c) - 0xF6) > 30;
            }
        }
        var seen = new bool[nx, ny];
        var boxes = new List<Area>();
        var stack = new Stack<(int, int)>();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                if (!tile[i, j] || seen[i, j]) continue;
                int minI = i, maxI = i, minJ = j, maxJ = j;
                seen[i, j] = true;
                stack.Push((i, j));
                while (stack.Count > 0)
                {
                    var (a, b) = stack.Pop();
                    minI = Math.Min(minI, a); maxI = Math.Max(maxI, a); minJ = Math.Min(minJ, b); maxJ = Math.Max(maxJ, b);
                    foreach (var (u, v) in new[] { (a + 1, b), (a - 1, b), (a, b + 1), (a, b - 1) })
                        if (u >= 0 && v >= 0 && u < nx && v < ny && tile[u, v] && !seen[u, v]) { seen[u, v] = true; stack.Push((u, v)); }
                }
                var box = new Area(X0 + minI * Step, Y0 + minJ * Step, (maxI - minI + 1) * Step, (maxJ - minJ + 1) * Step);
                if (box.W >= 240 && box.H >= 160) boxes.Add(box);
            }

        var found = new List<DeviceTile>();
        int unknown = 0;
        foreach (var box in boxes.OrderBy(b => b.Y / 100).ThenBy(b => b.X))
        {
            var known = KnownTiles.FirstOrDefault(k => Math.Abs(k.X - box.X) <= 40 && Math.Abs(k.Y - box.Y) <= 40);
            string name = known.Name ?? $"{TileName.OtherPrefix}{++unknown}";
            // the colour where tiles have no icon or words: top left, middle left, middle right; the majority wins
            var states = new[] { (0.12, 0.12), (0.12, 0.5), (0.88, 0.5) }
                .Select(p => StateOf(r.Rgb(box.X + (int)(box.W * p.Item1), box.Y + (int)(box.H * p.Item2), 2)))
                .GroupBy(s => s).OrderByDescending(g => g.Count()).First();
            found.Add(new DeviceTile(name, box, states.Count() >= 2 ? states.Key : TileState.Unknown));
        }
        return found;
    }

    static TileState StateOf(int c)
    {
        int r = Rgb.R(c), g = Rgb.G(c), b = Rgb.B(c);
        if (b > 170 && r < 100 && g < 130) return TileState.Unconnected;                 // #3A58D2
        if (r > 200 && g > 205 && b > 235 && b - r > 12) return TileState.Optional;      // #DDE3F9
        if (g > r + 40 && g > b + 20) return TileState.Connected;                        // #3E9A51
        if (r > g + 30 && b > g + 60) return TileState.On;                               // #704ABB
        return TileState.Unknown;
    }
}
