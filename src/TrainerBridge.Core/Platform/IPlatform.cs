using System.Net;

namespace TrainerBridge.Core.Platform;

// Everything the bridge needs from the operating system. The engine (BridgeEngine) and the junction logic
// (JunctionChooser) use only these interfaces; TrainerBridge (Windows: WinRT BLE, WinForms, Bonjour dns-sd.exe)
// implements them, and a macOS app can implement them too (CoreBluetooth, AppKit, built-in dns-sd), see docs/macos.md.

/// <summary>The operating system side of the bridge: device links, mDNS, screen and input.</summary>
public interface IPlatform
{
    /// <summary>The FTMS trainer. <paramref name="address"/> is what the user put into config.json (may be empty).</summary>
    ITrainerDevice CreateTrainer(string address);
    /// <summary>A Zwift Click v2 puck (the right one unless <paramref name="side"/> says left); empty address = no Click.</summary>
    IClickDevice CreateClick(string address, ClickKeepAlive keepAlive, int keepAliveSeconds, ClickSide side = ClickSide.Right);
    /// <summary>A Cycling Power meter on the bike.</summary>
    /// <param name="label">Its name in the log: "meter", or "meter2" for the second one.</param>
    IPowerMeterDevice CreatePowerMeter(string address, string label = "meter");
    /// <summary>The crank's turns from a power meter or a cadence sensor on the bike (<see cref="BridgeConfig.CadenceAddress"/>).</summary>
    ICadenceDevice CreateCadenceSensor(string address);
    /// <summary>Bonjour/mDNS registration of the DirCon and OpenBikeControl services.</summary>
    IMdnsAdvertiser CreateMdns();

    IScreen Screen { get; }
    IPointer Pointer { get; }
    IKeyboard Keyboard { get; }
    IForegroundApp Foreground { get; }
    /// <summary>MyWhoosh itself: is it running, and starting it (the offer on a woken Click).</summary>
    IAppLauncher MyWhoosh { get; }
    /// <summary>Text on the screen (OCR: the rider's name and weight in MyWhoosh); null where the platform has none.</summary>
    ITextReader? Text => null;
    /// <summary>The Zwift app, started to enable the left Click (<see cref="ClickUnlockMethod.Zwift"/>); null where the platform has none.</summary>
    IZwiftApp? Zwift => null;
}

/// <summary>Reads text on the screen (Windows: the built-in OCR, Windows.Media.Ocr).</summary>
public interface ITextReader
{
    /// <summary>The text in a region of the screen (<see cref="IScreen"/> pixels), one line per row; "" when none was read.</summary>
    string Read(int x, int y, int width, int height);
    /// <summary>The same with where each word is (screen pixels), to find a button by its words; none where not supported.</summary>
    IReadOnlyList<TextLine> Lines(int x, int y, int width, int height) => [];
}

/// <summary>
/// The Zwift app, which enables the left Click just by pairing it (for about a day). The bridge only starts it through
/// its own launcher (signed in already), presses its start button (found by its words), waits until the app has talked
/// to the puck, and closes it again.
/// </summary>
public interface IZwiftApp
{
    /// <summary>The launcher is there.</summary>
    bool IsInstalled { get; }
    /// <summary>The game itself runs (started by the user or by the bridge).</summary>
    bool IsRunning { get; }
    /// <summary>When the Zwift app last connected the puck at <paramref name="address"/> (from its logs), or null.</summary>
    DateTime? LastPairedUtc(string address);
    /// <summary>
    /// Starts the Zwift app and waits until it has connected the puck at <paramref name="address"/> (the user wakes it
    /// with a press); true when it did. Gives up after a few minutes. <paramref name="pressNow"/> is called once, when the
    /// app looks for devices: then is the time for the press. Leaves the app running: <see cref="CloseAsync"/> follows.
    /// </summary>
    Task<bool> PairAsync(string address, Action pressNow, CancellationToken ct);
    /// <summary>
    /// Closes what <see cref="PairAsync"/> started: its window goes at once; the task ends when the app has quit (it takes
    /// a few seconds more: it signs out and lets the puck go), or was ended.
    /// </summary>
    Task CloseAsync();
}

