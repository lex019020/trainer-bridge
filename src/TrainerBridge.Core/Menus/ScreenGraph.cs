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
/// Screen names are <see cref="MenuScreen.Name"/>; "select" is MyWhoosh's own focus pressed with OpenBikeControl.
/// </summary>
public static class ScreenGraph
{
    /// <summary>The "screen" after MyWhoosh closed itself.</summary>
    public const string Closed = "(MyWhoosh closed)";

    const string Tiles = "trainer|secondary power|heart rate|cadence|speed / control|steering|power source|speed sensor|device *";
    static readonly string[] AnyDevices = ["devices", "devices (ride)"];
    static readonly string[] Summaries = ["ride summary", "ride summary (secondary power)", "unsaved ride"];
    /// <summary>MyWhoosh's loading screens (they come and go by themselves between a press and what it leads to).</summary>
    static readonly string[] Loadings = ["loading", "loading (logo)", "loading (map)"];

    public static readonly IReadOnlyList<ScreenEdge> Edges =
    [
        // start: profile, devices
        new("select profile", "profile *", ["devices", "home", "login", .. Loadings]),
        new("select profile", "add profile", ["login"]),
        new("select profile", "close MyWhoosh", [Closed]),
        new("login", "Email|Password|show password|Remember Me", ["login"]),
        new("login", "Login", ["devices", "home", "login"], Slow: true),   // a wrong password stays here
        new("login", "back", ["select profile"]),
        // the password reset and the sign-up: not seen yet (where they lead is logged with a screenshot when they show)
        new("login", "Forgot password?|Create an account", []),
        new("devices", "Next", ["home", .. Loadings]),
        new("devices", "OpenBikeControl icon", ["yes / no"]),
        new("devices", "auto setup", ["devices", "yes / no", "available devices", "no device found"]),
        // a connected tile asks "Forget this device?" (yes / no)
        new("devices", Tiles, ["available devices", "no device found", "devices", "yes / no"]),
        new("available devices", "Pair *|back", AnyDevices),
        new("no device found", "Skip", AnyDevices),
        new("no device found", "Re-Scan", ["available devices", "no device found"]),
        // asked on a ride's summary (Discard), a device screen (the OpenBikeControl icon, a connected tile) or in the
        // garage (an item to unlock: Yes claims it); No goes back where it was asked
        new("yes / no", "Yes", ["home", .. Loadings, .. AnyDevices, "item claimed", "garage"]),
        new("yes / no", "No", [.. Summaries, .. AnyDevices, "garage"]),

        // home and what it opens
        new("home", "Free Ride", ["worlds"]),
        new("home", "Workout", ["workouts"]),
        new("home", "calendar", ["calendar"]),
        new("home", "devices", ["devices"]),
        new("home", "settings", ["settings"]),
        new("home", "Events", ["events", "events (empty)"]),
        new("home", "Garage", ["garage"]),

        // free ride
        new("worlds", "back", ["home"]),
        new("worlds", "select|world *", ["routes"]),
        new("worlds", "scroll >|< scroll", ["worlds"]),
        new("routes", "back", ["worlds"]),
        new("routes", "Ride", [.. Loadings, "ride"], Slow: true),
        new("routes", "select|route *|scroll down|scroll up", ["routes"]),

        // workouts
        new("workouts", "back", ["home"]),
        new("workouts", "ALL Workouts", ["workout list"]),
        new("workouts", "Categories", ["workout categories"]),
        new("workouts", "Favorite Workouts", ["favorites (empty)", "workout list"]),
        new("favorites (empty)", "back", ["workouts"]),
        new("workout categories", "back", ["workouts"]),
        new("workout categories", "*", ["workout list"]),
        new("workout list", "back", ["workouts", "workout categories"]),
        new("workout list", "scroll >|< scroll", ["workout list"]),
        new("workout list", "card *", ["workout"]),
        new("workout", "back", ["workout list", "calendar day", "calendar"]),
        new("workout", "Load", [.. Loadings, "ride"], Slow: true),
        new("workout", "ERG|FTP +|FTP -", ["workout"]),

        // calendar
        new("calendar", "back", ["home"]),
        new("calendar", "next month*|previous month*", ["calendar"]),
        new("calendar", "*", ["calendar day"]),
        new("calendar day", "back", ["calendar"]),
        new("calendar day", "next day|previous day", ["calendar day"]),
        new("calendar day", "Load", ["worlds", .. Loadings, "ride"], Slow: true), // a planned workout: its world first

        // settings
        new("settings", "Equipment", ["settings: equipment"]),
        new("settings", "General", ["settings"]),
        new("settings", "Save|Cancel", ["home", "paused", "ride"]),   // opened from the pause menu: back to the ride itself (seen 2026-11-26)
        new("settings", "close MyWhoosh", [Closed]),
        new("settings: equipment", "General", ["settings"]),
        new("settings: equipment", "Equipment|Gradient*|Gear Step*", ["settings: equipment"]),
        new("settings: equipment", "Save|Cancel", ["home", "paused", "ride"]),
        new("settings: equipment", "close MyWhoosh", [Closed]),

        // events, garage
        new("events", "back", ["home"]),
        new("events", "event *", ["event"]),
        new("events", "*", ["events", "events (empty)"]),
        new("events (empty)", "back", ["home"]),
        new("events (empty)", "*", ["events", "events (empty)"]),   // the other tabs may have events
        new("event", "back", ["events", "events (empty)"]),
        new("event", "Participate", [.. Loadings, "ride", "event"], Slow: true),
        new("garage", "back|Done", ["home"]),
        new("garage", "*", ["garage", "yes / no", "item claimed"]),   // Unlock: "Congratulations! …"
        new("item claimed", "Okay|back", ["garage"]),

        // riding, pause, the end
        new("ride", "Menu", ["paused"]),
        new("paused", "Resume Ride", ["ride"]),
        new("paused", "End Ride", Summaries),
        new("paused", "devices|auto setup", ["devices (ride)"]),
        new("paused", "settings", ["settings", "settings: equipment"]),
        // save and exit: the bridge presses on by itself from there (RideFinisher)
        new("paused", "save and exit", ["paused", .. Summaries]),
        new("workout summary", "save and exit", ["workout summary", "ride", "paused"]),
        new("ride summary", "save and exit", ["ride summary", .. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("ride summary (secondary power)", "save and exit", ["ride summary (secondary power)", .. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("devices (ride)", "Next", ["paused"]),
        new("devices (ride)", "OpenBikeControl icon", ["yes / no"]),
        new("devices (ride)", "auto setup", ["devices (ride)", "yes / no", "available devices", "no device found", "paused"]),
        new("devices (ride)", Tiles, ["available devices", "no device found", "devices (ride)", "yes / no"]),
        // a workout's result shows over the ride by itself when the workout ends
        new("workout summary", "close|back", ["ride", "ride summary", "ride summary (secondary power)"]),
        new("workout summary", "Power Distribution|HR & Power Zones|Intervals", ["workout summary"]),
        new("ride summary", "Upload", [.. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("unsaved ride", "save and exit", ["unsaved ride", .. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("unsaved ride", "Upload", [.. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("unsaved ride", "Discard", ["yes / no"]),
        new("level up", "Claim|back", ["home", "milestone", "level up"]),
        new("ride summary", "Discard", ["yes / no"]),
        new("ride summary (secondary power)", "Upload", [.. Loadings, "ride reward", "level up", "home"], Slow: true),
        new("ride summary (secondary power)", "Discard", ["yes / no"]),
        new("ride reward", "close", ["home", "milestone", "level up"]),
        new("milestone", "Claim Rewards|back", ["home", "milestone", "streak intro", "my streak"]),
        new("streak intro", "‹ page|page ›", ["streak intro"]),
        new("streak intro", "close|back", ["my streak", "home"]),
        new("my streak", "back", ["home"]),
        new("my streak", "Info", ["streak intro"]),
    ];

    /// <summary>The first edge for pressing <paramref name="via"/> on <paramref name="from"/>, or null.</summary>
    public static ScreenEdge? Find(string from, string via) => Edges.FirstOrDefault(e => e.Matches(from, via));
}
