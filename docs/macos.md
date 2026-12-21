# macOS support: architecture and port status

The macOS app lives in `src/TrainerBridge.Mac` (`net10.0-macos`) and runs the same `TrainerBridge.Core` engine as
Windows through `IPlatform` (see [mac/README.md](../mac/README.md) for build and setup instructions).

**Current status (Milestone 1, released as `mac-v0.1.0`):** FTMS trainer, right & left Zwift Click v2, Cycling Power meter, CSC cadence sensor,
in-process Bonjour (`DNSServiceRegister`) for DirCon and OpenBikeControl, menu bar icon (`NSStatusItem`), click-through
HUD (`NSPanel`), and MyWhoosh process detection/launch (`NSWorkspace`) are implemented. Screen-based features
(`IScreen` / ScreenCaptureKit, `IPointer` / CGEvent, `ITextReader` / Vision, `IZwiftApp`, cinema mode, and cross-platform
unit tests) remain for Milestone 2.

## How it works now

Everything platform-independent is in `src/TrainerBridge.Core` (`net10.0`), including the engine itself. It needs
the operating system only through the interfaces from [`Platform/IPlatform.cs`](../src/TrainerBridge.Core/Platform/IPlatform.cs):

| Interface | What it does | Windows implementation |
|---|---|---|
| `IPlatform` | creates the devices and mDNS, provides the screen, mouse and keyboard | `src/TrainerBridge/Platform/WindowsPlatform.cs` |
| `ITrainerDevice` | FTMS trainer: keeps the link, `SetDesired(TrainerCommand)` + command loop, Indoor Bike Data, `ReleaseAsync` | `Ble/TrainerClient.cs` (WinRT) |
| `IClickDevice` | a Click v2 puck: presses and releases, battery, keep-alive RESET while `KeepAwakeWhen()` and not `RestWhen()`; the left puck's Zwift unlock (`Unlock`, from `LeftUnlockCheck`) | `Ble/ClickClient.cs` (WinRT) |
| `IPowerMeterDevice` | power meter: power and cadence | `Ble/PowerMeterClient.cs` (WinRT) |
| `IMdnsAdvertiser` | advertises DirCon (`_wahoo-fitness-tnp._tcp` with its own host record) and OpenBikeControl | `Net/MdnsAdvertiser.cs` (`dns-sd.exe`) |
| `IScreen` | size of the primary screen, capture of a rectangle in BGRA, JPEG of the whole screen | `WinScreen` (GDI) |
| `IPointer` | click, wheel and drag at a point, then move the cursor back (or park it out of sight) | `WinPointer` (SetCursorPos + SendInput) |
| `IKeyboard`, `IForegroundApp` | keys; name of the foreground process | `WinKeyboard`, `WinForeground` |
| `IAppLauncher` (`MyWhoosh`) | is MyWhoosh running; start it (the offer on a woken Click) | `WinApp` (process name, `shell:AppsFolder`) |
| `ITextReader` (`Text`, optional) | text in a region of the screen: the rider's name and weight in MyWhoosh (null = not read, `RiderMassKg` is used); `Lines` with each word's box, to find a button by its words | `WinOcr` (Windows.Media.Ocr); on macOS the Vision framework (`VNRecognizeTextRequest`) |
| `IZwiftApp` (`Zwift`, optional) | `ClickUnlockBy: Zwift`: start the Zwift app, wait until it has connected the left Click, close it; when it last did (its log) | `WinZwift` (launcher, LET'S GO by OCR, `%LOCALAPPDATA%\Zwift\Logs\Log.txt`, WM_CLOSE); on macOS the same with `open -a Zwift` and its log under `~/Library` (not looked at) |

| Core file | What is inside |
|---|---|
| `Engine/BridgeEngine.cs` | the engine: virtual trainer for MyWhoosh, ERG, gears, Click, turns, the window (`Overlay()`), `Status()` |
| `JunctionChooser.cs` + `JunctionDetector.cs` | junctions: find the tiles in a screenshot, click the right one, check that it got selected |
| `DirCon/*`, `ObcServer.cs` | Wahoo Direct Connect server (virtual FTMS trainer + Cycling Power) and OpenBikeControl |
| `Ftms.cs`, `CyclingPower.cs`, `ZwiftClick.cs`, `TrainerCommand.cs` | FTMS, Cycling Power and Zwift Click v2 protocols |
| `Gears.cs` | gears and physics, `TrainerSim` mode |
| `Cinema.cs` | cinema mode: which full-screen app counts as a film, the patience before it switches, the ride's clock on the badge |
| `BridgeConfig.cs`, `BridgeState.cs`, `OverlayState.cs`, `Log.cs` | settings, state, what the window shows, log |

How it is wired up in the Windows app (`BridgeApp.cs`): `new BridgeEngine(cfg, new WindowsPlatform())`, then
`engine.Start()`; the gear window draws `engine.Overlay()`, the badges above the tiles come from `engine.Junctions.Find()`.
The `JunctionChooserTests` tests run the junction logic through fake `IScreen`/`IPointer`; they show
how to substitute the platform.

`ControlServer.cs` / `ControlClient.cs` (commands to the running bridge over TCP on localhost) are portable too, even
though they live in the app. The data folder is `Environment.SpecialFolder.ApplicationData` + `TrainerBridge`; on macOS this is
most likely `~/.config/TrainerBridge/` (check on the Mac; for a Mac app `~/Library/Application Support` is more fitting).

## Platform mapping (Windows vs. macOS)

`src/TrainerBridge.Mac` (`net10.0-macos`) implements `IPlatform` (`Platform/MacPlatform.cs`):

| What | Windows (`src/TrainerBridge`) | macOS (`src/TrainerBridge.Mac`) |
|---|---|---|
| Bluetooth LE | `Ble/*` (WinRT), the `scan`/`*-test` commands in `Tests.cs` | **Done (M1):** `Ble/*` on CoreBluetooth (`MacBleCentral`, `MacTrainerDevice`, `MacClickDevice`, `MacPowerMeterDevice`, `MacCadenceDevice`) |
| mDNS | `Net/MdnsAdvertiser.cs`: a child `dns-sd.exe`, the process is tied to a job object | **Done (M1):** `Net/MacMdnsAdvertiser.cs` using in-process `DNSServiceRegister` / `DNSServiceRegisterRecord` (auto-unregistered on exit/crash) |
| Tray icon, gear window | `TrayContext` in `BridgeApp.cs`, `Ui/OverlayForm.cs` | **Done (M1):** `Ui/AppDelegate.cs` (`NSStatusItem`) + `Ui/OverlayPanel.cs` / `OverlayView.cs` (borderless non-activating click-through `NSPanel`) |
| Badges above the tiles, menu hints | `Ui/ScreenHints.cs`, `Ui/FrameForm.cs` | **Planned (M2):** always-on-top windows driven by `engine.Junctions.Find()` and `MenuNavigator` |
| Cinema mode | `Platform/FullScreenApp.cs` (the front window fills its screen), `Ui/CinemaBadge.cs`, `Platform/AppSound.cs` (Core Audio) | **Planned (M2):** front app/window frame (`NSWorkspace`, `CGWindowListCopyWindowInfo`); Core Audio process tap (macOS 14.2+) or `CinemaMute` off |
| Screen capture, click | `WinScreen`, `WinPointer` | **Planned (M2):** ScreenCaptureKit + `CGEventPost` (currently `NullScreen` / `NullPointer` / `NullForegroundApp` stubs) |
| Keyboard | `WinKeyboard` (SendInput) | **Stub (`NullKeyboard`):** MyWhoosh does not see programmatic key presses anyway |
| Console for a WinExe, install over SSH | `Program.cs` (`AttachConsole`), `scripts/laptop.ps1` | not needed |

## Pitfalls that matter on the Mac too

### Bluetooth
- **macOS does not show devices' Bluetooth addresses.** CoreBluetooth gives its own peripheral identifier (a UUID,
  different on each computer). `TrainerAddress` / `ClickAddress` will not work there: look for the trainer by the FTMS
  service `0x1826` in the advertisement, for the right Click v2 by Zwift's manufacturer data (`0x094A`, first byte `0x0A`;
  the left one has `0x0B`), and store the CoreBluetooth identifier in the settings (as `scan` does now, only
  with a UUID instead of an address).
