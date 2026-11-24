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
/// </summary>
public sealed record MenuTarget(string Name, Area Area, bool Confirm = false, ObcPress? Obc = null, SliderMove? Slider = null,
    int? Wheel = null, Area? WheelAt = null);

/// <summary>Screens where MyWhoosh shows its own focus and moves it with OpenBikeControl buttons.</summary>
public sealed record ObcNav(byte Next, byte Prev, byte Select);

/// <summary>A colour that identifies a screen: the 7×7 average around (X, Y) in reference pixels, ± the tolerance.</summary>
public readonly record struct Probe(int X, int Y, int Rgb);

/// <summary>
/// A MyWhoosh screen: how to recognise it and what the Click buttons do on it. Targets are in the order "+" walks
/// through them; <see cref="Back"/> is what Z clicks, <see cref="Main"/> what Y clicks. <see cref="Dynamic"/> finds
/// targets that move (calendar cards, found devices). <see cref="IsMenu"/> is false for the riding view.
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
    MenuTarget? HoldB = null)
{
    /// <summary>The target a held letter clicks (holding Y: the main button), or null.</summary>
    public MenuTarget? Hold(MenuKey key) => key switch
    {
        MenuKey.Main => Main, MenuKey.HoldZ => HoldZ, MenuKey.HoldA => HoldA, MenuKey.HoldB => HoldB, _ => null,
    };
}

