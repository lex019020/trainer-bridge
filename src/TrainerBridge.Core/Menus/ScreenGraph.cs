using static TrainerBridge.Core.Menus.ScreenName;

namespace TrainerBridge.Core.Menus;

/// <summary>A screen the bridge saw: since when, and what was pressed to get there (null: MyWhoosh went there itself).</summary>
public sealed record ScreenVisit(string Screen, DateTime Utc, string? Via);

/// <summary>
/// An edge of the screen graph: on screen <see cref="From"/>, pressing an item whose name matches <see cref="Via"/>
/// leads to one of <see cref="To"/>. Via is a name, several names split by '|', a prefix ending in '*', or "*" for any
/// item of the screen (edges are tried in order: the specific ones first). <see cref="Slow"/>: a loading screen or an
/// upload comes first (the bridge waits longer and does not mind unknown screens meanwhile).
/// </summary>
public sealed record ScreenEdge(string From, string Via, string[] To, bool Slow = false)
{
    public bool Matches(string from, string via) =>
        From == from && Via.Split('|').Any(p => p == "*" || (p.EndsWith('*')
            ? via.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase)
            : via.Equals(p, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// How MyWhoosh's screens lead to each other (seen on MyWhoosh 6.3, 2026-11). The navigator uses it to know what to
/// expect after a press: it prefers an expected screen when probes match more than one, and logs (with a screenshot)
/// when a press leads somewhere else or to a screen it does not know, so new layouts show up at once.
/// Screen names are <see cref="MenuScreen.Name"/> (<see cref="ScreenName"/>); "select" is MyWhoosh's own focus pressed
/// with OpenBikeControl.
/// </summary>
public static class ScreenGraph
{
    /// <summary>The "screen" after MyWhoosh closed itself.</summary>
    public const string Closed = "(MyWhoosh closed)";

    const string Tiles = TileName.Trainer + "|" + TileName.SecondaryPower + "|" + TileName.HeartRate + "|" + TileName.Cadence
        + "|" + TileName.SpeedControl + "|" + TileName.Steering + "|" + TileName.PowerSource + "|" + TileName.SpeedSensor
        + "|" + TileName.OtherPrefix + "*";
    static readonly string[] AnyDevices = [Devices, DevicesInRide];
    static readonly string[] Summaries = [RideSummary, RideSummarySecondary, UnsavedRide];
    /// <summary>MyWhoosh's loading screens (they come and go by themselves between a press and what it leads to).</summary>
    static readonly string[] Loadings = [Loading, LoadingLogo, LoadingMap];

    public static readonly IReadOnlyList<ScreenEdge> Edges =
    [
        // start: profile, devices
        new(SelectProfile, "profile *", [Devices, Home, Login, .. Loadings]),
        new(SelectProfile, "add profile", [Login]),
        new(SelectProfile, "close MyWhoosh", [Closed]),
        new(Login, "Email|Password|show password|Remember Me", [Login]),
        new(Login, "Login", [Devices, Home, Login], Slow: true),   // a wrong password stays here
        new(Login, "back", [SelectProfile]),
        // hold Z, then A: the bridge goes on by itself to a power button (MyWhooshCloser)
        new(Login, "close MyWhoosh", [Login, SelectProfile, Closed]),
        new(Devices, "close MyWhoosh", [Devices, Settings, SettingsEquipment, Closed]),
        new(Devices, "settings", [Settings, SettingsEquipment]),
        // the password reset and the sign-up: not seen yet (where they lead is logged with a screenshot when they show)
        new(Login, "Forgot password?|Create an account", []),
        new(Devices, "Next", [Home, .. Loadings]),
        new(Devices, "OpenBikeControl icon", [Question]),
        new(Devices, "auto setup", [Devices, Question, AvailableDevices, NoDeviceFound]),
        // a connected tile asks "Forget this device?" (yes / no)
        new(Devices, Tiles, [AvailableDevices, NoDeviceFound, Devices, Question]),
        new(AvailableDevices, "Pair *|back", AnyDevices),
        new(NoDeviceFound, "Skip", AnyDevices),
        new(NoDeviceFound, "Re-Scan", [AvailableDevices, NoDeviceFound]),
        // asked on a ride's summary (Discard), a device screen (the OpenBikeControl icon, a connected tile) or in the
        // garage (an item to unlock: Yes claims it); No goes back where it was asked
        new(Question, "Yes", [Home, .. Loadings, .. AnyDevices, ItemClaimed, Garage]),
        new(Question, "No", [.. Summaries, .. AnyDevices, Garage]),

        // home and what it opens
        new(Home, "Free Ride", [Worlds]),
        new(Home, "Workout", [Workouts]),
        new(Home, "calendar", [Calendar]),
        new(Home, "devices", [Devices]),
        new(Home, "settings", [Settings]),
        new(Home, "Events", [Events, EventsEmpty]),
        new(Home, "Garage", [Garage]),

        // free ride
        new(Worlds, "back", [Home]),
        new(Worlds, "select|world *", [Routes]),
        new(Worlds, "scroll >|< scroll", [Worlds]),
        new(Routes, "back", [Worlds]),
        new(Routes, "Ride", [.. Loadings, Ride], Slow: true),
        new(Routes, "select|route *|scroll down|scroll up", [Routes]),

        // workouts
        new(Workouts, "back", [Home]),
        new(Workouts, "ALL Workouts", [WorkoutList]),
        new(Workouts, "Categories", [WorkoutCategories]),
        new(Workouts, "Favorite Workouts", [FavoritesEmpty, WorkoutList]),
        new(FavoritesEmpty, "back", [Workouts]),
        new(WorkoutCategories, "back", [Workouts]),
        new(WorkoutCategories, "*", [WorkoutList]),
        new(WorkoutList, "back", [Workouts, WorkoutCategories]),
        new(WorkoutList, "scroll >|< scroll", [WorkoutList]),
        new(WorkoutList, "card *", [Workout]),
        new(Workout, "back", [WorkoutList, CalendarDay, Calendar]),
        new(Workout, "Load", [.. Loadings, Ride], Slow: true),
        new(Workout, "ERG|FTP +|FTP -", [Workout]),

        // calendar
        new(Calendar, "back", [Home]),
        new(Calendar, "next month*|previous month*", [Calendar]),
        new(Calendar, "*", [CalendarDay]),
        new(CalendarDay, "back", [Calendar]),
        new(CalendarDay, "next day|previous day", [CalendarDay]),
        new(CalendarDay, "scroll down|scroll up", [CalendarDay]),
        new(CalendarDay, "Load|Load *", [Worlds, .. Loadings, Ride], Slow: true), // a planned workout: its world first

        // settings
        new(Settings, "Equipment", [SettingsEquipment]),
        new(Settings, "General", [Settings]),
        new(Settings, "Save|Cancel", [Home, Paused, Ride, Devices]),   // opened from the pause menu: back to the ride itself (seen 2026-11-26)
        new(Settings, "close MyWhoosh", [Closed]),
        new(SettingsEquipment, "General", [Settings]),
        new(SettingsEquipment, "Equipment|Gradient*|Gear Step*", [SettingsEquipment]),
        new(SettingsEquipment, "Save|Cancel", [Home, Paused, Ride, Devices]),
        new(SettingsEquipment, "close MyWhoosh", [Closed]),

        // events, garage
        new(Events, "back", [Home]),
        new(Events, "event *", [Event]),
        new(Events, "*", [Events, EventsEmpty]),
        new(EventsEmpty, "back", [Home]),
        new(EventsEmpty, "*", [Events, EventsEmpty]),   // the other tabs may have events
        new(Event, "back", [Events, EventsEmpty]),
        new(Event, "Participate", [.. Loadings, Ride, Event], Slow: true),
        new(Garage, "back|Done", [Home]),
        new(Garage, "*", [Garage, Question, ItemClaimed]),   // Unlock: "Congratulations! …"
        new(ItemClaimed, "Okay|back", [Garage]),

        // riding, pause, the end
        new(Ride, "Menu", [Paused]),
        new(Paused, "Resume Ride", [Ride]),
        new(Paused, "End Ride", Summaries),
        new(Paused, "devices|auto setup", [DevicesInRide]),
        new(Paused, "settings", [Settings, SettingsEquipment]),
        // save and exit: the bridge presses on by itself from there (RideFinisher)
        new(Paused, "save and exit", [Paused, .. Summaries]),
        new(WorkoutSummary, "save and exit", [WorkoutSummary, Ride, Paused]),
        new(RideSummary, "save and exit", [RideSummary, .. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(RideSummarySecondary, "save and exit", [RideSummarySecondary, .. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(DevicesInRide, "Next", [Paused]),
        new(DevicesInRide, "OpenBikeControl icon", [Question]),
        new(DevicesInRide, "auto setup", [DevicesInRide, Question, AvailableDevices, NoDeviceFound, Paused]),
        new(DevicesInRide, Tiles, [AvailableDevices, NoDeviceFound, DevicesInRide, Question]),
        // a workout's result shows over the ride by itself when the workout ends
        new(WorkoutSummary, "close|back", [Ride, RideSummary, RideSummarySecondary]),
        new(WorkoutSummary, "Power Distribution|HR & Power Zones|Intervals", [WorkoutSummary]),
        new(RideSummary, "Upload", [.. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(UnsavedRide, "save and exit", [UnsavedRide, .. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(UnsavedRide, "Upload", [.. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(UnsavedRide, "Discard", [Question]),
        new(LevelUp, "Claim|back", [Home, Milestone, LevelUp]),
        new(RideSummary, "Discard", [Question]),
        new(RideSummarySecondary, "Upload", [.. Loadings, RideReward, LevelUp, Home], Slow: true),
        new(RideSummarySecondary, "Discard", [Question]),
        new(RideReward, "close", [Home, Milestone, LevelUp]),
        new(Milestone, "Claim Rewards|back", [Home, Milestone, StreakIntro, MyStreak]),
        new(StreakIntro, "‹ page|page ›", [StreakIntro]),
        new(StreakIntro, "close|back", [MyStreak, Home]),
        new(MyStreak, "back", [Home]),
        new(MyStreak, "Info", [StreakIntro]),
    ];

    /// <summary>The first edge for pressing <paramref name="via"/> on <paramref name="from"/>, or null.</summary>
    public static ScreenEdge? Find(string from, string via) => Edges.FirstOrDefault(e => e.Matches(from, via));

    /// <summary>
    /// A workout starts from the screen now: the workout's own (Load), a calendar day with one (Load shown), or the
    /// world and route choice after a calendar day's or a workout's Load (Ride then starts the workout; after Free Ride
    /// on home it is a free ride). There the hints show the mode the workout starts in, and B held switches it.
    /// </summary>
    /// <param name="history">The screens seen lately, the one now last (<see cref="MenuNavigator.History"/>).</param>
    public static bool WorkoutAhead(MenuState? now, IReadOnlyList<ScreenVisit> history)
    {
        switch (now?.Screen.Name)
        {
            case Workout: return true;
            case CalendarDay: return now.Screen.Main is not null;
            case Worlds or Routes:
                // the screen before the world and route choice: loadings, unknown frames in between and MyWhoosh behind
                // another window do not count
                for (int i = history.Count - 1; i >= 0; i--)
                {
                    string s = history[i].Screen;
                    if (s is Worlds or Routes or MenuNavigator.Unknown or MenuNavigator.Away || Loadings.Contains(s)) continue;
                    return s is CalendarDay or Workout;
                }
                return false;
            default: return false;
        }
    }
}