- **The Click v2 falls asleep after ~66 s without presses**; the handshake and reads do not wake it. Unless the left
  Click is connected and enabled (then neither sleeps), the bridge sends a RESET (opcode `0x18` in sync RX) every ~50 s
  after connecting; the Click reboots and is back online in 3–5 s.
  On Windows it helps that the GATT session is not closed while the Click sleeps and Windows reconnects it by itself,
  whereas a fresh connection to a Click that has just woken up often fails. The CoreBluetooth equivalent is
  not to cancel `connect` to the peripheral: the connection request does not expire and fires when the Click shows up.
  After a reconnect you have to subscribe to the characteristics again and repeat the handshake.
- **The left Click v2 locks without the Zwift app** about 50 s after connecting (firmware 1.0.1: no lock frame, the
  presses just stop). Pairing it once in the Zwift app enables it for about a day; whether it is enabled shows in its
  unlock challenges (`LeftUnlockCheck`: enabled, one at about +4 s; not, a repeat about 16 s later; one after 30 s
  says nothing, an enabled puck sends one now and then). Enabled, it needs
  no RESET, and the right Click does not sleep while the left one is connected.
- **Click battery**: the Battery Level characteristic always reports 100 %; the real charge is in the `0x19` messages
  (protobuf, field 2), in steps of 12.5 %.