/// <summary>
/// MyWhoosh 6.3 screens, mapped on 2026-11-24 at 1920×1080 (PLAN.md, "Карта меню"); the probes were checked against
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

    // Shared targets first: static fields are initialised in the order they are written.
    /// <summary>The round back arrow in the top left corner (most screens).</summary>
    static readonly MenuTarget BackArrow = T("back", 0, 0, 120, 120);
    static readonly MenuTarget SettingsCancel = T("Cancel", 1246, 964, 286, 82);
    static readonly MenuTarget SettingsSave = T("Save", 1578, 964, 285, 82);

    /// <summary>A question with No / Yes ("Discard Ride?", "OpenBikeControl instance found…"): Z = No, Y is left free.</summary>
    public static readonly MenuScreen Discard = new("yes / no",
        [P(1716, 817, 0xB1B3B6), P(1300, 817, 0xFFFFFF), P(215, 405, 0xEEDA8D), P(40, 300, 0xFFFFFF)],
        [T("No", 1237, 777, 286, 80), T("Yes", 1573, 777, 287, 80)],
        Back: T("No", 1237, 777, 286, 80));

    public static readonly MenuScreen Summary = new("ride summary",
        [P(1400, 918, 0x5E5D49), P(960, 918, 0x9DA3AF), P(1839, 162, 0x404D5E), P(40, 150, 0xF3F4F6)],
        [T("Upload", 1296, 879, 423, 78), T("Discard", 850, 879, 424, 78)],
        Main: T("Upload", 1296, 879, 423, 78));

    public static readonly MenuScreen Paused = new("paused",
        [P(1500, 890, 0x5E5F53), P(1132, 860, 0xF3F4F6), P(40, 150, 0xE1E3EA), P(1800, 150, 0xF2F2F4)],
        [T("Resume Ride", 1395, 850, 423, 80), T("End Ride", 920, 850, 424, 80),
         T("devices", 1597, 142, 79, 79), T("settings", 1693, 142, 79, 79)],
        Back: T("Resume Ride", 1395, 850, 423, 80),
        Main: T("Resume Ride", 1395, 850, 423, 80));

    public static readonly MenuScreen CalendarPanel = new("calendar day",
        [P(30, 30, 0x3B4254), P(1700, 900, 0xD1E8F0), P(1371, 59, 0xA7ACB1), P(1805, 59, 0xA4A7AB)],
        [T("Load", 1580, 447, 289, 63), T("next day", 1778, 32, 55, 55), T("previous day", 1344, 32, 56, 55)],
        Back: BackArrow,
        Main: T("Load", 1580, 447, 289, 63));

    public static readonly MenuScreen Calendar = new("calendar",
        [P(30, 30, 0x3B4254), P(950, 70, 0x89939E), P(400, 200, 0x3B5AD2), P(1750, 200, 0x7288D9)],
        [T("next month (down arrow)", 715, 42, 56, 56), T("previous month (up arrow)", 1205, 42, 56, 56)],
        Back: BackArrow,
        Dynamic: CalendarCards);

    public static readonly MenuScreen WorkoutDetail = new("workout",
        [P(30, 30, 0x3B4254), P(1600, 1015, 0x45504A), P(760, 1015, 0xC8CDD1), P(300, 1000, 0x1CA7E0)],
        [T("Load", 1485, 975, 399, 80), T("ERG", 1192, 891, 110, 59), T("FTP +", 1002, 891, 59, 59),
         T("FTP -", 802, 891, 59, 59), T("Schedule", 700, 975, 320, 80)],
        Back: BackArrow,
        Main: T("Load", 1485, 975, 399, 80));

    /// <summary>
    /// A grid of workout cards (all workouts, a category, favourites) that scrolls sideways. The mouse does not scroll
    /// it; MyWhoosh scrolls it to follow its own (invisible) focus, so the scroll items press OpenBikeControl left/right.
    /// The visible cards are found on the screen (<see cref="WorkoutCards"/>).
    /// </summary>
    public static readonly MenuScreen WorkoutList = new("workout list",
        [P(30, 30, 0x3B4254), P(1100, 180, 0xE3E3E3), P(90, 180, 0xBABCC0), P(330, 450, 0xFFFFFF)],
        [new("scroll >", new Area(1856, 305, 60, 648), Obc: new ObcPress(0x13, 3)),
         new("< scroll", new Area(4, 305, 60, 648), Obc: new ObcPress(0x12, 3))],
        Back: BackArrow,
        Dynamic: WorkoutCards);

    public static readonly MenuScreen WorkoutCategories = new("workout categories",
        [P(30, 30, 0x3B4254), P(290, 450, 0x8C6DB1), P(735, 450, 0x34C17D), P(1630, 450, 0xF8B30D)],
        [T("Beginner", 70, 290, 439, 294), T("Fast Fitness", 520, 290, 434, 294), T("Anaerobic", 965, 290, 433, 294),
         T("Sprint", 1410, 290, 434, 294), T("Under 35 min", 70, 596, 439, 294), T("Testing", 520, 596, 434, 294),
         T("Endurance", 965, 596, 433, 294), T("Sweet Spot", 1410, 596, 434, 294)],
        Back: BackArrow);

    public static readonly MenuScreen Workouts = new("workouts",
        [P(30, 30, 0x3B4254), P(300, 400, 0xFEC91A), P(745, 600, 0xFCFCFB), P(1605, 600, 0x535854)],
        [T("ALL Workouts", 968, 593, 412, 377), T("Categories", 108, 593, 413, 377), T("Favorite", 108, 198, 413, 378),
         T("Smart Workout", 538, 198, 413, 772), T("Video", 968, 198, 412, 378), T("Workout Creator", 1398, 198, 413, 772)],
        Back: BackArrow,
        Main: T("ALL Workouts", 968, 593, 412, 377));

    public static readonly MenuScreen Routes = new("routes",
        [P(30, 30, 0x3B4254), P(650, 150, 0xCCD2E3), P(1600, 1024, 0x827445), P(700, 1000, 0x3554C8)],
        [],
        Back: BackArrow,
        Main: T("Ride", 1530, 990, 360, 70),
        Obc: new ObcNav(Next: 0x11, Prev: 0x10, Select: 0x14));

    public static readonly MenuScreen Worlds = new("worlds",
        [P(30, 30, 0x3B4254), P(1000, 900, 0xA5ACB0), P(1060, 900, 0xECECEC), P(960, 960, 0xF2F3F5)],
        [],
        Back: BackArrow,
        Obc: new ObcNav(Next: 0x13, Prev: 0x12, Select: 0x14));

    public static readonly MenuScreen SettingsEquipment = new("settings: equipment",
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
        Back: SettingsCancel, Main: SettingsSave);

    public static readonly MenuScreen Settings = new("settings",
        [P(67, 51, 0xCDD6D9), P(174, 142, 0x8F7B38), P(800, 1005, 0x585B48), P(1720, 1005, 0xAE993A)],
        SettingsTargets(), Back: SettingsCancel, Main: SettingsSave);

    static MenuTarget[] SettingsTargets() =>
    [
        T("General", 44, 120, 260, 46), T("Equipment", 305, 120, 260, 46), T("Sound", 568, 120, 260, 46),
        T("Classic Trainer", 830, 120, 260, 46), T("Graphics", 1091, 120, 260, 46), T("Privacy", 1352, 120, 260, 46),
        T("Devices", 1615, 120, 260, 46), SettingsCancel, SettingsSave,
        // MyWhoosh closes at once, without asking: the bridge wants a second press
        T("close MyWhoosh", 1584, 19, 63, 64, confirm: true),
    ];

    public static readonly MenuScreen AvailableDevices = new("available devices",
        [P(87, 80, 0x89919F), P(1281, 80, 0xF3F4F6), P(88, 1006, 0xA9ADB1), P(1711, 80, 0x395BD5)],
        [],
        Back: T("back", 49, 967, 80, 79),
        Dynamic: PairButtons);

    /// <summary>Events: tabs, the featured carousel, and the list of events (found on the screen, scrolls with the wheel).</summary>
    public static readonly MenuScreen Events = new("events",
        [P(30, 30, 0x3B4254), P(90, 1003, 0x80878E), P(532, 1003, 0x989FA5), P(1440, 95, 0xFDFDFB)],
        [
            T("Upcoming", 460, 37, 248, 65), T("Live", 710, 37, 250, 65), T("Group Workout", 962, 37, 247, 65), T("My Events", 1211, 37, 247, 65),
            T("date", 52, 159, 519, 69), T("featured", 52, 259, 519, 671), T("featured <", 60, 975, 60, 60), T("featured >", 501, 975, 60, 60),
            new("scroll down", new Area(624, 1012, 1212, 36), Wheel: -6, WheelAt: new Area(624, 600, 1212, 80)),
            new("scroll up", new Area(624, 236, 1212, 16), Wheel: +6, WheelAt: new Area(624, 600, 1212, 80)),
        ],
        Back: BackArrow,
        Dynamic: EventRows);

    /// <summary>An event: Participate (the main button) or Watch.</summary>
    public static readonly MenuScreen EventDetail = new("event",
        [P(30, 30, 0x3B4254), P(1703, 1000, 0x374350), P(1368, 1000, 0xFFFFFF), P(650, 150, 0x3A5AD5)],
        [T("Participate", 1545, 970, 318, 80), T("Watch", 1212, 970, 316, 80)],
        Back: BackArrow,
        Main: T("Participate", 1545, 970, 318, 80));

    /// <summary>Garage: tabs, the item cards (found on the screen, scroll with the wheel), Frame / Wheelset, Done.</summary>
    public static readonly MenuScreen Garage = new("garage",
        [P(30, 30, 0x3B4254), P(1600, 1010, 0x3B4254), P(900, 45, 0xFFFFFE), P(590, 620, 0xEBEBEB)],
        [
            T("Bike", 640, 37, 197, 68), T("Avatar", 838, 37, 200, 68), T("Apparel", 1040, 37, 200, 68), T("filter", 31, 156, 545, 60),
            T("Frame", 33, 970, 747, 80), T("Wheelset", 781, 970, 749, 80), T("Done", 1567, 970, 320, 80),
            new("scroll down", new Area(37, 922, 528, 16), Wheel: -8, WheelAt: new Area(37, 560, 528, 80)),
            new("scroll up", new Area(37, 226, 528, 12), Wheel: +8, WheelAt: new Area(37, 560, 528, 80)),
        ],
        Back: BackArrow,
        Main: T("Done", 1567, 970, 320, 80),
        Dynamic: GarageCards);

    /// <summary>MyWhoosh's search found nothing: Skip (back to the devices) or Re-Scan.</summary>
    public static readonly MenuScreen NoDeviceFound = new("no device found",
        [P(1620, 960, 0x394351), P(1840, 980, 0x3B4254), P(1275, 365, 0xA4D8EC), P(1566, 688, 0x2AAADF)],
        [T("Skip", 1248, 940, 279, 80), T("Re-Scan", 1582, 940, 278, 80)],
        Back: T("Skip", 1248, 940, 279, 80));

    /// <summary>After MyWhoosh starts: the profile card (Y enters it) and the power button.</summary>
    public static readonly MenuScreen SelectProfile = new("select profile",
        [P(82, 65, 0x6A737E), P(1523, 64, 0xBCBEC1), P(660, 612, 0x3B5BD5), P(1732, 64, 0xD1D4D7)],
        [T("profile", 586, 217, 355, 563), T("close MyWhoosh", 1485, 27, 78, 78, confirm: true)],
        Main: T("profile", 586, 217, 355, 563));

    public static readonly MenuScreen Devices = new("devices",
        [P(87, 80, 0x89919F), P(1281, 80, 0x546CCC), P(1711, 80, 0x6D7F9B), P(1821, 80, 0xFEFDFA)],
        [T("trainer", 402, 243, 571, 297), T("secondary power", 1005, 243, 511, 297), T("heart rate", 210, 555, 367, 252),
         T("cadence", 592, 555, 368, 252), T("speed / control", 970, 555, 368, 252), T("steering", 1348, 555, 366, 252),
         T("Ride", 1473, 970, 397, 80)],
        Back: T("Ride", 1473, 970, 397, 80),
        Main: T("Ride", 1473, 970, 397, 80));

    public static readonly MenuScreen Home = new("home",
        [P(1231, 223, 0x7A6210), P(750, 640, 0xFACF35), P(1820, 69, 0xFEFDFD), P(1060, 69, 0xFFFFFF)],
        [T("Free Ride", 75, 615, 294, 309), T("Workout", 705, 285, 293, 309), T("calendar", 1197, 189, 71, 71),
         T("devices", 1520, 37, 133, 65), T("settings", 1785, 35, 69, 69), T("Events", 75, 285, 609, 309),
         T("Live Coach", 1021, 285, 293, 309), T("MyBunch", 390, 615, 294, 309), T("Training Plans", 705, 615, 293, 143),
         T("Arcade", 705, 780, 293, 144), T("Garage", 1021, 615, 293, 309)],
        Main: T("Free Ride", 75, 615, 294, 309),
        // quick ways out of the home screen: hold Z calendar, A workouts, B settings (Y: Free Ride)
        HoldZ: T("calendar", 1197, 189, 71, 71), HoldA: T("Workout", 705, 285, 293, 309), HoldB: T("settings", 1785, 35, 69, 69));

    /// <summary>The riding view: not a menu; long Y opens the pause menu with its Menu button.</summary>
    public static readonly MenuScreen Ride = new("ride",
        [P(40, 1030, 0x3C5CD7), P(150, 1030, 0x3C5CD7), P(93, 1012, 0x3C5CD7), P(203, 1010, 0x39434F), P(267, 1010, 0x384351)],
        [],
        Main: T("Menu", 20, 1004, 145, 53),
        IsMenu: false);

    public static readonly IReadOnlyList<MenuScreen> All =
    [
        Discard, Summary, Paused, CalendarPanel, Calendar, EventDetail, WorkoutDetail, WorkoutList, WorkoutCategories, Workouts,
        Events, Garage,
        Routes, Worlds, SettingsEquipment, Settings, NoDeviceFound, AvailableDevices, SelectProfile, Devices, Home, Ride,
    ];

    /// <summary>Planned workouts in the month view: a card with a dark icon in a day cell (4 full weeks are visible).</summary>
    static IReadOnlyList<MenuTarget> CalendarCards(ProbeReader r)
    {
        int[] colX = [60, 287, 513, 740, 966, 1193, 1419]; // left edges of the day cells
        int[] rowY = [344, 549, 755, 960];                   // top edges of the full-week rows
        var cards = new List<MenuTarget>();
        foreach (int y in rowY)
            for (int c = 0; c < colX.Length; c++)
            {
                if (y + 176 > Height) continue;
                // the card's icon: a dark square (white bars inside) whose top left corner is 34, 86 px into the cell
                int rgb = r.Rgb(colX[c] + 34, y + 86, 1);
                if (Math.Max((rgb >> 16) & 0xFF, Math.Max((rgb >> 8) & 0xFF, rgb & 0xFF)) > 110) continue;
                // ...on a white card (just above the icon)
                int card = r.Rgb(colX[c] + 34, y + 72, 1);
                if (Math.Min((card >> 16) & 0xFF, Math.Min((card >> 8) & 0xFF, card & 0xFF)) < 200) continue;
                cards.Add(new MenuTarget($"day {c + 1} of row {Array.IndexOf(rowY, y) + 1}", new Area(colX[c] + 19, y + 63, 178, 113)));
            }
        return cards;
    }

    /// <summary>Visible workout cards: white boxes in the two rows of the grid (partly hidden ones count when at least 200 px show).</summary>
    static IReadOnlyList<MenuTarget> WorkoutCards(ProbeReader r)
    {
        var cards = new List<MenuTarget>();
        foreach (int top in new[] { 305, 642 })
        {
            var row = r.Row(top + 6, 30, 1890);
            int start = -1;
            for (int i = 0; i <= row.Length; i++)
            {
                bool white = i < row.Length && Math.Min((row[i] >> 16) & 0xFF, Math.Min((row[i] >> 8) & 0xFF, row[i] & 0xFF)) >= 246;
                if (white && start < 0) start = i;
                if (white || start < 0) continue;
                if (i - start >= 200) cards.Add(new MenuTarget($"card {cards.Count + 1}", new Area(30 + start, top, i - start, 310)));
                start = -1;
            }
        }
        return cards;
    }

    /// <summary>Runs of "card" pixels down a column (min length), as (top, height).</summary>
    static List<(int Top, int Height)> Runs(int[] column, int y0, Func<int, bool> isCard, int minLength)
    {
        var runs = new List<(int, int)>();
        int start = -1;
        for (int i = 0; i <= column.Length; i++)
        {
            bool card = i < column.Length && isCard(column[i]);
            if (card && start < 0) start = i;
            if (card || start < 0) continue;
            if (i - start >= minLength) runs.Add((y0 + start, i - start));
            start = -1;
        }
        return runs;
    }

    static int[] Column(ProbeReader r, int x, int y0, int y1)
    {
        var col = new int[y1 - y0];
        for (int y = y0; y < y1; y++) col[y - y0] = r.Rgb(x, y, 0);
        return col;
    }

    static bool White(int c) => Math.Min((c >> 16) & 0xFF, Math.Min((c >> 8) & 0xFF, c & 0xFF)) >= 245;

    /// <summary>Events in the list: white cards down the right edge of the list (x 1828).</summary>
    static IReadOnlyList<MenuTarget> EventRows(ProbeReader r)
    {
        var rows = Runs(Column(r, 1828, 240, 1045), 240, White, 100);
        return rows.Select((row, i) => new MenuTarget($"event {i + 1}", new Area(624, row.Top, 1212, row.Height))).ToList();
    }

    /// <summary>Garage items: white (owned) or bluish grey (locked) cards in two columns, on a neutral grey background.</summary>
    static IReadOnlyList<MenuTarget> GarageCards(ProbeReader r)
    {
        static bool Card(int c)
        {
            int red = (c >> 16) & 0xFF, b = c & 0xFF, min = Math.Min(red, Math.Min((c >> 8) & 0xFF, b));
            return min >= 245 || (b - red > 10 && min > 195);
        }
        var cards = new List<MenuTarget>();
        var cols = new[] { (X: 37, W: 258, Scan: 45), (X: 309, W: 256, Scan: 317) };
        var perCol = cols.Select(c => Runs(Column(r, c.Scan, 232, 930), 232, Card, 110)).ToList(); // partly shown cards count too
        int rowsCount = perCol.Max(p => p.Count);
        for (int row = 0; row < rowsCount; row++)
            for (int c = 0; c < cols.Length; c++)
                if (row < perCol[c].Count)
                    cards.Add(new MenuTarget($"item {cards.Count + 1}", new Area(cols[c].X, perCol[c][row].Top, cols[c].W, perCol[c][row].Height)));
        return cards;
    }

    /// <summary>"Pair" buttons of the devices MyWhoosh found: dark pills at x≈1463, one per row.</summary>
    static IReadOnlyList<MenuTarget> PairButtons(ProbeReader r)
    {
        var found = new List<MenuTarget>();
        for (int y = 260; y < 940 && found.Count < 6; y += 6)
        {
            int rgb = r.Rgb(1463, y, 1);
            bool dark = Math.Max((rgb >> 16) & 0xFF, Math.Max((rgb >> 8) & 0xFF, rgb & 0xFF)) < 100; // pill #3B4252
            if (!dark) continue;
            found.Add(new MenuTarget($"Pair {found.Count + 1}", new Area(1332, y - 6, 262, 80)));
            y += 80;
        }
        return found;
    }
}
