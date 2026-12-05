namespace TrainerBridge.Core.Menus;

/// <summary>
/// The names of MyWhoosh's screens (<see cref="MenuScreen.Name"/>), as the screen graph, the history, the logs and the
/// control port show them. One place, so that a screen and the edges and lists that name it cannot drift apart.
/// </summary>
public static class ScreenName
{
    public const string Loading = "loading", LoadingLogo = "loading (logo)", LoadingMap = "loading (map)";
    /// <summary>A question with No / Yes (<see cref="MenuScreens.Discard"/>: "Discard Ride?", "OpenBikeControl instance found…").</summary>
    public const string Question = "yes / no";
    public const string WorkoutSummary = "workout summary", RideSummary = "ride summary",
        RideSummarySecondary = "ride summary (secondary power)", UnsavedRide = "unsaved ride";
    public const string RideReward = "ride reward", LevelUp = "level up", Milestone = "milestone", StreakIntro = "streak intro",
        MyStreak = "my streak";
    public const string Ride = "ride", Paused = "paused";
    public const string Home = "home", Calendar = "calendar", CalendarDay = "calendar day";
    public const string Workouts = "workouts", WorkoutCategories = "workout categories", WorkoutList = "workout list",
        FavoritesEmpty = "favorites (empty)", Workout = "workout";
    public const string Worlds = "worlds", Routes = "routes";
    public const string Events = "events", EventsEmpty = "events (empty)", Event = "event";
    public const string Garage = "garage", ItemClaimed = "item claimed";
    public const string Settings = "settings", SettingsEquipment = "settings: equipment";
    public const string SelectProfile = "select profile", Login = "login";
    /// <summary>The device screen at the start, and the one opened from the pause menu (both of its headers).</summary>
    public const string Devices = "devices", DevicesInRide = "devices (ride)";
    public const string AvailableDevices = "available devices", NoDeviceFound = "no device found";
}

/// <summary>The names of the sensor tiles of MyWhoosh's device screen (<see cref="MenuScreens.FindDeviceTiles"/>).</summary>
public static class TileName
{
    /// <summary>With a power source connected: six tiles.</summary>
    public const string Trainer = "trainer", SecondaryPower = "secondary power", HeartRate = "heart rate", Cadence = "cadence",
        SpeedControl = "speed / control", Steering = "steering";
    /// <summary>Without one: two tiles in the middle.</summary>
    public const string PowerSource = "power source", SpeedSensor = "speed sensor";
    /// <summary>A tile in no layout seen so far: "device 1", "device 2"…</summary>
    public const string OtherPrefix = "device ";
}
