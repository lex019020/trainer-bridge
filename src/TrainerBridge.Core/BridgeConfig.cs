using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrainerBridge.Core;

public enum PowerSource { Auto, Trainer, Meter }

/// <summary>
/// How the bridge keeps a Click v2 puck usable: the right one switches off about a minute after the last press, the left
/// one stops sending presses about 50 s after connecting unless the Zwift app has enabled it. Reset: a RESET (reboot)
/// on a timer. Auto (the left puck): the RESET only while the puck is not known to be enabled (by the Zwift app or an unlock helper, see
/// <see cref="LeftUnlockCheck"/>); on the right puck Auto is the same as Reset.
/// </summary>
public enum ClickKeepAlive { None, Handshake, BatteryRead, Get, Reset, Auto }

/// <summary>
/// How the left Click gets enabled (<see cref="BridgeConfig.ClickUnlockBy"/>): an external unlock helper when there is
/// one, the Zwift app started before MyWhoosh, or neither (the RESET keep-alive as needed).
/// </summary>
public enum ClickUnlockMethod { Helper, Zwift, None }

public enum GearMode
{
    /// <summary>
    /// The trainer does the road physics itself (FTMS simulation) with parameters rescaled to the virtual gear:
    /// resistance follows cadence instantly like on the road, and a shift is one command. Default.
    /// </summary>
    TrainerSim,
    /// <summary>Compute target power from virtual speed (cadence x gear) and road physics, send Set Target Power (feels like ERG).</summary>
    Power,
    /// <summary>Send the trainer a simulation with the grade shifted by the gear.</summary>
    GradeOffset,
}

/// <summary>Settings in %APPDATA%\TrainerBridge\config.json. Missing keys keep their defaults (see config.defaults.json).</summary>
public sealed class BridgeConfig
{
    /// <summary>Bluetooth address of the FTMS trainer, e.g. "F8:E4:E9:00:00:00" (TrainerBridge.exe scan lists candidates).</summary>
    public string TrainerAddress { get; set; } = "";
    /// <summary>Right Zwift Click v2; empty = no Click (gears from the tray menu only).</summary>
    public string ClickAddress { get; set; } = "";
    /// <summary>
    /// Left Zwift Click v2 (four arrows and "−"); empty = none. In MyWhoosh menus the arrows move the frame and "−" goes
    /// back; in a ride ← and → steer, at a junction ←, ↑ and → pick the tile that way, and "−" shifts down like B.
    /// </summary>
    public string LeftClickAddress { get; set; } = "";
    /// <summary>
    /// The left puck's keep-alive. Auto (default): the bridge tells from the puck's frames whether the Zwift app has
    /// enabled it (pairing it once in the Zwift app does that for about a day); enabled, it gets no RESET (it neither
    /// locks nor, connected, sleeps), otherwise the RESET of <see cref="LeftClickKeepAliveSeconds"/> as before. Reset:
    /// always the RESET. None: never (presses stop about 50 s after connecting unless the Zwift app has enabled it).
    /// </summary>
    public ClickKeepAlive LeftClickKeepAlive { get; set; } = ClickKeepAlive.Auto;
    /// <summary>
    /// Without the Zwift app's unlock the left puck stops sending presses about 50 s after it connects (it says nothing:
    /// they just stop). A RESET this many seconds after it (re)connects keeps it going: it is back in about 7 s. While
    /// buttons are pressed the RESET waits for a pause, at most 5 s more. With <see cref="LeftClickKeepAlive"/> = Auto
    /// only while the puck is not known to be enabled (by the Zwift app or an unlock helper).
    /// </summary>
    public int LeftClickKeepAliveSeconds { get; set; } = 40;
    /// <summary>
    /// Experimental, off by default: right after the handshake send each Click the GET request the official app sends
    /// (<c>00 08 80 08</c>). Its effect on the left puck's presses stopping about 50 s after it connects is being measured.
    /// </summary>
    public bool ClickSendInitGet { get; set; } = false;
    /// <summary>Bike power meter (Cycling Power); empty = do not connect.</summary>
    public string PowerMeterAddress { get; set; } = "";
    /// <summary>
    /// Power sent to MyWhoosh: Trainer (default: the bridge leaves the power meter alone, MyWhoosh pairs it directly),
    /// Auto = power meter while it delivers data, otherwise the trainer; Meter = power meter only.
    /// </summary>
    public PowerSource PowerSource { get; set; } = PowerSource.Trainer;
    /// <summary>
    /// The power meter's power sent to MyWhoosh is its mean over this many seconds (0 = each reading as it comes, at
    /// most 10): a single-sided crank's figure swings from one pedal stroke to the next.
    /// </summary>
    public double MeterSmoothingS { get; set; } = 3;
    /// <summary>
    /// For an experiment, off by default: with <see cref="PowerSource.Trainer"/> the bridge still connects to the power
    /// meter at <see cref="PowerMeterAddress"/>, only to write its power and cadence in the ride CSV next to the trainer's
    /// (to see how far the trainer's power drifts over a ride; <c>TrainerBridge power-report</c> sums it up). MyWhoosh
    /// still gets the trainer's power and cadence, and it cannot pair the meter itself while the bridge holds it (most
    /// take one connection). With Auto or Meter the bridge holds the meter anyway, and the CSV has its columns then too.
    /// </summary>
    public bool LogPowerMeter { get; set; } = false;
    /// <summary>
    /// For an experiment: another power meter on the same bike (power pedals next to a crank, say); empty = none. The
    /// bridge connects to it only to write its power, cadence and left pedal's share in the ride CSV
    /// (<see cref="RideCsv.Header"/>, <c>meter2_*</c>); nothing of it is sent to MyWhoosh.
    /// </summary>
    public string SecondPowerMeterAddress { get; set; } = "";
    /// <summary>
    /// The cadence sent to MyWhoosh and used by the gears: empty = the trainer's (checked against its flywheel speed), or
    /// the address of a power meter (its crank turns, Cycling Power) or a cadence sensor (Cycling Speed and Cadence) on
    /// the bike. A device that takes one connection (a power meter, usually) stops advertising while the bridge holds it:
    /// MyWhoosh does not find it then (Settings sends a power meter's power through the bridge too, <see
    /// cref="Setup.CadenceChoice"/>). While it is not connected, or has sent no crank turns yet, the trainer's cadence is used.
    /// </summary>
    public string CadenceAddress { get; set; } = "";