/// <summary>A Bluetooth LE peripheral that the platform keeps connected (reconnects by itself) while <see cref="RunAsync"/> runs.</summary>
public interface IDeviceLink : IAsyncDisposable
{
    /// <summary>Connected and set up (services found, notifications on).</summary>
    bool IsReady { get; }
    event Action<bool>? ReadyChanged;
    /// <summary>Keeps the device connected until cancelled.</summary>
    Task RunAsync(CancellationToken ct);
}

/// <summary>
/// FTMS smart trainer. The command loop takes control (Request Control + Start) when there is a desired command,
/// sends the latest one (again after a reconnect) and gives control back (FTMS Reset) when it is cleared.
/// </summary>
public interface ITrainerDevice : IDeviceLink
{
    IndoorBikeData? LastData { get; }
    DateTime LastDataUtc { get; }
    bool HasControl { get; }
    TrainerCommand? Desired { get; }
    void SetDesired(TrainerCommand? command);
    Task CommandLoopAsync(CancellationToken ct);
    /// <summary>Gives control back to the trainer (FTMS Reset), used on exit.</summary>
    Task ReleaseAsync();
}

/// <summary>
/// A Zwift Click v2 puck: handshake, button edges, battery (0x19 notifications), keep-alive RESET while
/// <see cref="KeepAwakeWhen"/> says so and <see cref="RestWhen"/> does not (see ZwiftClick and docs/macos.md for the
/// protocol and its quirks). The left puck needs its RESET before it locks, about 50 s after connecting, unless the
/// Zwift app has enabled it (<see cref="Unlock"/>, <see cref="ClickKeepAlive.Auto"/>).
/// </summary>
public interface IClickDevice : IDeviceLink
{
    /// <summary>Connected right now (a sleeping Click stays set up but is not connected).</summary>
    bool IsConnected { get; }
    /// <summary>Connected, or reconnecting after a planned keep-alive RESET.</summary>
    bool IsAvailable { get; }
    int ResetsSent { get; }
    int ResetsRecovered { get; }
    int? BatteryPercent { get; }
    string BatterySource { get; }
    DateTime BatteryUtc { get; }
    Func<bool> KeepAwakeWhen { get; set; }
    /// <summary>
    /// True: no keep-alive RESET is needed now (the right puck while the left one is connected and enabled: it does not
    /// sleep then); when it turns false, the RESET comes at the next pause in the presses.
    /// </summary>
    Func<bool> RestWhen { get; set; }
    /// <summary>
    /// True (given the time since this puck connected): a RESET that is due waits (the right puck while the left one's
    /// unlock is being decided, <see cref="LeftUnlockCheck.RightWaits"/>).
    /// </summary>
    Func<TimeSpan, bool> ResetWaitsWhen { get; set; }
    /// <summary>What the left puck's frames say about its Zwift unlock on this connection (Unknown on the right puck).</summary>
    ClickUnlock Unlock { get; }
    /// <summary>
    /// True: a pairing the bridge trusts vouches for the left puck (the bridge's own Zwift step paired it lately and it
    /// was not seen not enabled since), so a connection with no unlock challenge at all counts as enabled
    /// (<see cref="LeftUnlockCheck"/>). Asked every half second: keep it cheap.
    /// </summary>
    Func<bool> VouchedWhen { get; set; }
    /// <summary>False: the puck is let go so that it can fall asleep; true: it is connected whenever it advertises.</summary>
    Func<bool> ConnectWhen { get; set; }
    /// <summary>
    /// Optional path to an external program the bridge runs to answer the puck's unlock challenge: it is given the
    /// challenge frame as a hex argument (<c>&lt;helper&gt; sign &lt;hex&gt;</c>) and prints the hex of the bytes to
    /// write back. Empty: a <c>click-unlock-helper*.exe</c> next to the bridge, if any (<see cref="UnlockHelperFile"/>); null: never (another
    /// <see cref="ClickUnlockMethod"/> was chosen). The bridge works without it and ships no such program.
    /// </summary>
    string? UnlockHelper { get; set; }
    /// <summary>After the handshake, send the official app's init GET (<see cref="ZwiftClick.InitGet"/>, <see cref="BridgeConfig.ClickSendInitGet"/>).</summary>
    bool SendInitGet { get; set; }
    /// <summary>Buttons that went down (rising edges only).</summary>
    event Action<ClickButtons>? Pressed;
    event Action<ClickButtons>? Released;
}

