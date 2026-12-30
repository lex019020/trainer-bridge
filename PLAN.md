# Trainer Bridge — plan for a personal utility: ERG and custom gears from the Zwift Click v2 for MyWhoosh

> **A working log, kept as written.** It starts with the plan of 2026-11-13 and goes on, day by day, with what was
> tried, measured on the rides and decided. Older sections describe what was true then; what the bridge does now is in
> [README.md](README.md). The verified facts about the trainer, the Clicks, DirCon and MyWhoosh's screens are here.

A plan for a separate Claude Code session. Written 2026-11-13 from a live check on the laptop by the TV.
It began as a personal utility; it is free software under the GPL-3.0 now (public since 2026-12-01). Device addresses
and the computer name are replaced here with placeholders: the real ones go in `config.json` and `scripts\laptop.host`.

## Goal

A small Windows program on the laptop by the TV that does what BikeControl offers as paid features, for free:

1. **ERG works.** MyWhoosh workouts hold the target power on the trainer.
2. **Custom virtual gears from the right-side Zwift Click v2** in free ride: "+" up, "B" down.
   The difference between the easiest and the hardest gear should be felt immediately.

MyWhoosh 6.3 itself does not control the Van Rysel D500 V2 trainer (gears 1–30 change nothing, ERG doesn't work either).
Why is unknown, and it doesn't need fixing: MyWhoosh will connect to our virtual trainer.

## What has been checked (2026-11-13)

### The laptop by the TV
- Access: `ssh <laptop>` from the developer's computer (an alias in `~/.ssh/config`, key-based login).
  User `user` is an administrator, the SSH session is elevated.
- Windows 11 Enterprise LTSC (no Microsoft Store), PowerShell 5.1, installed: .NET 10 runtime and WindowsDesktop 10,
  Intel Wireless Bluetooth, Apple Bonjour (service running), winget. Ethernet network, Private profile, DHCP address.
- **Bluetooth LE works straight from an SSH session** (WinRT API, checked). GUI windows only in the user's interactive
  session: launched through a one-off scheduled task with `LogonType Interactive`
  (done in `scripts/laptop.ps1`, function `Invoke-InUserSession`).
- PowerShell is best passed over SSH as `-EncodedCommand` (UTF-16LE in base64) — that way quotes and `$` don't break.

### Devices
| Device | BLE address | What matters |
|---|---|---|
| Van Rysel D500 V2 trainer, name `D500V2-xxxx` | `F8:E4:E9:xx:xx:xx` | FTMS `0x1826`, Cycling Power `0x1818`, CSC `0x1816`, Device Info, Nordic DFU, Zwift service `00000001-19ca-4651-86e5-fa29dcdd09d1`, `8ce5cc01-0a4d-11e9-ab14-d663bd873d93`, Nordic UART `6e400001-…` |
| Zwift Click v2, right side, name `Zwift Click` | `CC:0A:DF:xx:xx:xx` | service `0000fc82-0000-1000-8000-00805f9b34fb`; the left side is not used (it needs unlocking through Zwift) |
| Power meter on the bike | `xx:xx:xx:xx:xx:xx` | Cycling Power + manufacturer service `5b774111-d526-7b9a-4ae7-e59d015d79ed`; optional |
| Heart rate monitor | — | MyWhoosh connects it itself, not our concern |

### The trainer's FTMS (read and checked live)
- Characteristics: `2AD9` Control Point (Write, WriteWithoutResponse, Indicate), `2AD2` Indoor Bike Data (Notify),
  `2ADA` Machine Status (Notify), `2AD6` resistance range, `2AD5`, `2AD8` power range, `2ACC` Feature.
- Target features `0x0000A00C`: ResistanceTarget, PowerTarget, IndoorBikeSimulation, SpinDown. Machine features `0x00004003`.
- Power 0..1500 W, step 1. Resistance 0..10, step 0.1.
- **Live test from the laptop** (MyWhoosh closed, a person pedaling): Request Control → success; Start → success;
  Set Target Power 100 W → power held at 99–101 W at cadence 79–101; 250 W → 241–253 W at cadence 63–86;
  Set Indoor Bike Simulation → success; Reset → control released. The person felt the difference.
- Ready working code: `reference/ftmsprobe/Program.cs` (connect by address, read, subscribe, write to Control Point,
  parse Indoor Bike Data and Machine Status). Use it as the base.

### MyWhoosh 6.3.0 (MSIX)
- **Opens the trainer's FTMS exclusively**: while MyWhoosh is connected to the trainer, our `OpenAsync(SharedReadAndWrite)` gets
  `SharingViolation`. So the bridge must take the trainer first, and MyWhoosh must not connect to the real D500.
- Settings → Equipment: Virtual Shifting On, Direct Connect On, Auto Connect On, ANT+ Off, Gradient 50 %, Gear Step Size 50 %,
  and there is a "Reset H/W Save Data" button (resets the saved devices).
- Direct Connect is connecting trainers over the network (the Wahoo DirCon protocol). Through it MyWhoosh will see our bridge.
- MyWhoosh discovers network devices through Bonjour (without Bonjour it did not find BikeControl).

### BikeControl 7.5
- Installed in `%LOCALAPPDATA%\Programs\BikeControl`. The Base version is bought; gears are the Pro subscription.
- Trainer control through BikeControl works fine, so the "MyWhoosh → virtual trainer → real trainer" setup
  works on this laptop.
- **Do not run it at the same time as the bridge**: the Click accepts only one connection, and the trainer also keeps a single controlling client.

## Architecture

```
Zwift Click v2 (right) ───BLE──►┌────────────────┐──BLE FTMS──► Van Rysel D500 V2
                                │ trainer-bridge │
Power meter (optional) ────────►│  (laptop)      │
                                └───────▲────────┘
                                        │ DirCon over TCP, mDNS _wahoo-fitness-tnp._tcp
                                        │
                                    MyWhoosh (Direct Connect)
```

- The bridge is a BLE central for the Click and the trainer (WinRT `Windows.Devices.Bluetooth`) and a DirCon server
  that presents MyWhoosh with a virtual FTMS trainer "Trainer Bridge".
- In MyWhoosh: Virtual Shifting **Off**, connect "Trainer Bridge" through Direct Connect as the controllable trainer.
  Remove the real D500 from MyWhoosh's saved devices ("Reset H/W Save Data" and reconnect only what is needed).

## Behavior

The design of 2026-11-13 (power targets, 85 kg, Indoor Bike Data 4 times a second). Since then the gears ride the
trainer's own simulation mode (`TrainerSim`), the weight is read in MyWhoosh and the data goes out twice a second:
see "Iteration 2" and README.

### ERG (workouts)
MyWhoosh sends Set Target Power → the bridge passes it to the trainer as is, limited to 0..1000 W.
Gears do not affect power in ERG (as in Zwift), they are only logged.

### SIM (free ride) — custom gears
MyWhoosh sends Set Indoor Bike Simulation (wind, grade, crr, cw). The bridge computes the target power taking the gear into account
and sends the trainer Set Target Power:

- virtual speed: `v = cadence / 60 × gear_ratio × wheel_circumference` (default circumference 2.105 m);
- power: `P = (m·g·(crr·cos θ + sin θ) + 0.5·ρ·CdA·(v + w)²) · v`, where `θ = atan(grade × gradient_factor)`,
  `m` is the weight of the rider with the bike (a setting, default 85 kg), `ρ` = 1.225, `CdA` is taken from MyWhoosh's `cw`
  or from a setting;
- smoothing (exponential average and rate-of-change limit), limits 0..1000 W,
  at cadence < 20 — a light load;
- fallback mode (a flag in the settings): instead of power, send the trainer a simulation with a shifted grade
  `grade + k × (gear − neutral)`. Compare how they feel and keep the better one.

Gear table: 24 gears, ratios roughly from 0.75 to 5.5 (like Zwift's virtual gears),
starting from the 12th. "+" up, "B" down, hold to repeat (optional).

### Data to MyWhoosh
- Indoor Bike Data about 4 times a second: power (from the trainer or from the power meter — a setting), cadence,
  speed (virtual).
- FTMS Control Point responses (`0x80`, request code, result): Request Control, Reset, Start/Stop, Set Target Power,
  Set Indoor Bike Simulation, Set Target Resistance (pass it on or answer "not supported"), Wheel Circumference,
  Spin Down (not supported — calibration is done in OneLap Fit).
- Machine Status (target power changed, etc.) — if MyWhoosh expects it.

### Safety
- On exit, crash or MyWhoosh disconnect — Reset to the trainer (release control).
- Watchdog: if no commands come from MyWhoosh for a long time, switch to a light flat simulation.
- An upper power limit.

### Gear number on screen
MyWhoosh won't show our gear number. A small always-on-top window (WinForms, frameless, semi-transparent):
the gear number and the ERG/SIM mode. Plus a tray icon (optional) and a log file.

## Zwift Click v2 protocol (right side, no unlock)

Source — the BikeControl sources (`github.com/OpenBikeControl/bikecontrol`). Versions after the `gpl3` tag are under the
Non-Commercial License (personal non-commercial use), earlier ones under GPL-3.0. Write our own code in C#,
do not copy whole files. Files needed: `lib/bluetooth/devices/zwift/constants.dart`, `zwift_device.dart`,
`zwift_ride.dart`, `zwift_clickv2_right_side.dart`, `controller_keep_alive.dart`.

- Service `0000fc82-0000-1000-8000-00805f9b34fb`. Characteristics: async `00000002-19ca-4651-86e5-fa29dcdd09d1`
  (Notify), sync RX `00000003-19ca-4651-86e5-fa29dcdd09d1` (Write without response),
  sync TX `00000004-19ca-4651-86e5-fa29dcdd09d1` (Indicate).
- Handshake: subscribe to async (notify) and sync TX (indicate), write `52 69 64 65 4F 6E` ("RideOn") to sync RX.
  The right-side Click v2 answers "RideOn" + `02 03`.
- Messages: the first byte is the opcode. Buttons come with the CONTROLLER_NOTIFICATION opcode (take the exact value from the
  `Opcode` enum in BikeControl; for the Zwift Ride it is `0x23`). Then the protobuf `RideKeyPadStatus`, field 1 is `buttonMap` (varint).
  A button is pressed when its bit **is 0** (`PlayButtonStatus.ON = 0`) — check live.
  Bits needed: `B_BTN = 0x00020`, `SHFT_UP_R_BTN = 0x01000` (this is "+"). Catch the press edge.
- Battery is a separate opcode. Whether the right-side Click needs a keep-alive — see `controller_keep_alive.dart`;
  test a 30+ minute ride without drops. The Click falls asleep without presses — reconnect when it shows up again.

## DirCon server (Direct Connect in MyWhoosh)

- **mDNS**: register `_wahoo-fitness-tnp._tcp` on our TCP port (for example, 36866) with TXT:
  `ble-service-uuids` (FTMS `0x1826`, maybe also `0x1818`), `mac-address`, `serial-number`.
  Bonjour is installed, so the simplest is a child process `dns-sd.exe -R …` (check that it is in System32)
  or P/Invoke `dnssd.dll` `DNSServiceRegister`. Fallback — Windows `DnsServiceRegister` from `dnsapi.dll`.
- **Protocol** (cross-check against `src/devices/dircon/` in `github.com/cagnulein/qdomyos-zwift`, GPL-3.0, and BikeControl's constants):
  a 6-byte header — version = 1, message id, sequence number, response code, length (uint16 big-endian), then the data.
  Messages: `0x01` Discover Services, `0x02` Discover Characteristics, `0x03` Read, `0x04` Write,
  `0x05` Enable Notifications, `0x06` Notification (from the server, unsolicited). UUIDs are 16 bytes.
  Response codes: 0 — success, 5 — operation not supported, 7 — unknown protocol version.
- Expose the FTMS service `0x1826` with characteristics `2ACC`, `2AD2`, `2AD6`, `2AD8`, `2AD9`, `2ADA`
  (features as on the real trainer: PowerTarget, ResistanceTarget, IndoorBikeSimulation).
  Add Cycling Power / CSC only if MyWhoosh won't connect without them.
- MyWhoosh connected to BikeControl through the laptop's LAN address, not 127.0.0.1. If Windows Firewall
  gets in the way — a rule for our exe on the Private profile (one UAC prompt; ask the user).
- Log every MyWhoosh command to the Control Point — this is the main debugging tool.

## Technologies and structure

- .NET 10, C#, `net10.0-windows10.0.19041.0`; WinRT BLE; `TcpListener`; WinForms for the gear window.
  At first one framework-dependent build (the required runtimes were on the laptop); since 0.2.0 one self-contained
  `TrainerBridge.exe` (`scripts\release.ps1`).
- `TrainerBridge` — the app; `TrainerBridge.Core` — pure logic (FTMS encoding, DirCon, Click parsing,
  gear physics); `TrainerBridge.Tests` — xUnit.
- Settings — `%APPDATA%\TrainerBridge\config.json`: trainer and Click addresses, weight, wheel circumference, gear table,
  grade factor, power maximum, smoothing, power source. Logs — `%APPDATA%\TrainerBridge\logs`.
- `scripts/laptop.ps1`: build on the developer's computer, copy to the laptop with `scp`,
  restart through a scheduled task in the interactive session.

## Stages (each ends with a live check on the laptop)

0. **Project.** Folder `D:\vs_repos\trainer-bridge`, `git init`, local only (ask whether a private GitHub repository
   is wanted). Use `reference/ftmsprobe` as the base.
1. **Trainer client.** Connect by address, open FTMS exclusively, Request Control, power and simulation,
   parse Indoor Bike Data. Command `trainer-test`. Active tests only when the person has said they are on the bike and pedaling.
2. **Click client.** Connect, handshake, log presses. Command `click-test`: the person presses "+" and "B" — it shows in the log.
3. **Gears and physics.** Unit tests: on the flat at 90 rpm, gears 1 and 24 give clearly different power
   (around 60 and 400 W).
4. **DirCon and mDNS.** MyWhoosh sees "Trainer Bridge" in Direct Connect, shows power and cadence;
   in an ERG workout the trainer holds the power.
5. **SIM and gears together.** In free ride the gears change the load, the gear window shows the gear number.
6. **Reliability.** Reconnects (the trainer and the Click fall asleep), releasing control on exit, startup order
   (the bridge first, then MyWhoosh), a shortcut and, optionally, autostart.
7. **MyWhoosh instructions.** Virtual Shifting Off, Direct Connect On, "Reset H/W Save Data", connect
   "Trainer Bridge" (trainer, power, cadence), the heart rate monitor directly, the power meter optionally,
   BikeControl closed (whether to uninstall it is up to the user).

## How to check over SSH

- BLE commands can be run straight from SSH. The gear window only through a scheduled task in the user's session.
- A laptop screenshot: a one-off scheduled task runs
  `conhost.exe --headless powershell.exe -NoProfile -WindowStyle Hidden -EncodedCommand …` with a script
  (`SetProcessDPIAware`, `Graphics.CopyFromScreen` over `SystemInformation.VirtualScreen`, save a PNG to `%TEMP%`),
  then `scp` it back and delete the file on the laptop.
- Active tests change the trainer's resistance: only on the person's command, when they are on the bike,
  and when MyWhoosh is not holding the real trainer.
- **Do not print secrets**: MyWhoosh's `GameData.sav` stores the account password (in Base64), BikeControl's `shared_preferences.json`
  stores login tokens. Do not print these files.

## Questions for the user at the start of the session

- The folder name and whether a private GitHub repository is wanted.
- How many gears and what range (default 24, as in Zwift), the weight of the rider with the bike.
- Power source in MyWhoosh: the trainer through the bridge or the power meter.
- Keep BikeControl for comparison or uninstall it.

## Done when

Start the bridge from a shortcut → start MyWhoosh. In free ride "+" and "B" change the gear, it shows in the gear window, and the load
between the easiest and the hardest gear is clearly different. In a workout ERG holds the target power.
On exit the trainer is released. A one-hour ride without connection drops.

## Iteration 1 — results (2026-11-13, version 0.1.0)

Works on the laptop by the TV, checked live (details for the user — `README.md`):

| What | How it works | Checked |
|---|---|---|
| Virtual trainer for MyWhoosh | DirCon server (FTMS + Cycling Power), mDNS `dns-sd -P`, host `Trainer-Bridge.local`, port 36868 | MyWhoosh finds it and reconnects by itself after the bridge restarts |
| ERG | MyWhoosh's target → Set Target Power to the trainer (up to 1000 W) | targets of 113–169 W are held within ±2 W, 30/15 intervals |
| ERG intensity | "+"/"B" = ±5 % (50–150 %), a new workout — 100 % | the user likes it |
| Menu frame | follows the button's real outline (`ShapeFinder`: the background flooded from around the item, never across a sharp edge; each corner's radius fitted to a quarter circle), antialiased ring in its own layered window, glides between buttons, live re-check ~30/s, looks every 40 ms after a click until the screen settles; `frames-preview shot.jpg out.png` draws it on a screenshot | 529 items of the reference screenshots: real buttons found exactly; the rest (tabs in a bar, white on white) get a circle / pill; not yet seen live |
| End screens | "unsaved ride" ("Save your Ride (Unsaved)" over the home screen after rides on The Sprinter's Paradise: a taller sheet, buttons 34 px lower) and "level up" (after the ride reward, "Tap anywhere to Claim"); save and exit presses through both | from the bridge's own unknown-screen shots of 2026-11-25/27/28; probes scanned over all 472 saved frames: no false match |
| Hold animation | a ring fills around the held button's badge (menus, Y in a ride), flashes when it fires; B in a ride: a bar in the gear window | not yet seen live |
| ERG / SIM switch | B held 3 s in a ride (the gear window shows SIM \| ERG, the active one highlighted, and B with a ring that fills; the Click is not reset while a button is held): a workout with the gears on a flat road, or free ride with the bridge's own ERG ("+"/B ±10 W, starts at the power ridden now); a new ride or MyWhoosh changing mode ends it | not yet ridden |
| Free ride, 24 gears | `GearMode.TrainerSim`: the trainer computes the physics itself, the bridge rescales grade/crr (×k) and air (×k³) per gear, a shift applies at once (~90 ms until the trainer confirms) | on the trainer as a test stand; not yet felt on the bike (the previous `Power` mode felt like ERG and shifted slowly) |
| After a workout / while MyWhoosh is silent | a flat simulation with gears | works |
| Click v2 right side | handshake `RideOn 02 03`, buttons 0x23; the session is not closed while it sleeps, RESET (0x18) after 45 s idle, only while MyWhoosh is connected | over a 30-minute ride 14/14 RESETs came back; once it fell asleep earlier (hence 45 s) |
| Steering in MyWhoosh | OpenBikeControl (`_openbikecontrol._tcp`, port 36867): hold Z — left, A — right | works; the OpenBikeControl icon → Yes is needed in every MyWhoosh session |
| Gear window | over MyWhoosh at the bottom left, only while MyWhoosh is running; tray with Exit | works |
| Reliability | short BLE drops are tolerated, the trainer is released (Reset) on exit and 5 s after MyWhoosh goes away; a new MyWhoosh session resets the mode | no trainer or MyWhoosh drops over ~1 h of riding in pieces |
| Power meter | the bridge leaves it alone (`PowerSource: Trainer`), MyWhoosh holds it itself | — |

Found along the way (important for changes): the D500 drops the first connection after ~2 s (2026-12-23, all logs: 9 of 12
starts had no drop and were ready in 0.5 to 9.7 s, one start had 17 drops and took 165 s; most links that dropped lasted
1.6 to 2.2 s; it is then back either within 0.8 s or after 9.6 s, counted from the drop, whatever the bridge asks or
rebuilds meanwhile. Why it drops is not known: it went on with no scan running. To try live: a shorter link timeout,
`RequestPreferredConnectionParameters` of Windows 11, in case the 9.6 s is the trainer waiting for the old link); a fresh connection to a Click that
has just woken up often fails (advertising with RSSI −127), while an open Windows session reconnects at once;
MyWhoosh does not subscribe to 2AD9 indications, yet sends ERG targets only after the RequestControl reply arrives as a
2AD9 notification (sent to it anyway and repeated every second; found 2026-11-25: with the reply only in the write
response, ERG stayed silent); a workout waiting for the rider gets no repeated targets (2026-11-28: 113 W once when it
loaded, the next 5 s after the first pedal strokes, 3 minutes later; the bridge's old "20 s without a target = ERG off"
put the rider into gears at the start), so that silence counts only while the rider pedals;
it does not see synthetic keyboard presses (GameInput);
the D500 in simulation mode computes honest physics with a mass of ~75 kg.

Not done / not checked:
- a continuous one-hour ride (there were two rides of ~30 min with bridge restarts between them);
- how the gears feel in the new mode on the bike, and calibration (`TrainerGearRatio` 2.6, `CdA` 0.4);
- autostart (then a desktop shortcut; since 0.2.0 "start with Windows" in the setup);
- the app icon (then the default one; the logo since 0.4.0).

## Iteration 2 — done (after 0.1.0)

| What | How it works | Checked |
|---|---|---|
| `TrainerSim` gears for the D500 | from a ride recording (`logs\ride-*.csv`, a row per second) a model of the trainer was fitted: it handles grade as for ~85 kg, and of the FTMS cw it applies only ~26 %. So the bridge passes the whole force of the virtual bike (rolling + grade + air) as grade at the current flywheel speed, cw = 0.01 | a ~30 min ride: "works nicely"; on climbs the force matches the calculation (13 %, gear 1, 56 rpm → ~150 W) |
| Gear window in free ride | shows the trainer's measured power, not the computed one | — |
| Click keep-alive | RESET 50 s after the Click (re)connects, not in the middle of a series of presses (after a RESET it falls asleep after 66 s even with presses) | rides without falling asleep; the battery drains faster (81 % → 25 % over a few rides) |
| Turns at junctions | MyWhoosh accepts OpenBikeControl 0x12/0x13 but does nothing; there are no keys or Link command for turning (same in BikeControl, issue #228). So Z/A/Y = left/right/straight: the bridge looks for tiles with arrows at the bottom of the screen (`JunctionDetector`, tuned on 1920×1080 screenshots: the blue selected tile ~110 px, pitch ~235 px) and clicks with the mouse; without tiles Z/A move sideways on the road (0x18/0x19) | works: 2026-11-19 on Alula Adventure Loop A it chose "Old Town"; detection checked on screenshots, the blue "You are diverting" banner is not mistaken for a tile |
| Gear window: connection status | a yellow dot while the Click reconnects after a RESET; a "Click battery N %" warning at ≤ 25 % | — |
| Bridge restart | the gear (2 h) and the ERG intensity (30 min, on MyWhoosh's first reconnect) in `state.json` | the gear was restored |
| Badges above tiles | a circle in the button's color (Z red-orange, Y turquoise, A green) on the top edge of each tile, dimmed on the selected one (`JunctionHints`) | on screenshots; not yet seen while riding |
| Click charge | only from 0x19 messages (Battery Level is always 100 %), in steps of 12.5 % | 37 % → 25 % |
| Collaboration | device addresses only in `config.json` (`scan` suggests them), the laptop name in `scripts/laptop.host`, README for a newcomer, `docs/macos.md` | the repository was private with a collaborator by invitation; public under GPL-3.0 since 2026-12-01 |
| Platform interfaces | the engine and junctions in the core (`Engine/BridgeEngine.cs`, `JunctionChooser`), the OS through `Platform/IPlatform.cs`; `WindowsPlatform` is the implementation | behavior on the laptop unchanged; junction tests on a fake screen and mouse |

Analysis of the 2026-11-14 ride (30 min of pedaling, free ride): on grades from 4 % up it is gear 1 almost all the time,
cadence drops from 78 (4–6 %) to 56 rpm (12–16 %), power 100 → 170 W. There aren't enough low gears to spin in zone 1–2
on steep sections — that is honest for 75 kg: at 13 % at 85 rpm and ~120 W you need a gear of ~0.4, while the easiest gear of real road
and gravel groupsets is ~0.73–1.0 (0.75 in the Zwift table).

## Iteration 2 — plan

1. **Check and calibrate the gears** (done over the rides since; see "Gears: what the rides show") while riding: the shift, the feel on the flat and on climbs, comparison with `Power`;
   a one-hour ride and log analysis (`scripts/laptop.ps1 -Summary`). Turns by mouse click are checked; badges — look at them while riding.
2. **Groupset presets** — superseded by "Gears: what the rides show, and the plan (2026-12-01)" below (gear
   tables from easiest / hardest / count); real groupsets stay an idea for later. The first idea (setting `Groupset`, default `Zwift24` — as now). Ratios
   are computed from the chainrings and the cassette, with two chainrings — in order without repeats (like synchronized shifting), "+"/"B" —
   one step at a time; the gear window could show "50×17" instead of the number. Candidates (easiest – hardest):
   - road: Shimano 105/Ultegra 12s 50/34 × 11-34 (1.00–4.55), 52/36 × 11-30 (1.20–4.73);
     SRAM Rival/Force AXS 46/33 × 10-36 (0.92–4.6), 48/35 × 10-33 (1.06–4.8);
   - gravel: SRAM XPLR 1× 40 × 10-44 (0.91–4.0), Shimano GRX 1× 40 × 10-51 (0.78–4.0),
     GRX 2× 48/31 × 11-36 (0.86–4.36), "mullet" 40 × 10-52 (0.77–4.0);
   - for steep climbs: MTB-like 32 × 10-52 (0.62–3.2) or a custom `GearRatios` table.
   Real groupsets themselves don't go below 0.73, so for zone 1–2 at 10 %+ the main lever is softening the grade:
   Gradient in MyWhoosh (50 % — half) or the bridge's `GradeScale`; a preset could get its own `GradeScale` ("difficulty").
3. **Installation and setup without the developer's computer** — done (2026-11-29, 0.2.0). `scripts\release.ps1` builds
   one self-contained `TrainerBridge.exe` (no .NET needed) zipped in `artifacts\` (`-Publish`: a GitHub release with
   it). The setup wizard (`Setup/SetupForm.cs`) opens on the first start (no trainer set), from the tray menu (Setup…,
   then a restart) and with `TrainerBridge.exe setup`:
   - checks (`SystemChecks`, also `setup-checks` as text): Bluetooth LE adapter on, Bonjour installed and running,
     BikeControl not running, MyWhoosh (Store app; its app id becomes `MyWhooshLaunch`), the category of the network the
     bridge announces itself on (MSFT_NetConnectionProfile of that interface) and a firewall rule for the exe (a button:
     netsh as administrator, UAC); the last two only matter for MyWhoosh on another device;
   - devices: an active BLE scan (`DeviceScan` in the core: kind from the advertisement, strongest per kind suggested),
     trainer and right Click chosen in lists or typed (the left Click came with item 5);
   - rider: mass, bike, start gear, gear window corner, ReadRider, AutoConnect, LaunchOffer;
   - MyWhoosh's one-time settings as text (no pictures yet), start at sign-in (HKCU Run), desktop and Start menu shortcuts;
   - `ConfigFile` writes only the keys that differ from the defaults and keeps the rest of config.json.
   Found on the way: on a PC with a VPN adapter (a VPN's 26.x looks like Ethernet with a gateway) the bridge announced
   itself on the VPN address; now home addresses (192.168/16, 10/8, 172.16/12) come first.
   Not done: pictures in the MyWhoosh step, an installer with auto-update (Velopack would need a token for a private
   repository's releases; later the bridge updates itself, see "Updates by themselves").
4. **Navigating MyWhoosh menus with the Click** — done (see below, and "Menu map"). Decided (2026-11-19): do it from screenshots, like the junctions
   (MyWhoosh accepts mouse clicks — confirmed 2026-11-19, work can start). Screenshots of the screens are needed: the user
   takes them with the Y button (`ScreenshotOnLetterButtons`). Off the ride, on a menu screen: "+"/"B" — the adjacent item
   (cursor there, a frame in the bridge's window if MyWhoosh doesn't highlight it itself), A — press, Z — back; tailored to specific screens.
5. **Left-side Click v2** — done (see below).
6. **Click battery** (RESET only when needed since 2026-12-04, see "The left Click without needless RESETs"): a RESET once a minute noticeably drains the Click. Measure the drain per ride; try less often
   (RESET only before it falls asleep, with no presses) or a different keep-alive.
7. Small things: the app icon (done, 0.4.0); do not show the gear window in MyWhoosh's menu while nobody is pedaling (currently it covers the Free Ride tile);
   Click/trainer status in the tray icon tooltip.
8. **macOS** — first release `mac-v0.1.0` (2026-12-21, PR #36, Konstantin): `src/TrainerBridge.Mac` implements
   `IPlatform` with CoreBluetooth, in-process Bonjour (`DNSServiceRegister`), a menu-bar icon and a click-through gear
   window. A 31-minute ride on the D500 with both Clicks and MyWhoosh went without errors (2026-12-21, macOS 26.1,
   Apple Silicon). Releases are manual (`release-mac.yml`, tags `mac-v*`, never "latest"), signed ad hoc, not
   notarized. Not done: the screen (ScreenCaptureKit), the pointer (CGEvent), OCR (Vision), the Zwift app and the
   unlock helper, cinema mode, the setup wizard and settings window, so junctions and menus are off on the Mac;
   Developer ID signing and notarization; Intel Macs untested; see `docs/macos.md`.
9. Optional: the trainer's native virtual gears through its Zwift service (`00000001-19ca-…`, like Zwift Cog) —
   if the feel through FTMS grade stops being good enough. The protocol is scouted (RideOn, bikeSim with the gear
   ratio, envSim with the grade), not implemented.

### Details for items 4–5

1. **Navigating MyWhoosh menus with the Click when a menu is open.** Steering already goes through OpenBikeControl
   (`ObcServer`, Z/A → buttons 0x18/0x19). MyWhoosh 5.7.0 lists menu buttons in App Info too: 0x10 up, 0x11 down,
   0x12/0x13 left/right, 0x14 select, 0x15 back, 0x16 menu, 0x17 home, 0x40 camera (BikeControl marks them
   "not well supported by MyWhoosh yet" — check live). Need to work out how to tell that a menu is open (there is no direct
   signal; candidates: MyWhoosh sends no SetSimulation/ERG — the avatar is standing still; or a "menu" mode on holding a
   Click button), and the layout for the right-side Click (Y, Z, A, B, "+"). MyWhoosh doesn't see keyboard presses.
   First probe (2026-11-13, with the command `TrainerBridge.exe obc 0xID`, MyWhoosh 5.7.0): 0x14 "select" works
   (on the home screen it opened Events — the focus isn't highlighted, by default it's on the first tile; on the connections screen
   it pressed "Ride"), 0x15 "back" and 0x17 "home" got no reaction, 0x11/0x13 — unclear (the focus isn't visible).
   The OpenBikeControl remote has to be enabled with its icon → Yes in every MyWhoosh session; after the bridge restarts MyWhoosh
   reconnected to it by itself in 2026-11 (not seen any more on 2026-11-25: after a restart mid-ride it stayed off; the
   bridge turns it on by itself the next time a device screen shows, `AutoObc`).

   **Menu map (2026-11-24, MyWhoosh 6.3, 1920×1080; explored by clicking with `TrainerBridge.exe click X Y`, screenshots in
   `screenshots/menus`, not in git: they show the name and the calendar).** Coordinates are screen pixels.
   - OpenBikeControl buttons: 0x10–0x13 and 0x14 work, but the focus isn't visible everywhere. World carousel (Free Ride) —
     the focused card is enlarged, 0x12/0x13 scroll, 0x14 opens the world. A world's route list — a yellow frame,
     0x10/0x11 scroll; 0x13 moves the focus invisibly to the Shadow Replay dropdown (0x14 opened it). Workout grid
     (ALL Workouts) — no visible focus. 0x15 "back" and 0x16 "menu" don't work anywhere.
   - Home screen: tiles Events (75–684, 285–594), Workout (705–998, 285–594), Live Coach (1021–1314, 285–594),
     Free Ride (75–369, 615–924), MyBunch, Training Plans, Arcade, Garage; at the top devices "2" (1586, 69),
     settings (1820, 69), calendar (1231, 223; 865 when no seasonal event has its chest in that row, seen 2026-12-28). The bridge's window covers the Free Ride tile.
   - "Back" is almost everywhere an arrow in the top left corner (52, 63); the device connection screen has none, you leave with Ride
     (1671, 1010); in the list of found devices — an arrow at the bottom left (88, 1006).
   - World routes: cards on the left (a click selects the route and updates the map), Ride (1710, 1024). The yellow
     frame of 0x10/0x11 selects nothing: the map and Ride stay with the route clicked last. So the bridge clicks the
     framed card once the frame has rested for 0.4 s (`FocusChoice`, 2026-12-30), unless its name is the one on the
     right already; if it is not there 0.8 s later, once more. Ride waits for that.
   - Ride: the Menu button (93, 1030) → "Paused": End Ride (1132, 890), Resume Ride (1607, 890), icons at the top
     (stats, garage, devices, settings). End Ride → ride summary: Discard (1060, 918), Upload (1506, 918),
     close cross (1839, 162). Discard → "Discard Ride?": No (1380, 817), Yes (1716, 817) → home screen.
     Upload → "Uploading" → reward window (XP, coins; "Tap anywhere to close") → home screen.
   - End of a workout (2026-11-25): the workout summary shows over the ride by itself (the workout's name, distance,
     power, TSS; tabs Power Distribution, HR & Power Zones, Intervals; a cross at 1840, 150). The cross returns to the
     ride, which goes on as a free ride with a "Workout Report — View Report" banner at the bottom. Then as after a free
     ride: pause → End Ride → ride summary (its name "MyWhoosh - <workout>") → Upload → a loading screen of the world →
     ride reward ("Claimed rewards", on the dark home) → sometimes "Milestone Reached" (Claim Rewards) → the first time
     the streak rules (two pages, a cross) → My Streak (back arrow; its "+" lead to the shop) → home.
   - Screen variants (each once broke recognition; transitions between screens are in `ScreenGraph.cs`):
     devices with a power source — 6 tiles and Ride, without one — Power Source + Speed Sensor and Skip;
     devices from the pause menu (the plug icon, 1635, 180) — no brush and cog in the header, the icons are shifted
     right (OpenBikeControl — 1791), Ride returns to the pause menu; ride summary with a second power meter connected —
     a line under the buttons, the buttons 48 px higher; in the pause menu the numbers in the "Current" row change — probe points only away from them;
     the Speed Sensor tile "breathes" (changes size).
   - Workout: Favorite, Smart Workout Selector, Video, Workout Creator, Categories, ALL Workouts (a 4×2 grid of cards,
     scrolls sideways).
   - Calendar (the icon on the home screen): a month, today highlighted (its column header and cell turn blue, its
     card's icon too: probe points only away from the day headers and the month's name); a click on a workout card opens
     a panel on the right: the day with arrows ‹ (1371, 59) › (1805, 59), a card (for workouts from Intervals.icu) with
     Load (1724, 479). Load leads to the world carousel (the title is the workout's name), then routes and Ride. ERG is
     toggled in the ride's bottom menu (the ☰ button beside the emoji one).
     Several workouts on a day (2026-12-23, not seen live yet: from the picture in MyWhoosh's 3.9.0 announcement, whose
     layout matches ours): the month shows one card and a "1+ Activity" label; the day's panel has the cards one under
     the other, 433 px apart, each with its own Load, in a list with a scroll bar. The panel's old probe lay under the
     second card, so such a day was not recognised at all. The bridge finds every orange Load that shows. To check live:
     whether the mouse wheel scrolls the list and how far a notch goes.
   - Settings: tabs General, Equipment (Gradient — a slider 1257–1685 at y 249, Gear Step Size, Virtual Shifting,
     Direct Connect), Sound, Classic Trainer, Graphics, Privacy, Devices; at the bottom Reset H/W Save Data, Cancel (1389, 1005),
     Save; at the top Logout and the power button — do not include them in navigation from the Click.
   - Device connection: tiles Trainer, Secondary Power, Heart Rate, Cadence, speed/control, Virtual
     Steering; a click on a tile searches for/disconnects a device → "Available Devices" with rows and Pair.
   - After MyWhoosh starts — "Select Profile": a profile card, the power button at the top right. The power button
     (both here and in the settings) closes MyWhoosh at once, without asking. The dashed card with a "+" beside the
     profile opens "Login" (2026-11-25: someone else signed in with their account): Email, Password with an eye,
     Remember Me, Forgot password?, Login (grey until the fields are filled), Create an account, the back arrow. The
     cards are centred as a group, so with more profiles they move: found by the Level bar and the "+" circle.
   - 2026-11-25, a night ride: "Milestone" was recognised in the ride 36 times in 7 minutes (frames and the gear window
     flickering): two of its probes sat on the title, white like the ride's stats bar, the others on dark road. Now
     two more probes on the dimmed background beside the title, and the riding view's Menu button wins over any menu.
     The ride itself (MyWhoosh sending grade or power) also goes on behind the pause menu: "ride" as a screen is only
     the riding view.
   - Done (2026-11-24): `Core/Menus` — screens by colors at probe points (18 screens, checked on screenshots),
     "+"/B — items, A — press, Y — the main button, Z — back, hold Y during a ride — pause menu, closing MyWhoosh
     with a double A; a frame and button circles with a legend at the bottom (the hints window is excluded from screenshots);
     the gear window hides in menus. Since then also: the workout grid scrolls, the Gradient slider and Gear Step have
     presets and steps. Still not done: the other settings tabs and their switches (only General and Equipment).
2. **Left-side Click v2** — in the bridge since 2026-11-29 (optional, `LeftClickAddress`). What others found (2026-11-29, from the open sources: BikeControl's GPL history
   and issue #68, OpenRide, OpenRadlr, zwiftboard, whoosh-connect):
   - Same service, characteristics and handshake as the right puck; manufacturer data starts with 0x0B. Buttons (0 =
     pressed): left 0x1, up 0x2, right 0x4, down 0x8, "−" 0x100 (another table says 0x200: both are read). The left puck
     may relay the right one's presses: only its own bits count.
   - The lock: a few seconds after RideOn it sends an unlock challenge (`FF 03 00`, a P-256 key and a nonce); the Zwift
     app has Zwift's server sign it (a private API with the Zwift account's token) and writes `FF 04 00` + the answer:
     not something the bridge can do. Without it, about 48–52 s after connecting (firmware 1.2.0) it sends
     `FF 05 00 EA 05 …` (protobuf field 93: { 1: its MAC as text, 2: mode }) with mode 1 and no more presses until a
     RESET (0x18). `FA 05` (field 95) comes about 2 s after every connection from both pucks and is no lock: resetting on
     it loops. Presses do not delay the lock.
   - The way around: a RESET before the lock (BikeControl, closed code: about once a minute, 1–2 s without presses) or
     right after it (OpenRide: back in 4–7 s, about 1 press in 21 lost). The right puck stays connected meanwhile.
   - The bridge: `ZwiftClick` reads the left buttons, the status and the lock; `ClickClient` takes a side, a lock is
     logged and with `ResetOnLock` answered with a RESET; the keep-alive RESET of the left waits at most 5 s for a
     pause. To measure on the laptop (the bridge may keep running): `scan 15` for the address, then
     `click-test 150 --left ADDR --keepalive none --frames` (the lock time and each button's bits),
     `... --reset-on-lock` (how long back), `click-test 300 --left ADDR --keepalive reset --every 40 --reset-on-lock`.
   - Measured on the laptop (2026-11-29, the user's left puck): the buttons are exactly as above (left 0x1, up 0x2,
     right 0x4, down 0x8, "−" 0x100; several at once too). It sends the unlock challenge twice (+3.5 s and +20 s) and
     **no lock frame at all**: about 50 s after connecting the presses simply stop while the battery (`19 10 64`) and
     voltage text frames (`2A …` "Batt. Volt. 2836 mV") go on. So a lock cannot be answered: the RESET has to come before
     it. With a RESET 40 s after each connection (35 s, waiting for a pause, capped at 40) it ran 150 s with 189 presses,
     3 RESETs, back in 6.5 / 7.4 / 7.2 s each time, never locked.
   - In the bridge: a second `ClickClient` (side Left, keep-alive RESET at `LeftClickKeepAliveSeconds` = 40, at most 5 s
     more for a pause) only when `LeftClickAddress` is set; with the right puck alone nothing changes. While MyWhoosh is
     not connected it is left alone; its keep-alive counts from the real connection, so a puck connected (and locked)
     before MyWhoosh came gets its RESET at once. Buttons (`LeftClick`): in a menu the arrows move the frame and "−" goes
     back; in a ride ← → steer or pick the junction tile (the letter-button handling under the names `Left` / `Right`,
     built in 0x18 / 0x19), "−" is a step down like B; ↑ ↓ free. The setup wizard has a left Click box; `press
     up|down|left|right|minus` tests it remotely.
   - First ride with both (2026-11-29): the arrows walked worlds, routes, the pause menu, the ride summary and the
     discard question; "−" stepped down; RESETs 7/7 and 8/8 (left back in 7.4–8.6 s, right 4.6–5.2 s). From it: while
     the left Click is in use B no longer steps (the left "−" does, "+" stays on the right, B only switches ERG / SIM);
     the hints show its arrows and "−" for back; the gear window shows "+" / "−" and a dot per puck; the menu legend says
     when a puck reconnects; the pause menu keeps the gear window (the ride goes on); after the bridge presses MyWhoosh's
     power button the hints and the gear window go at once (they stayed about 3 s and the gear window even came back for
     a second); the pucks' device-info frames (0x2A, the left one's battery voltage every 5 s) no longer fill the log.
   - 2026-12-01: "the left Click does not work" after MyWhoosh was started from the Click: the left puck had stayed
     connected and locked for 44 h (no RESET while MyWhoosh was not connected; connected, it never sleeps; battery about
     80 % → 43 %), and MyWhoosh connected to the bridge only 38 s after it started, so its menus had a locked puck until
     the RESET right after that. Now its keep-alive runs while MyWhoosh runs (the process, looked at every 2 s), and 2 min
     after MyWhoosh is gone the link is let go (`BleLink.Wanted`, `IClickDevice.ConnectWhen`) so the puck sleeps; with
     MyWhoosh running again it is connected once a press wakes it.
   - Not done: a use for ↑ ↓, the battery cost of a RESET every ~47 s.
   - 2026-12-04: no RESET once the Zwift app has enabled the puck, see "The left Click without needless RESETs" below.

### Ride modes (2026-12-01)

SIM | FLAT | ERG instead of the ERG / SIM switch (the user: FLAT in free ride too, as in workouts; all modes in
workouts; then: not a fixed default but the mode chosen last for that MyWhoosh mode on that account). `RideSwitch`
remembers the mode per `RideContext` (FreeRide, Workout, AfterWorkout) in the riding account's `RiderState.Modes`
(`BridgeState.Modes` while no rider is known), swapped in when MyWhoosh shows another rider; the first time: ERG in a
workout, SIM in free ride, FLAT after a workout; a ride before MyWhoosh sends anything uses free ride's, FLAT for a
SIM without grades. B held 3 s goes SIM → FLAT → ERG → SIM and is remembered at once. Going into a workout, out of
one, or the first command of a ride says the mode when it is not the first-time one ("workout: FLAT as last time"). SIM is
there only while MyWhoosh sends grades: during its ERG workout it sends none, so there the switch is ERG ↔ FLAT and SIM
is grey (switching ERG off in MyWhoosh gives grades: SIM can be chosen then). ERG outside a workout is the own power.
The gear window's pill has three segments (white, blue, amber) and the countdown names the next mode. Ride CSV / status
mode names: Sim, Flat, FlatInWorkout, FlatAfterWorkout, Erg, OwnErg, Idle, Resistance.

### A second rider's evening (2026-12-01)

A second rider (their own MyWhoosh profile, Gradient off: flat with gears) rode ~2 h with both Clicks. What went wrong:
- Hold Y on the profile screen opened profile 1 although the frame was on profile 2; MyWhoosh was closed and started
  again twice. Now hold Y there opens the framed profile.
- On the OpenBikeControl question the bridge had opened by itself, the rider's "+" came 0.25 s before the bridge's Yes and
  chose No (no steering until later). Now the Click presses do nothing in menus while the auto setup presses
  (`MenuNavigator.Busy`).
- After the trainer dropped off Bluetooth for a minute, hold A in the pause menu ran the auto setup; Secondary Power
  found two crank power meters (POWERCRANK L / R), the list was left open, and a "+" paired the first: from then
  MyWhoosh took power and cadence from it (82–91 W on the screen while the trainer measured 101–106 W). Now the list is closed when several
  devices fit.
- Trying to fix that, the rider pressed "Forget this device?" → Yes on the trainer tile twice: MyWhoosh dropped the bridge,
  but kept its DirCon connection open and left the bridge out of its lists, so only a restart of the bridge let it be
  paired again. Now a device screen without a power source while MyWhoosh has been connected 20 s or more closes the
  connection (`AutoConnect.ForgotBridge`, `DirConServer.CloseClients`).
- The device screen of a ride showed a second header (clean-up icon at 1811, the other icons 110 px left) after "back"
  on a device list: unknown, so the Clicks steered there and nothing could be reached. Now known
  (`MenuScreens.DevicesInRideCleanUp`, same name "devices (ride)").
- The trainer's link dropped twice (18:33, about a minute; 18:55, about 40 s), both while the left Click (battery 6 %)
  reconnected after a keep-alive RESET, once with three failed set-ups. Earlier days had such drops too, about one per
  long ride, mostly with no Click event near them (2026-11-18, 19, 24, 26: none within 25 s; 11-28: after the right
  Click's failed set-up). Not changed: the D500's link drops by itself now and then; a low left Click fails its
  reconnects more often. Recovery (30–60 s of connect / disconnect on Windows) is the part worth a look with the trainer.

### Gears: what the rides show, and the plan (2026-12-01)

The user: "the steps seem too big, small gears are missing, and above 14 I hardly shifted". From the ride CSVs of
2026-11-14 … 12-01 (rows with ≥ 40 rpm and ≥ 20 W in the gear modes: the user ~5.6 h, the second rider ~1.9 h):

| | |
|---|---|
| Where the user rides | 71 % of the time on −2…1 %, mostly gears 11–12 (52 % of all time: ratio 2.22–2.40, ~91 rpm, 130–150 W) |
| Climbs | 5–8 %: median gear 2, 57 % of the time in gears 1–2; 8–12 %: gear 1 82 % of the time at 70 rpm; 12 %+: always gear 1, 57 rpm (30 % of all gear-1 time below 70 rpm) |
| The top | gears 15–24 (10 of 24): 3 % of the time; 18–24: 0.4 % |
| Shifting | ~180 shifts an hour; half of the shift groups are 2+ steps at once, 135 of 4+ (up to 16): from the flat gear to the climbing one ~10 gears are crossed |
| One step | at the same cadence +22 % / −14 % power (median of ~300 shifts) |
| The second rider (Gradient off: flat) | gears 10–14 93 % of the time, 12–13 most |

Why one step is so big: on the flat the power grows about as ratio^2.5 (air), so Zwift's 8–9 % steps in the middle
are +22 % power; 6.9 % steps would still be ~+20 %, a ~10 % power step needs a 3.5–4 % ratio step. And the virtual
speed follows the gear at once (no inertia of rider and bike): after a shift the same cadence asks for the new speed's
power right away, while on a road the speed stays for a moment and the cadence changes instead.

Candidate tables (75 kg, CdA ~0.4; "12 %" = the easiest gear at 12 % and 150 W, "top" = the hardest at 95 rpm):

| Table | Gears | Steps | 12 % at 150 W | 15 % at 150 W | Top | In 0.75–3.03 (gears 1–15 now) |
|---|---|---|---|---|---|---|
| Zwift (now) | 24, 0.75–5.49 | 6–16 %, 16 % at the bottom | 62 rpm | 50 rpm | 66 km/h | 15 |
| Climbing | 24, 0.50–3.50 | 8.8 % | 93 rpm | 75 rpm | 42 km/h | 17 (+5 below, 2 above) |
| Fine | 30, 0.50–3.50 | 6.9 % | 93 rpm | 75 rpm | 42 km/h | 21 (+6 below, 3 above) |

The plan:
1. **Tables from three numbers**: easiest, hardest, how many (equal steps). Presets "Zwift" (as now), "Climbing",
   "Fine", and "Custom" (the three numbers); `GearRatios` (a list) stays for anything else. Config `Gears` (preset
   name) or `GearEasiest` / `GearHardest` / `GearCount`; applied without a restart.
2. **A simple page**: "Gears" in the setup wizard and the tray menu. The presets as three choices, each with what it
   means in riding terms, computed with the rider's weight: "a 12 % climb at 150 W: 93 rpm", "fastest at 95 rpm:
   42 km/h", "one step: +20 % power on the flat". "Custom": easiest and hardest as sliders, steps fine / normal /
   coarse, the same sentences updating. Optional: the gears as a strip, shaded where the rides were (from the CSVs).
3. **Gears survive a change**: the remembered gear (per rider, and the start gear) is kept by ratio, the nearest one
   in the new table (`state.json` gets the ratio next to the number).
4. **Softer shifts** (to try on the bike): the resistance follows a shift over 1–2 s, as the speed of a real bike
   would, instead of at once (`ShiftSmoothing`: 0 / 1 / 2 s); check in the CSV how the power moves after a shift.
5. **More gears, the same presses**: holding "+" or "−" in a ride keeps stepping (every ~0.25 s), so a jump of
   several gears is one hold. B held stays the mode switch; "+" held and the left "−" held are free now.
6. Later, if needed: a table per MyWhoosh account (the second rider's range differs), the global one by default.

Done (2026-12-01, the same evening), items 1–5:
- `GearPreset` Zwift / Climbing / Fine / Custom, `GearTable.Even` (equal steps, rounded to 0.001), `CountFor`,
  `Nearest` (on a log scale). `BridgeConfig.Gears`, `GearEasiest`, `GearHardest`, `GearCount`; `GearRatios` is filled
  from them on load (`ApplyGears`) unless config.json has a list of its own (`OwnRatios`: anything but the Zwift table,
  which is also the property's default). `StartGear` 0 = the gear nearest 2.40 (`FirstGear`).
- The Gears page (`Setup/GearsPanel.cs`; at first its own window `GearsForm.cs`, now the settings' Gears page): the
  four choices, each with `GearInfo.Describe` for the rider's weight (12 % at 150 W in gear 1, the top at 95 rpm, one
  step on the flat), the custom one as easiest / hardest / steps fine 6 % · normal 9 % · coarse 12 %, a strip of the
  gears (log scale, the start gear, the table in use now in grey), the start gear (kept by ratio when the table
  changes), hold to repeat, smooth shifts. Save applies it to the running bridge at once (`ApplyGearTable`: the gear
  nearest the ratio ridden). `settings-preview` draws it.
- `state.json` keeps the gear's ratio next to its number (`BridgeState.GearRatio`, `RiderState.GearRatio`); an older
  file's number is read as a gear of the Zwift table.
- Hold "+" (right) or "−" (left) in a ride: after `GearRepeatDelayMs` 500 (half a second: the user is fine with it) a step every `GearRepeatMs` 250 (gear, own ERG
  power or the workout's intensity, whatever the button does there), until let go, a menu, the puck dropping, nothing
  more to change, or 40 steps.
- `ShiftSmoothingS` (0 = off; the window's checkbox sets 1 s): the ratio ridden (`RatioNow`, `ShiftSmoother`) moves to
  the gear's exponentially on a log scale, every 250 ms tick; the trainer's grade and the speed sent to MyWhoosh follow
  it. Not yet ridden: to compare on the bike with it off.

### The setup and settings in the look of Windows 11 (2026-12-02)

Five concepts were drawn (Fluent, a dark cockpit, friendly one-question steps, illustrated, quiet); the user chose
Fluent. `Ui/Fluent.cs` draws it by hand in WinForms: the colours and type of Windows 11 (light), `Card`,
`SettingsGroup` (rows of title, line under it, control on the right), `InfoBar`, `Glyph` (round status icons),
`ToggleSwitch`, `FluentButton`, `SideMenu` (steps with numbers and ticks, or sections), `OptionCard`, `DeviceIcon`;
the title bar takes the window's grey (DWM, Windows 11). `SetupForm` is both the wizard (five steps: this computer,
trainer and Clicks, about you, gears, MyWhoosh; the steps reached can be clicked) and the settings window (tray →
Settings…, Gears… at its Gears page; the sections, Save). Saving in the settings applies the gears to the running bridge
and offers a restart only when something else changed (`ConfigFile.Same`). `GearsForm` is gone. `setup-preview` and
`settings-preview` draw the pages.

### The logo (2026-12-02)

Six concepts were drawn (an arch, a chainring with "+", a TB monogram, two wheels joined by an arch, a crank with a
signal, cassette bars rising into an arch); the user chose "two wheels, one bridge": the trainer's flywheel and the app
joined by an arch, white on a green rounded square. `Ui/AppIcon.cs` draws it at each size (bolder lines and a brighter
flat green at 24 px and below, a soft gradient from 48 px), and everything comes from that drawing:
`TrainerBridge.exe make-icon` writes `src/TrainerBridge/app.ico` (16–96 px as 32-bit bitmaps, 128 and 256 as PNG; the
exe's `ApplicationIcon`) and `docs/logo.png` (README); the windows and the tray take `AppIcon.Icon` / `AppIcon.At`.

### Updates by themselves (2026-12-02)

`Core/Updates/ReleaseCheck` reads GitHub's latest release (no drafts or prereleases; the `TrainerBridge-<v>-win-x64.zip`
asset with its SHA-256 digest) and compares versions. `Update/Updater` downloads it, checks the size and SHA-256,
extracts the exe, runs `--version` on it, renames the running exe to `TrainerBridge.exe.old` (removed at the next
start), copies the new one in and starts it with `run --wait --updated`; the old one then exits (the trainer is let
go) and the new one shows "Trainer Bridge updated". The tray looks a minute after start and every 6 hours, installs by
itself only while MyWhoosh is not running and not connected, and does not retry a version that failed (the menu item
stays). `CanInstall` only for the single-file build. Tried: a 0.2.9 single-file build updated itself to the published
0.3.0 in 4 s (`update --no-start`).

### FLAT's own gears (2026-12-02)

The user, after a workout ridden in FLAT: "for the flat mode the gears are shifted too far down; make different gears
for different modes", and then "bigger gears for sprints too". On the Fine table (30 gears 0.50–3.50) FLAT's
cruising gear is 24 (ratio 2.34): 23 gears lie below it, of no use on a flat road, and only 6 above.

On a flat road at 90 rpm (the default mass, CdA 0.4, Crr 0.004) 60 W needs ratio 1.78, 120 W 2.34, 300 W 3.27, 1000 W about 5.0
(at 110 rpm 5.0 is ~1800 W). So the FLAT table: **30 gears 1.60–5.00, equal steps of 4 %** (about +10 % power a step):
gears 4–19 for 60–300 W, the cruising gear 11, gear 30 ~1000 W at 90 rpm; holding "+" climbs from the cruising gear to
the top in about 5 s.

Done:
- `FlatGearPreset` FlatRoad / Same / Custom, `GearTable.FlatRoad`, `GearTable.ForFlat`; config `FlatGears`,
  `FlatGearEasiest`, `FlatGearHardest`, `FlatGearCount`, the table in `FlatGearRatios` (for Same the very array of
  `GearRatios`, so nothing changes).
- The engine (`FitTable`, on every tick, command and shift): in SIM the gear box uses the table, in FLAT FLAT's; when
  the ride mode changes, the gear becomes the one nearest the ratio of the gear last chosen (`GearBox` keeps it), so
  SIM → FLAT → SIM lands in the same gear and a shift in FLAT carries over by its ratio. In ERG and before MyWhoosh
  rides the table stays. The start gear for a new rider is taken by ratio into the table in use (`FirstGearNow`).
- The Gears page: "On a flat road (FLAT)" — three choices with `GearInfo.DescribeFlat` (which gears give 60–300 W at
  90 rpm, the hardest gear's power, one step), your own as easiest / hardest / steps fine 4 % · normal 6 % · coarse 9 %,
  and a strip of FLAT's gears over the table's. Saved and applied at once like the rest of the gears.

### The links drawn in the gear window, and 0.4.0 (2026-12-02)

The row "● trainer ● click ● app" at the bottom of the gear window did not fit with both Clicks ("trainer right left
app" in 160 px). Each link is now a drawing of its device, the same drawings as on the setup page
(`DeviceIcon.Draw`): the Van Rysel D500 from the side (the arm from the front foot to the round cover of the drive with
the cog in it, the leg to the back foot; a flywheel was tried and is too small to read at 20 px), a Zwift Click v2 as a
rounded diamond (the right one with its four buttons in a diamond, the left one with its round pad) and a screen for
MyWhoosh. Green connected, amber reconnecting, red and struck through not connected (the strike keeps it readable
without colour). With the left Click the order is as in the hands: trainer, left, right, app.

0.4.0 is the release of everything since 0.3.0 (the Windows 11 look, the logo, updates by themselves, FLAT's gears,
these drawings). 0.3.0 has no updater, so its users get 0.4.0 by hand once. The website's version comes from
`Directory.Build.props` when the site is built, so a version bump redeploys it.

### The left Click without needless RESETs (2026-12-04)

The RESET every ~40–50 s keeps both pucks usable but drains their coin cells and now and then loses a press. Live
tests on the laptop (2026-12-03) showed when it is not needed:
- The Zwift app enables the left puck just by pairing it (no ride; both pucks are one "Zwift Click" there), and the
  puck keeps that: a fresh connection after Zwift was closed reported presses for the full 160 s with no RESET, and two
  RESETs did not undo it either. Others report about 24 h.
- With the left puck co-connected (and enabled) the right one did not sleep: idle 136 s, 70 s past its usual 66 s.
  Alone it still sleeps; sending the handshake every 3 s does not change that (qdomyos-zwift's way), only a RESET does.
- Telling enabled from not, on this puck (firmware 1.0.1, which never sends the lock frame): not enabled, it sends the
  unlock challenge at about +3.5 s and again about 16 s later (all five sessions of 2026-11-29); enabled, the first
  one only, no repeat within 70–160 s (four sessions of 2026-12-03). The first one can be missed while the link is set
  up (one session logged only the +17.8 s one), so the verdict goes by timing: a challenge 12–30 s after the
  handshake (or a second one by 30 s) = not enabled; an early one and nothing more by 30 s = enabled (before the 40 s
  RESET); none at all = unknown. Button frames after 55 s prove it enabled, whatever came before; a lock frame
  (firmware 1.2.0) proves it not.
- A challenge after 30 s says nothing (2026-12-04, 25 h after the Zwift app paired the puck, still enabled). It came
  in some sessions, never in others:
  - at about +92 s after a reboot, twice;
  - at +37 s on a reconnect without a reboot, which brings no early challenge.

  Presses went on: one session ran 190 s past such a challenge with no RESET. Counted as a repeat, these late ones
  first made the bridge RESET an enabled puck about every 90 s.

In the bridge: `LeftUnlockCheck` (Core, tested) gives the verdict per connection; `ClickClient` feeds it the challenges,
button frames and lock frames and logs it ("click-left: enabled (30 s after the handshake): no
keep-alive RESET needed"). `LeftClickKeepAlive` = `Auto` (default; `ClickKeepAlive.Auto`): the left puck's RESET only
while it is not known to be enabled (an unknown verdict waits until 30 s, then the RESET as before); `Reset` the old
way, `None` never. The right puck rests (`IClickDevice.RestWhen`) while the left one is connected and enabled, and gets
its RESET at the next pause once that ends. `status` shows the verdict; `click-test N --left ADDR --keepalive auto`
tries it. Not tried: whether a left puck that is not enabled keeps the right one awake too (so the right keeps its
RESET then).

The Zwift app on the laptop: the second launch of Zwift with the Click remembered skipped the pairing screen: straight
to HOME with "Looking for equipment… 0/2", reconnecting the remembered devices by itself once they are awake;
`%LOCALAPPDATA%\Zwift\Logs\Log.txt` (a new file each run, the one before kept as `Log (old 1).txt`) shows the game
states and "Comms established with Zwift Click XXXX" (XXXX = the end of the puck's address); closing the window
(WM_CLOSE) quits it in 3–6 s; while the bridge holds the trainer, Zwift does not get it. The launcher's LET'S GO is web
content (not in UI Automation): found by OCR text. The launcher hands the game the sign-in on its command line, so the
bridge never starts the game itself and never reads that.

#### Choosing how the left Click gets enabled (`ClickUnlockBy`)

`Helper` (default) = the external unlock helper (`ClickUnlockHelper`, or a `click-unlock-helper*.exe`/`.cmd`/`.bat`
next to the bridge, the newest of several: `UnlockHelperFile`; looked for again at each challenge until found, so one
dropped in while the bridge runs counts; the updater replaces only TrainerBridge.exe, so it stays; the bridge runs no
other program it finds, and ships none), `Zwift` = the Zwift app before MyWhoosh, `None` = neither (the RESET keep-alive as needed). The
pucks get `UnlockHelper = null` unless it is `Helper`.

`Zwift`: `ZwiftFirst` (Core) stands in for the MyWhoosh launcher behind the Click's offer. It is due when the last
pairing (the bridge's own, `BridgeState.LeftZwiftUtc`, or the user's, from the Zwift logs: `ZwiftLog.LastConnected`,
the date from the "Log Time" line) is `ZwiftUnlockHours` (20) old, or when the bridge has seen the left Click not
enabled since (`BridgeState.LeftNotEnabledUtc`, noted from `IClickDevice.Unlock`). Then, in the background, with the
legend near the top of the screen and the left puck let go (`ConnectWhen` false while `Busy`), the right one too
until the Zwift app has the left (`ZwiftFirst.AwaitsLeft`: on 2026-12-04 the bridge connected the right Click in the
second Zwift began connecting the left, and Zwift took 13 s for it, against 1 s in T6):
1. `IZwiftApp.PairAsync` (Windows `WinZwift`) starts the launcher.
2. It presses LET'S GO (UPDATE LATER first if it offers one), found by `ITextReader.Lines` + `TextFind.Phrase`, until
   `ZwiftApp` runs (2 min). The legend says "Zwift is starting: wait" (`LaunchStage.Zwift`).
3. Once `Log.txt` shows the pairing or home screen (`ZwiftLog.LooksForDevices`), it calls `pressNow`: "Press the left
   Click now" with the left pad's arrows, big, in the middle of the screen, on a pulsing orange panel
   (`HintForm.SetAlert`; `LaunchStage.ZwiftPress`; no sound: the rider did not want one). Only screens logged after the step began count: the
   file can still be the last run's. With no such screen it asks anyway after 90 s. On 2026-12-04 the legend asked for
   the press at once, a minute before Zwift could take it (fixed); the dark legend of the first version got the press
   6 s late.
4. It waits for "Comms established with Zwift Click XXXX" in `Log.txt` (3 min; `LogTail` reads only what was added,
   twice a second), 3 s more (8 s until 2026-12-04: the battery and input requests come in the same second as that
   line, so the puck is enabled by then), and returns (`LaunchStage.ZwiftDone`: "The left Click is enabled: Zwift
   closes").
5. `IZwiftApp.CloseAsync`: WM_CLOSE and the window hidden at once; Zwift takes about 8 s more to quit (it signs out
   and unpairs the puck from Windows), ended after 30 s. MyWhoosh starts at the WM_CLOSE; `Busy` (the left puck
   Zwift's) lasts until Zwift has quit.


MyWhoosh starts either way. Not due, no launcher or Zwift running already: MyWhoosh at once. The control command
`zwift` (`TrainerBridge.exe zwift`) runs the step now without MyWhoosh; `status` says when Zwift last paired the Click.
Whether it worked shows on the next connection (`LeftUnlockCheck`). Tried live on 2026-12-04: the offer, the step and
MyWhoosh after it (18:11), and `zwift` with the press asked for on the home screen (22:38).

The settings window (and the setup) shows, while a left Click is set up, a warning under the Clicks ("has to be
enabled once a day…") and the choice "Enable the left Click", with what each way needs (`ClickUnlockChoice`): the Zwift
app started once, signed in (a free account is enough) and with the trainer and both Clicks paired there, or an unlock
helper, which does not come with Trainer Bridge (ask the developer for it, lex019020@proton.me), and whether the
launcher or a helper is there.

Finding Zwift (`ZwiftInstall`, Core; `WinZwift.FindLauncher` reads the registry): the configured `ZwiftLauncher` (a file
or its folder), else the uninstall entries named Zwift (HKLM and HKCU, 32- and 64-bit; Zwift's Inno Setup entry gives
`DisplayIcon` = the launcher and `InstallLocation`), else `Zwift\ZwiftLauncher.exe` under both Program Files,
`%LOCALAPPDATA%\Programs`, and on each fixed drive `Zwift`, `Games\Zwift` and the Program Files folders. Not found, the
line offers "Install Zwift" (`winget install --id Zwift.Zwift --exact` in a console window of its own; only when
winget is there: it fetches Zwift's own installer, cdn.zwift.com), zwift.com (Zwift is not in the Microsoft Store:
<https://forums.zwift.com/t/zwift-app-in-microsoft-store/610570>) and "Choose ZwiftLauncher.exe" (ZwiftApp.exe picked
means the launcher next to it: the game is never started directly); found, "Found in <folder>. Choose another". The
choice is saved as `ZwiftLauncher` only when it is not the one found by itself.

### The trainer's cadence at the end of an ERG interval (2026-12-05)

The rider saw a wrong cadence in MyWhoosh when a hard ERG interval went over to its rest. The ride logs show it is the
D500's own figure: at a drop (208 → 113 W on 2026-12-02) it said 104 → 187 rpm for 8 s while the speed fell from 33
to 30 km/h, then 0 rpm for 6 s while the rider still pushed 146 W. Its speed stays right. While the rider pushes,
the chain turns the trainer's cog, so speed = cadence × k: k was 0.317–0.323 km/h per rpm on every ride since
2026-11-25 (2.51–2.56 wheel turns per crank turn with the Zwift Cog; the setting `TrainerGearRatio` is 2.6), and the
trainer's cadence disagreed with speed / k in 1–5 % of the pedalling seconds, nearly all at such drops.

`TrainerCadence` (Core) sits between the trainer and MyWhoosh when no power meter gives the cadence:
- it learns k while the trainer's figure holds steady (50–130 rpm within 3 rpm and the speed within 4 % for 3 s, at
  60 W and 10 km/h or more), averaged over about 10 s; a steady figure 20 % or more away from k is believed after
  15 s (another bike on the trainer);
- learnt, while the rider pushes (25 W or more, over 5 km/h) a figure of 0 or more than 10 rpm (or 15 %) away from
  speed / k is replaced by speed / k;
- the log says when ("cadence: the trainer says … rpm at … km/h and … W: … rpm from the speed", at most every 10 s,
  and "cadence: the trainer's own again"), `status` shows the bike's gear and whether it is learnt. Until k is learnt the trainer's figure goes out as it is.

On the 2026-12-02 rows the drop now reads 70–112 rpm and ends at 78, as the rider pedalled.

Coasting (PR #20): the D500 itself goes to 0 rpm about a second after the last push (0 in 85–96 % of the seconds
under 10 W above 15 km/h, 2026-11-25 to 12-04; more only within 3 s of the last push). The 4 s hold of the last figure
(meant for its false zeros under load) then showed the old cadence for about 5 s. It now also needs a push (25 W or
more) within 2.5 s: drops of the power reading between two pushes last 1–2 s in 109 of 171 cases (64 → 0 → 38 W at
that ERG drop), a coast 5–10 s or more with the speed falling steadily.

### The review of 2026-12-04, and 0.5.0

A review of the whole repository (subagents per area) found bugs and duplication; fixed in PRs #18–#23:
- #18: an update ready before a ride no longer installs during it (`InstallResult`: checked again right before the
  swap); the Click's protobuf reader can no longer loop on a garbled frame; a power meter's cadence ignores samples
  more than 5 s apart; gears are kept by ratio across tables (`GearBox.Chosen`); `ZwiftFirst` always ends its step;
  `LaunchOffer` sees MyWhoosh on another device; config values are clamped; stray exceptions are logged.
- #19 (UI): `ClickThroughForm` is the base of the gear window, the hints and the frame, placed again on display and dpi
  changes; the setup's checks run off the UI thread; GDI objects and timers are disposed.
- #21 (network): `TcpServer` with a send queue per client is the base of DirCon and OBC; mDNS checks its
  registrations every 5 s and on address changes (`IMdnsAdvertiser.Problem`); the log rolls over at midnight.
- #22 (engine): `RideController` holds the ride's decisions (commands, gears, modes, the tick) with unit tests;
  `BridgeEngine` keeps the devices, the Clicks' routing, the menus and the riders. On top: ERG silence goes to the
  after-workout mode, a reconnect within a workout keeps the intensity (`ResumesWorkout`: ERG targets on the last
  connection and gone less than 30 s), closing stops the Clicks and the tick before releasing the trainer.
- #23 (menus): every press goes through `MenuNavigator.Pressed()`, and the next click waits until the screen has left
  (400 ms for one that may stay, 2 s at most; on the device list "Pair 2" then "+" clicked Pair 1); holds run only on
  the screen they were offered on; a screen keeps its frame after a toast or a back-like exit; the garage's question
  leads back to the garage (graph); screens and buttons have names (`ScreenName`, `MenuTarget`), the timings live in
  `MenuTiming` with an injectable clock (the menu tests take 2 s, not 49).

After the rides of 2026-12-05 and 2026-12-06, PRs #24–#29 (each checked on the laptop):
- #24: the left Click's arrows pick the junction tiles (the right Click's letters steer then); a workout starts in the
  start mode chosen on the screens a workout starts from (B held), and B held within a workout is for that workout.
- #25: a sprint in a workout (`SprintJump` 2.0 × and `SprintMinW` 400 W) is ridden in the FLAT gears and ERG comes back
  after it; coasting under ERG (power under 60 % of the target while the speed falls for 3 s) sends 0 rpm.
- #26: `CadenceAddress`, the cadence from a power meter's crank turns or a cadence sensor (CSC).
- #27: cinema mode (`Cinema`, `CinemaBadge`, `AppSound`): a badge over a full-screen film, MyWhoosh muted.
- #28: the bridge's own Zwift pairing vouches for the left Click: no challenge at 30 s counts as enabled.
- #29: the power meter's power is a 3 s mean (`PowerAverage`); a power meter chosen for the cadence is the bridge's
  (`CadenceChoice`: it takes one connection); the badge shows the ride's time (`RideClock`, kept in `state.json`).
- Next release: ERG matched to the power meter (#30, draft): on 2026-12-06 the left crank read 4 % under the trainer
  early in a ride and 11 % two hours in, so the own ERG at 150 W showed ~135 W in MyWhoosh; which sensor drifts is not
  known yet. Spin-down calibration (the D500 lists SpinDown in its FTMS features) is for later too.