    /// <summary>Rider plus bike, kg, until the rider's weight is read from MyWhoosh (then see <see cref="BikeMassKg"/>).</summary>
    public double RiderMassKg { get; set; } = 75;
    /// <summary>
    /// The bike, kg: added to the rider's weight that the bridge reads in MyWhoosh (the home screen, the pause menu),
    /// which then takes the place of <see cref="RiderMassKg"/> (the weight in MyWhoosh + 11 kg for the bike).
    /// </summary>
    public double BikeMassKg { get; set; } = 11;
    /// <summary>The rider's weight read in MyWhoosh, kg; 0 = not read yet (not saved: read again every session).</summary>
    [JsonIgnore] public double AppRiderWeightKg { get; set; }
    /// <summary>Rider plus bike for the physics: MyWhoosh's weight + the bike once read, until then <see cref="RiderMassKg"/>.</summary>
    [JsonIgnore] public double MassKg => AppRiderWeightKg > 0 ? AppRiderWeightKg + BikeMassKg : RiderMassKg;
    /// <summary>Read the rider's name and weight in MyWhoosh (OCR of the home screen and the pause menu).</summary>
    public bool ReadRider { get; set; } = true;
    public double WheelCircumferenceM { get; set; } = 2.105;
    /// <summary>Drag area, m^2 (road bike on the hoods is about 0.35-0.40).</summary>
    public double CdA { get; set; } = 0.40;
    /// <summary>Rolling resistance when MyWhoosh does not send one.</summary>
    public double Crr { get; set; } = 0.004;
    /// <summary>Multiplier for the grade MyWhoosh sends (its own Gradient setting is applied before that).</summary>
    public double GradeScale { get; set; } = 1.0;