/// <summary>A device on the bike that counts the crank's turns: a power meter, or a cadence sensor.</summary>
public interface ICadenceDevice : IDeviceLink
{
    /// <summary>The cadence from its last counters; null before its first ones since it connected.</summary>
    double? LastCadence { get; }
    /// <summary>Delivered data within the last few seconds.</summary>
    bool IsFresh { get; }
    /// <summary>
    /// False: the device is let go, so that it can fall asleep and another app (its maker's own, say) can connect to it;
    /// true: it is connected whenever it advertises.
    /// </summary>
    Func<bool> ConnectWhen { get; set; }
}

/// <summary>Cycling Power meter on the bike (power and crank cadence).</summary>
public interface IPowerMeterDevice : ICadenceDevice
{
    int? LastPowerW { get; }
    /// <summary>Its readings' mean over the last <paramref name="seconds"/> (<see cref="PowerAverage"/>); null before the first one.</summary>
    int? AveragePowerW(double seconds);
    /// <summary>The same mean of the left pedal's own watts; null when the meter sends no balance (a single-sided one).</summary>
    int? AverageLeftW(double seconds);
}

/// <summary>
/// Registers mDNS services and keeps them registered (no network yet, a new address, the responder restarted);
/// unregisters them when disposed.
/// </summary>
public interface IMdnsAdvertiser : IDisposable
{
    string? HostName { get; }
    IPAddress? Address { get; }
    /// <summary>Every service asked for is registered now.</summary>
    bool IsRunning { get; }
    /// <summary>Why not everything is registered now, short enough for the overlay; null when it is.</summary>
    string? Problem { get; }
    /// <summary>
    /// The DirCon trainer (_wahoo-fitness-tnp._tcp) with its own host record, as MyWhoosh expects. False when it is not
    /// registered yet (<see cref="Problem"/> says why): it keeps trying.
    /// </summary>
    bool Start(string instanceName, int port, string serial);
    /// <summary>Any other service (here _openbikecontrol._tcp) with TXT records "key=value"; kept up like the trainer.</summary>
    bool StartService(string instanceName, string type, int port, params string[] txt);
}

/// <summary>The primary screen, in the pixels a capture returns (on Retina, physical pixels).</summary>
public interface IScreen
{
    (int Width, int Height) Size { get; }
    /// <summary>32-bit BGRA pixels of a region of the primary screen; <paramref name="stride"/> = bytes per row.</summary>
    byte[] Capture(int x, int y, int width, int height, out int stride);
    /// <summary>Saves a JPEG of the whole screen into <paramref name="dir"/>; returns its path.</summary>
    string SaveJpeg(string dir, string tag);
}

/// <summary>The mouse, in <see cref="IScreen"/> coordinates. Each call puts the pointer back where it was.</summary>
public interface IPointer
{
    /// <summary>Left click at (x, y).</summary>
    void Click(int x, int y);
    /// <summary>Wheel turned at (x, y): <paramref name="notches"/> &gt; 0 = up (or right with <paramref name="horizontal"/>).</summary>
    void Wheel(int x, int y, int notches, bool horizontal = false);
    /// <summary>Left button held from (x1, y1) to (x2, y2) in small steps over about <paramref name="ms"/>.</summary>
    void Drag(int x1, int y1, int x2, int y2, int ms = 300);
}

/// <summary>Keyboard keys for the app in front (MyWhoosh on Windows ignores them; kept for other apps).</summary>
public interface IKeyboard
{
    /// <summary>Key down; returns what happened, for the log.</summary>
    string Down(string key);
    string Up(string key);
}

/// <summary>An app the bridge can start (MyWhoosh).</summary>
public interface IAppLauncher
{
    bool IsRunning { get; }
    /// <summary>Starts the app; false when that could not be done.</summary>
    bool Launch();
}

/// <summary>Which app is in front (junction clicks only go to MyWhoosh).</summary>
public interface IForegroundApp
{
    /// <summary>Process name of the front window's app, or "?".</summary>
    string ProcessName { get; }
}