- **The D500 V2 drops the first connection after about 2 s**: that is how the trainer behaves, short drops have to be tolerated.
- The trainer accepts only one controller: MyWhoosh must not connect to it directly, only to the bridge.

### MyWhoosh and the network
- MyWhoosh finds the bridge via Bonjour: `_wahoo-fitness-tnp._tcp`, the host name in the SRV record is the service name
  with hyphens, IPv4 only, TXT `ble-service-uuids=0x1826,0x1818`, `serial-number` digits only.
  Details are in `PLAN.md` and `Net/MdnsAdvertiser.cs`.
- MyWhoosh does not enable indications on `2AD9`, yet it needs the reply to a Control Point command both in the write
  response (`ReplyInWriteResponse`) and as a `2AD9` notification, sent anyway (`NotifyAlways`; the engine repeats the
  last reply every second, as qdomyos-zwift does). Without the notification it never takes control: no ERG targets
  at all (and after RequestControl nothing else), only a rare reconnect of its own sometimes got it going.
- MyWhoosh sends grades (`SetSimulation`) only while the avatar is moving, and not at all if Gradient is off.
- Steering and buttons go through OpenBikeControl (`_openbikecontrol._tcp`); in every MyWhoosh session the
  OpenBikeControl icon → Yes has to be pressed once (the bridge does it on the device screen: `AutoObc`).

### Junctions
- A turn can be chosen only by clicking the tile with the mouse: there is no key, no OpenBikeControl button (MyWhoosh
  accepts 0x12/0x13 but does nothing), and no MyWhoosh Link message for it.
- `JunctionDetector` is tuned on MyWhoosh screenshots on Windows at 1920×1080 (sizes are fractions of the screen height).
  On a Mac with Retina the capture is in pixels (×2), while windows and `CGEvent` work in points: do not mix up the scale
  and the origin (for `NSWindow` it is at the bottom left, for `CGEvent` at the top left). The MyWhoosh interface on the Mac
  may differ: capture your own junctions (`ScreenshotOnLetterButtons: true` saves a screenshot when
  Z/Y/A is pressed) and add them to `tests/TrainerBridge.Tests/Data`.
- After a direction change MyWhoosh shows a wide banner of the same blue above the tiles; the detection takes it into account.

### macOS permissions
- Bluetooth (`NSBluetoothAlwaysUsageDescription` in Info.plist);
- "Local Network" (macOS 15+ asks for it for Bonjour and the TCP server);
- "Screen Recording" — to capture the tiles;
- "Accessibility" — for programmatic mouse clicks.

## Tests

The test project is currently `net10.0-windows`: the junction screenshots in `JunctionTests` are read via System.Drawing.
For the tests to run on a Mac: read the images with a cross-platform library (ImageSharp, SkiaSharp) and switch the project
back to `net10.0`, or move the screenshot tests to a separate Windows-only project. The other tests (physics, FTMS,
DirCon, OpenBikeControl, Click) do not depend on Windows.