    /// <summary>
    /// The gear table: Zwift (24 gears 0.75–5.49, as before), Climbing (24 gears 0.50–3.50), Fine (30 gears
    /// 0.50–3.50), or Custom (<see cref="GearEasiest"/> to <see cref="GearHardest"/> in <see cref="GearCount"/> gears).
    /// </summary>
    public GearPreset Gears { get; set; } = GearPreset.Zwift;
    /// <summary>Custom gears: the easiest ratio (wheel revolutions per crank revolution).</summary>
    public double GearEasiest { get; set; } = 0.50;
    /// <summary>Custom gears: the hardest ratio.</summary>
    public double GearHardest { get; set; } = 3.50;
    /// <summary>Custom gears: how many, in equal steps.</summary>
    public int GearCount { get; set; } = 24;
    /// <summary>
    /// The ratios in use, easiest first. Set in config.json, a list of your own instead of <see cref="Gears"/>;
    /// otherwise filled from <see cref="Gears"/> when loaded (<see cref="ApplyGears"/>).
    /// </summary>
    public double[] GearRatios { get; set; } = GearTable.Default;
    /// <summary>config.json has a list of ratios of its own: <see cref="Gears"/> is not used.</summary>
    [JsonIgnore] public bool OwnRatios { get; private set; }
    /// <summary>1-based gear the bridge starts in; 0: the gear nearest 2.40 (the Zwift table's 12).</summary>
    public int StartGear { get; set; }
    /// <summary>The gear to start in (and for a rider seen the first time).</summary>
    [JsonIgnore] public int FirstGear => StartGear > 0 ? Math.Clamp(StartGear, 1, GearRatios.Length) : GearTable.Nearest(GearRatios, GearTable.StartRatio);
    /// <summary>
    /// The gears in FLAT, where a climbing table's easy half is no use: FlatRoad (30 gears 1.60–5.00, steps of 4 %, up to a sprint),
    /// Same (the table above), or Custom (<see cref="FlatGearEasiest"/> to <see cref="FlatGearHardest"/> in
    /// <see cref="FlatGearCount"/> gears). Going between SIM and FLAT keeps the ratio: the gear nearest it.
    /// </summary>
    public FlatGearPreset FlatGears { get; set; } = FlatGearPreset.FlatRoad;
    public double FlatGearEasiest { get; set; } = 1.60;
    public double FlatGearHardest { get; set; } = 5.00;
    public int FlatGearCount { get; set; } = 30;
    /// <summary>The ratios in FLAT, filled from <see cref="FlatGears"/> (the same array as <see cref="GearRatios"/> for Same).</summary>
    [JsonIgnore] public double[] FlatGearRatios { get; private set; } = GearTable.FlatRoad;
    /// <summary>Holding "+" (right Click) or "−" (left Click) in a ride keeps stepping: after <see cref="GearRepeatDelayMs"/>, one step every <see cref="GearRepeatMs"/>.</summary>
    public bool GearRepeat { get; set; } = true;
    public int GearRepeatDelayMs { get; set; } = 500;
    public int GearRepeatMs { get; set; } = 250;
    /// <summary>
    /// A shift settles over about this many seconds (the ratio moves as a real bike's speed would), 0 = at once.
    /// Time constant of the change: after it ~63 % of the step is there, after twice it ~86 %.
    /// </summary>
    public double ShiftSmoothingS { get; set; }
    public GearMode GearMode { get; set; } = GearMode.TrainerSim;
    /// <summary>
    /// TrainerSim: the trainer's own gear with the Zwift Cog, wheel revolutions per crank revolution (D500 V2: its
    /// speed / cadence gives about 2.6). A virtual gear with this ratio rides exactly like the plain simulation.
    /// </summary>
    public double TrainerGearRatio { get; set; } = 2.6;
    /// <summary>TrainerSim: the mass the trainer's own simulation behaves like (live fit on the D500: about 85 kg).</summary>
    public double TrainerSimMassKg { get; set; } = 85;
    /// <summary>TrainerSim: share of the sent wind-resistance coefficient the trainer applies (D500: about 0.26).</summary>
    public double TrainerCwFactor { get; set; } = 0.26;
    /// <summary>GradeOffset mode: grade percent added per gear away from <see cref="StartGear"/>.</summary>
    public double GradePerGear { get; set; } = 1.0;

    /// <summary>
    /// Junctions: while MyWhoosh shows its direction tiles, a letter button clicks the tile with the mouse
    /// (Left, Straight, Right). The only way to choose the road: no key, OpenBikeControl button or Link message does it.
    /// </summary>
    public bool JunctionClicks { get; set; } = true;
    public Dictionary<string, string> ClickJunction { get; set; } = new() { ["Z"] = "Left", ["A"] = "Right", ["Y"] = "Straight" };
    /// <summary>Show which Click button picks each tile: a small badge with the letter on the tile's top edge.</summary>
    public bool JunctionHints { get; set; } = true;
    /// <summary>
    /// MyWhoosh menus with the Click: Y/Z/A/B (or the left Click's arrows) move a frame over the items, "+" presses the
    /// framed one, holding "+" goes back, holding Y presses the screen's main button; in a ride a long Y opens the pause
    /// menu. The gear window hides in menus.
    /// </summary>
    public bool MenuNavigation { get; set; } = true;
    /// <summary>In a ride: hold Y this long to open MyWhoosh's pause menu.</summary>
    public int MenuLongPressMs { get; set; } = 800;
    /// <summary>In a menu: hold "+" this long to go back, Y to press the main button.</summary>
    public int MenuHoldMs { get; set; } = 600;
    /// <summary>
    /// Auto setup on MyWhoosh's device screen: turn on OpenBikeControl (icon → Yes) and pair the tiles listed in
    /// <see cref="AutoConnectTiles"/> that are still unconnected (first device found). Holding A on that screen runs it;
    /// true: it also runs by itself (once per MyWhoosh session). Tiles wait until MyWhoosh has reconnected its saved
    /// devices. The trainer / Power Source tile takes only the bridge (a network device), Secondary Power anything but it.
    /// </summary>
    public bool AutoConnect { get; set; }
    /// <summary>On the device screen, turn OpenBikeControl on by itself whenever MyWhoosh is not connected to it (no hold of A needed).</summary>
    public bool AutoObc { get; set; } = true;
    /// <summary>
    /// On the device screen, pair these tiles with the bridge by themselves once MyWhoosh is connected to it (no hold of A
    /// needed): MyWhoosh finds its power source and heart rate again at each start, but not these. Leave "cadence" out when
    /// MyWhoosh takes the cadence from another device; empty = off.
    /// </summary>
    public string[] AutoBridgeTiles { get; set; } = ["cadence", "speed / control"];
    public string[] AutoConnectTiles { get; set; } = ["trainer", "power source", "secondary power", "heart rate", "cadence", "speed / control"];
    /// <summary>
    /// While MyWhoosh is not running the Click is left to sleep; when it wakes up (a press), offer to start MyWhoosh:
    /// hold Y, then A confirms (any other button cancels).
    /// </summary>
    public bool LaunchOffer { get; set; } = true;
    /// <summary>Look for a new version on GitHub (a minute after start, then every 6 hours).</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>Install a new version by itself, while no ride is on (MyWhoosh not running); off: the tray menu offers it.</summary>
    public bool InstallUpdates { get; set; } = true;
    /// <summary>Where the releases are: GitHub's "owner/name".</summary>
    public string UpdateRepository { get; set; } = "lex019020/trainer-bridge";
    /// <summary>How to start MyWhoosh: the Microsoft Store app (as here) or a path to MyWhoosh.exe.</summary>
    public string MyWhooshLaunch { get; set; } = @"shell:AppsFolder\MyWhooshTechnologyService.644173E064ED2_eps1123pz0kt0!MYWHOOSH";
    /// <summary>After the bridge clicks (menus, junction tiles): leave the mouse pointer in the bottom right corner, out
    /// of sight, instead of putting it back where it was.</summary>
    public bool HidePointer { get; set; } = true;
    /// <summary>Debug: let the hints window into screen captures (normally left out so it cannot confuse recognition).</summary>
    public bool HintsInCaptures { get; set; }
    /// <summary>Badge colours, as on the right Click v2 buttons (from a product photo, a bit brighter for a screen):
    /// Y teal, Z red-orange, A green, B magenta.</summary>
    public Dictionary<string, string> ClickButtonColors { get; set; } = new()
    {
        ["Y"] = "#2FA6B8", ["Z"] = "#D9472B", ["A"] = "#4CB060", ["B"] = "#C2407F", ["+"] = "#8E949C",
        // the left Click: its "−" like "+", its arrow pad in one calm blue
        ["−"] = "#8E949C", ["Arrows"] = "#5C7FB0",
    };
    /// <summary>
    /// Click letter buttons (A, Y, Z) as OpenBikeControl buttons for MyWhoosh when no junction tiles are shown, held
    /// while the Click button is held: 0x18/0x19 steer left/right (moves the rider across the road), 0x10/0x11 up/down,
    /// 0x14 select, 0x40 camera; 0x12/0x13 are accepted by MyWhoosh but do nothing in a ride.
    /// </summary>
    public Dictionary<string, string> ClickObcButtons { get; set; } = new() { ["Z"] = "0x18", ["A"] = "0x19" };
    /// <summary>Optional: Click letter buttons as keyboard keys (Keys enum names), sent while MyWhoosh is in front.
    /// MyWhoosh 6.3 does not react to them; kept for other apps.</summary>
    public Dictionary<string, string> ClickKeys { get; set; } = new();
    /// <summary>Debug: save a screenshot to logs\shots when a letter button is pressed (to find the junction arrows).</summary>
    public bool ScreenshotOnLetterButtons { get; set; }
    /// <summary>OpenBikeControl endpoint for MyWhoosh (mDNS _openbikecontrol._tcp).</summary>
    public bool ObcEnabled { get; set; } = true;
    public int ObcPort { get; set; } = 36867;

    /// <summary>ERG: each "+" / "B" changes the workout intensity by this many percent.</summary>
    public int ErgIntensityStep { get; set; } = 5;
    public int ErgIntensityMin { get; set; } = 50;
    public int ErgIntensityMax { get; set; } = 150;
    /// <summary>
    /// B held in a ride goes to the next ride mode: SIM (MyWhoosh's grades), FLAT (0 %, the gears), ERG (the workout's
    /// targets, or in free ride the bridge's own power, which each "+" / "−" changes by <see cref="OwnErgStepW"/>).
    /// Before a workout (its screen, a calendar day with one, the world and route after its Load) B held switches the
    /// mode it starts in, ERG or FLAT, shown in the legend there.
    /// </summary>
    public bool RideSwitch { get; set; } = true;
    public int OwnErgStepW { get; set; } = 10;
    /// <summary>
    /// After a workout (MyWhoosh leaves ERG and rides on with the route's grades) the road stays flat, as in the workout
    /// ridden with the gears, until the next ride; false: the route's grades.
    /// </summary>
    public bool FlatAfterWorkout { get; set; } = true;
    /// <summary>
    /// In a workout ridden in ERG a sprint is ridden in the FLAT gears: when MyWhoosh's target jumps to
    /// <see cref="SprintJump"/> times the one before and to at least <see cref="SprintMinW"/> (124 → 495 W), the trainer
    /// stops holding the target and the gears take over, from the gear that gives the sprint's power at the cadence then.
    /// "+" / "−" shift in a sprint, and the next sprint starts in the gear shifted to. ERG again once the target falls back.
    /// The gear window shows SPRINT. Heavy intervals (1.5–1.8 times the target before) stay in ERG.
    /// </summary>
    public bool SprintsInGears { get; set; } = true;
    public double SprintJump { get; set; } = 2.0;
    public int SprintMinW { get; set; } = 400;
    /// <summary>How long B is held for the next ride mode (a ring around B in the gear window fills meanwhile).</summary>
    public int RideSwitchHoldMs { get; set; } = 3000;

    public int MinPowerW { get; set; } = 30;
    public int MaxPowerW { get; set; } = 1000;
    /// <summary>Below this cadence the trainer gets a light flat simulation instead of a power target.</summary>
    public double LowCadenceRpm { get; set; } = 20;
    /// <summary>Exponential smoothing of cadence per second (0..1, larger = faster).</summary>
    public double CadenceSmoothing { get; set; } = 0.6;
    /// <summary>Largest change of the computed target per second, W.</summary>
    public double MaxPowerRateWps { get; set; } = 250;

    /// <summary>
    /// The right puck switches itself off 66 s after the last press; the handshake, GET page requests and battery
    /// reads do not change that (tried live). Reset: after <see cref="ClickKeepAliveSeconds"/> without presses the
    /// bridge sends RESET (0x18); the puck reboots, Windows reconnects it within about 3 s and it stays usable
    /// without a waking press. Costs a gap of about 5 s per minute of idling. Not while the left puck is connected and
    /// enabled (with <see cref="LeftClickKeepAlive"/> Auto or None): then the right one does not sleep.
    /// </summary>
    public ClickKeepAlive ClickKeepAlive { get; set; } = ClickKeepAlive.Reset;
    /// <summary>
    /// Seconds after the puck (re)connected before the next RESET: after a RESET it switches itself off 66 s after it
    /// came back even if it was pressed meanwhile (seen on rides), so the timing counts from the connection.
    /// </summary>
    public int ClickKeepAliveSeconds { get; set; } = 50;
    /// <summary>The overlay warns about the Click battery at or below this percent.</summary>
    public int ClickBatteryLowPercent { get; set; } = 25;

    /// <summary>
    /// Optional external responder for the Click's unlock challenge. If set to a program's path (or if a file named
    /// <c>click-unlock-helper*.exe</c>/<c>.cmd</c>/<c>.bat</c> sits next to TrainerBridge.exe), the bridge hands it the
    /// challenge (<c>&lt;helper&gt; sign &lt;hex&gt;</c>) and writes back the hex it prints. Empty by default; the bridge
    /// ships no such helper.
    /// </summary>
    public string ClickUnlockHelper { get; set; } = "";
    /// <summary>
    /// How the left Click gets enabled (without that it stops sending presses about 50 s after connecting, and the
    /// bridge reboots it with a RESET every 40 s): <c>Helper</c> (default) = the external unlock helper above, when there
    /// is one (without one, nothing: the RESET as needed); <c>Zwift</c> = start the Zwift app before MyWhoosh (from the
    /// Click's offer) once the left Click was last paired in Zwift <see cref="ZwiftUnlockHours"/> ago or more, let it
    /// pair the Click (a press on the left Click), close it, then start MyWhoosh; <c>None</c> = neither.
    /// </summary>
    public ClickUnlockMethod ClickUnlockBy { get; set; } = ClickUnlockMethod.Helper;
    /// <summary>
    /// <c>ClickUnlockBy</c> Zwift: the Zwift app is started again once its last pairing of the left Click is this many
    /// hours old (the pairing holds for about a day), or when the bridge saw the left Click not enabled since then.
    /// </summary>
    public int ZwiftUnlockHours { get; set; } = 20;
    /// <summary>
    /// The Zwift launcher, signed in already (empty: found where Windows lists the installed Zwift app or in the usual
    /// folders, <see cref="ZwiftInstall"/>; the settings window offers to install Zwift or to choose the launcher).
    /// </summary>
    public string ZwiftLauncher { get; set; } = "";

    /// <summary>DirCon TCP port (BikeControl found MyWhoosh on Windows unreliable on 36866, it uses 36868 and up).</summary>
    public int DirConPort { get; set; } = 36868;
    /// <summary>Indoor Bike Data notifications to MyWhoosh per second.</summary>
    public double DataRateHz { get; set; } = 2;
    public int ControlPort { get; set; } = 36890;
    /// <summary>Name MyWhoosh shows; the mDNS host becomes the same with hyphens.</summary>
    public string DeviceName { get; set; } = "Trainer Bridge";
    /// <summary>DirCon serial number (digits only: MyWhoosh parses it as a number).</summary>
    public string SerialNumber { get; set; } = "202611130";
    /// <summary>
    /// Also put the FTMS control point reply into the DirCon write response (qdomyos-zwift style). MyWhoosh never
    /// enables 2AD9 indications, so this is where it can see the reply.
    /// </summary>
    public bool ReplyInWriteResponse { get; set; } = true;
    /// <summary>Seconds without any MyWhoosh connection before the trainer is released.</summary>
    public int AppGoneSeconds { get; set; } = 5;

    public bool ShowOverlay { get; set; } = true;
    /// <summary>Show the overlay only while MyWhoosh runs (or is connected to the bridge).</summary>
    public bool OverlayOnlyWithMyWhoosh { get; set; } = true;
    /// <summary>Overlay position: TopLeft, TopRight, BottomLeft, BottomRight.</summary>
    public string OverlayCorner { get; set; } = "BottomLeft";
    /// <summary>
    /// Cinema mode: while MyWhoosh runs and another app fills a screen in front of it (a film in VLC, a browser's
    /// full-screen video), a small badge with the gear and the mode sits in that screen's top left corner instead of
    /// the gear window (<see cref="Cinema"/>).
    /// </summary>
    public bool CinemaMode { get; set; } = true;
    /// <summary>MyWhoosh's sound is off in cinema mode, and back on when it ends (only what the bridge itself muted).</summary>
    public bool CinemaMute { get; set; } = true;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrainerBridge");

    public static string DefaultPath => Path.Combine(DataDirectory, "config.json");

    /// <summary>
    /// Loads config.json (only the keys to change are needed there) and refreshes config.defaults.json,
    /// which always lists every key with its current default.
    /// </summary>
    public static BridgeConfig Load(string? path = null)
    {
        path ??= DefaultPath;
        var cfg = File.Exists(path)
            ? JsonSerializer.Deserialize<BridgeConfig>(File.ReadAllText(path), Json) ?? new BridgeConfig()
            : new BridgeConfig();
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "config.defaults.json"), new BridgeConfig().ToJson());
        }
        catch (IOException) { }
        cfg.Validate();
        return cfg;
    }

    public void Validate()
    {
        GearEasiest = Math.Clamp(GearEasiest, GearTable.MinRatio, GearTable.MaxRatio / 1.2);
        GearHardest = Math.Clamp(GearHardest, GearEasiest * 1.2, GearTable.MaxRatio);
        GearCount = (int)Math.Clamp(GearCount, GearTable.MinCount, GearTable.MaxCount);
        FlatGearEasiest = Math.Clamp(FlatGearEasiest, GearTable.MinRatio, GearTable.MaxRatio / 1.2);
        FlatGearHardest = Math.Clamp(FlatGearHardest, FlatGearEasiest * 1.2, GearTable.MaxRatio);
        FlatGearCount = (int)Math.Clamp(FlatGearCount, GearTable.MinCount, GearTable.MaxCount);
        // a list of its own in config.json (anything but the Zwift table, which is also the property's default): in
        // order, each ratio once, none zero or less
        if (GearRatios is { Length: > 0 })
        {
            GearRatios = GearRatios.Where(r => double.IsFinite(r) && r > 0).Distinct().Order().ToArray();
            if (GearRatios.Length == 0) GearRatios = GearTable.Default;
        }
        OwnRatios = GearRatios is { Length: > 0 } && !GearRatios.SequenceEqual(GearTable.Default);
        ApplyGears();
        StartGear = StartGear <= 0 ? 0 : Math.Clamp(StartGear, 1, GearRatios.Length);
        GearRepeatDelayMs = Math.Clamp(GearRepeatDelayMs, 150, 2000);
        GearRepeatMs = Math.Clamp(GearRepeatMs, 80, 1000);
        ShiftSmoothingS = Math.Clamp(ShiftSmoothingS, 0, 5);
        MeterSmoothingS = double.IsFinite(MeterSmoothingS) ? Math.Clamp(MeterSmoothingS, 0, PowerAverage.MaxSeconds) : 3;
        MaxPowerW = Math.Clamp(MaxPowerW, 100, 1500);
        MinPowerW = Math.Clamp(MinPowerW, 0, MaxPowerW);
        OwnErgStepW = Math.Clamp(OwnErgStepW, 1, 50);
        LeftClickKeepAliveSeconds = Math.Clamp(LeftClickKeepAliveSeconds, 15, 44);
        if (LeftClickKeepAlive is not (ClickKeepAlive.Auto or ClickKeepAlive.Reset or ClickKeepAlive.None)) LeftClickKeepAlive = ClickKeepAlive.Auto;
        if (!Enum.IsDefined(ClickUnlockBy)) ClickUnlockBy = ClickUnlockMethod.Helper;
        ZwiftUnlockHours = Math.Clamp(ZwiftUnlockHours, 1, 23);
        RideSwitchHoldMs = Math.Clamp(RideSwitchHoldMs, 800, 6000);
        SprintJump = Math.Clamp(SprintJump, 1.3, 5);
        SprintMinW = Math.Clamp(SprintMinW, 100, 1500);
        CadenceSmoothing = Math.Clamp(CadenceSmoothing, 0.05, 1);
        if (RiderMassKg is < 30 or > 200) RiderMassKg = 75;
        if (BikeMassKg is < 0 or > 40) BikeMassKg = 11;
        if (WheelCircumferenceM is < 1 or > 3) WheelCircumferenceM = 2.105;
        // values a hand-edited config.json may hold that would throw (Math.Clamp with min above max, Task.Delay with a
        // negative time, a listener on port 70000) or divide by zero, every tick or at start (review 2026-12-04)
        ErgIntensityStep = Math.Clamp(ErgIntensityStep, 1, 50);
        ErgIntensityMin = Math.Clamp(ErgIntensityMin, 10, 100);
        ErgIntensityMax = Math.Clamp(ErgIntensityMax, 100, 300);
        MaxPowerRateWps = Math.Clamp(MaxPowerRateWps, 10, 5000);
        MenuHoldMs = Math.Clamp(MenuHoldMs, 200, 3000);
        TrainerGearRatio = Math.Clamp(TrainerGearRatio, 1, 5);
        TrainerSimMassKg = Math.Clamp(TrainerSimMassKg, 30, 250);
        GradePerGear = Math.Clamp(GradePerGear, 0, 5);
        LowCadenceRpm = Math.Clamp(LowCadenceRpm, 0, 60);
        ClickKeepAliveSeconds = Math.Clamp(ClickKeepAliveSeconds, 15, 60);   // the puck sleeps after about a minute
        ClickBatteryLowPercent = Math.Clamp(ClickBatteryLowPercent, 0, 100);
        DataRateHz = Math.Clamp(DataRateHz, 0.5, 4);
        AppGoneSeconds = Math.Clamp(AppGoneSeconds, 1, 300);
        DirConPort = Math.Clamp(DirConPort, 0, 65535);
        ObcPort = Math.Clamp(ObcPort, 0, 65535);
        ControlPort = Math.Clamp(ControlPort, 1, 65535);
        // "null" in config.json: the defaults, not an exception on every letter press
        var defaults = new BridgeConfig();
        ClickJunction ??= defaults.ClickJunction;
        ClickObcButtons ??= defaults.ClickObcButtons;
        ClickKeys ??= defaults.ClickKeys;
        ClickButtonColors ??= defaults.ClickButtonColors;
    }

    /// <summary>
    /// Fills <see cref="GearRatios"/> from <see cref="Gears"/> (after a change of the gear settings), unless config.json
    /// has its own list, and <see cref="FlatGearRatios"/> from <see cref="FlatGears"/>.
    /// </summary>
    public void ApplyGears()
    {
        if (!OwnRatios) GearRatios = GearTable.For(Gears, GearEasiest, GearHardest, GearCount);
        FlatGearRatios = GearTable.ForFlat(FlatGears, GearRatios, FlatGearEasiest, FlatGearHardest, FlatGearCount);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
