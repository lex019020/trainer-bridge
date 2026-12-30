<img src="docs/logo.png" width="96" alt="Trainer Bridge logo: two wheels joined by an arch" align="right">

# Trainer Bridge

**Zwift Click v2 and virtual gears for MyWhoosh on Windows.** Trainer Bridge is a free, open-source app for a Windows
computer next to the trainer: MyWhoosh connects to the virtual trainer "Trainer Bridge" over the network (Direct
Connect, DirCon), and the bridge controls the real smart trainer over Bluetooth LE (FTMS). With it a Zwift Click v2
shifts 24–30 virtual gears, switches between ERG, SIM and flat riding, moves through MyWhoosh menus and steers.
Tested on a Van Rysel D500 V2 with a Zwift Cog and a right Zwift Click v2; any trainer with FTMS should work.

**[Download the latest release](https://github.com/lex019020/trainer-bridge/releases/latest)** (one
`TrainerBridge.exe` for Windows 10/11, no .NET needed) ·
[An early macOS version](https://github.com/lex019020/trainer-bridge/releases?q=mac-v&expanded=true) ·
[Website](https://lex019020.github.io/trainer-bridge/) · [Questions and ideas](https://github.com/lex019020/trainer-bridge/issues)

<p>
  <img src="docs/screenshots/ride.webp" alt="MyWhoosh in a workout just before a junction, with the gear window at the bottom left (100 % in ERG, target 124 W, both Clicks) and the same window enlarged beside it">
</p>
<p>
  <img src="docs/screenshots/setup-devices.png" width="49%" alt="Setup wizard, step 2: the trainer and the right Zwift Click found and ready, the left Click optional">
  <img src="docs/screenshots/settings-gears.png" width="49%" alt="Settings, Gears, full screen on 1920×1080: SIM tables as in Zwift, for climbs, in fine steps or your own beside FLAT's own gears, each drawn on a line">
</p>
<p>
  <img src="docs/screenshots/gear-window.png" alt="The gear window over MyWhoosh: gear 12 of 24 in SIM, a workout at 105 % in ERG while B is held to switch, and FLAT with both Clicks">
</p>
<p>
  <img src="docs/screenshots/cinema-badge.png" alt="Cinema mode's badge over a full-screen film: gear 12 in SIM, a workout at 100 % in ERG, and gear 24 in a workout's sprint">
</p>

- **ERG**: the power from the MyWhoosh workout is passed to the trainer as is (up to 1000 W). Its sprints are ridden
  in the FLAT gears, and a workout starts in the mode you set before it.
- **Free Ride**: gears of its own on the right Zwift Click v2: "+" is harder, "B" is easier; hold to keep shifting.
  Which gears: the tray's **Gears…** — as in Zwift (24, 0.75–5.49), for climbs (24, 0.50–3.50), fine steps (30,
  0.50–3.50) or your own (easiest, hardest, step size), each with what it means for your weight. FLAT (a flat road)
  has gears of its own: 30 from 1.60 to 5.00, from easy spinning to a sprint in steps of about +10 % power.
- **Left Zwift Click v2** (optional): its arrows move the frame in MyWhoosh menus and steer in a ride, "−" is easier.
  Everything works with the right Click alone; with the left one enabled (about once a day, over the internet: see
  11) both work stably all ride, without restarts.
- **Road feel**: the trainer itself computes the road physics (FTMS simulation mode), and the bridge recalculates its
  parameters for the selected gear: resistance responds to cadence right away, as outdoors, and each shift is a single
  command to the trainer. Cadence is not needed for this: the trainer works from the flywheel speed, which is rigidly
  linked to the pedals through the Zwift Cog.
- **Cadence**: MyWhoosh gets the trainer's cadence through the bridge. The bridge learns the bike's gear from a few
  steady seconds of pedalling and checks every figure against the speed: when the trainer says something else (a D500
  says 0 or 180 rpm for a few seconds when an ERG interval drops to its rest), it sends the cadence the speed gives;
  0 about 3 s after you stop pedalling. For the pedals' own cadence, Settings → Trainer and Clicks → Cadence takes it
  from a power meter or a cadence sensor on the bike (a power meter then sends its power through the bridge too:
  MyWhoosh cannot pair it while the bridge holds it), or pair Cadence in MyWhoosh with your power meter.
- **Turns at junctions**: Z — left, Y — straight, A — right; with the left Click, its ←, ↑ and → (the bridge clicks the
  MyWhoosh tile with the mouse).
- A small always-on-top window shows the gear, the mode and whether the trainer, the Clicks and MyWhoosh are connected;
  over a full-screen film, a small badge in that screen's corner instead, with MyWhoosh muted (cinema mode). The tray
  icon has the menu and Exit. Updates install by themselves while no ride is on.

## Installation

**The minimum**, for MyWhoosh's grades and workouts on your trainer with the bridge's gears:
- Windows 10/11 with Bluetooth LE;
- **Bonjour** (an Apple service; it comes with the
  [Bonjour Print Services](https://support.apple.com/en-us/106380) package or iTunes): MyWhoosh finds the bridge on
  the network through it;
- a trainer with FTMS (power and simulation control);
- MyWhoosh on this computer, or on a phone, tablet or another computer on the same network.

No Click is needed: without one the tray menu shifts the gears (Gear + and Gear −) and a workout's ERG works as
usual; a right Zwift Click v2 puts the gears, the ride mode and the intensity on the handlebar. The bridge needs no
internet and no account.

**The full setup**, for everything the bridge does:
- MyWhoosh full screen on the same computer, on a 16:9 screen: menus from the Click, turns at junctions, cinema mode
  and reading your weight come from its screen ("MyWhoosh's screen" below);
- both Zwift Click v2s, the left one enabled about once a day over the internet (11 in "How to ride"): both work
  stably all ride, without restarts, with "−" for an easier gear and arrows for menus, steering and turns;
- a Van Rysel D500 V2 with a Zwift Cog: the gears' calibration is tuned for it (on another trainer, see below);
- in the settings: start with Windows and the three helpers (your weight from MyWhoosh, connecting your devices in
  MyWhoosh, starting MyWhoosh with a Click button); then the Click starts MyWhoosh, works the menus and saves the
  ride at the end.

Download `TrainerBridge-<version>-win-x64.zip` from the repository's Releases (one self-contained
`TrainerBridge.exe`, no .NET needed), unzip it anywhere and run `TrainerBridge.exe` (the exe is not signed, so
Windows SmartScreen may warn the first time: "More info" → "Run anyway"). On the first start the setup
wizard opens. It looks like a Windows 11 app (the steps on the left, cards, switches) and speaks plain words. No page
scrolls: the window opens as tall as its longest page, and where the screen is not that tall (1920×1080) it fills the
screen, the gears page then showing SIM and FLAT side by side:

1. **This computer**: Bluetooth, Apple Bonjour, no other trainer app open, MyWhoosh installed; for MyWhoosh on a
   phone, tablet or another computer also the home network and Windows Firewall (shown calmly, with an Allow button).
   The technical details are in the tooltips and in `TrainerBridge.exe setup-checks`.
2. **Your trainer and Clicks**: turn the pedals and press a button on each Click; each device says "Ready" (found, by
   name) or "Waiting" with how to wake it, and a Click can be switched off ("Use"). The left Click is optional.
   "Show details" opens the list of devices and the boxes for picking another one or typing an address.
3. **About you**: weight with the bike, bike weight, where the gear window sits, cinema mode (below), and three helpers:
   using the weight from MyWhoosh, connecting the devices in MyWhoosh, starting MyWhoosh from the Click.
4. **Gears**: the gear table (below).
5. **MyWhoosh**: what to set there once (below), start with Windows, shortcuts and updates.

It saves `%APPDATA%\TrainerBridge\config.json` (only what differs from the defaults) and starts the bridge. That
folder holds all the bridge keeps: `config.json`, `config.defaults.json` (every key with its default, written on each
start), `state.json` (the gear, the ERG intensity, the ride modes, the riders, when Zwift last enabled the left
Click) and `logs\`. Later the tray menu has **Settings…**: the same pages with the sections on the left and Save. The gears take effect at once;
when something else changed (devices, the rider, the helpers) it offers to restart the bridge. `TrainerBridge.exe setup`
opens the wizard on its own.

**Updates.** A minute after it starts, and then every 6 hours, the bridge asks GitHub for the latest release. A newer
one is installed by itself while no ride is on (MyWhoosh not running): it downloads the zip, checks it against the
SHA-256 that GitHub gives, checks the new exe runs, puts it in place of the old one and restarts (a note says so).
With "Install updates by themselves" off (settings → MyWhoosh) the tray menu offers "Install update …" instead;
`TrainerBridge.exe update` does it by hand. Only the single-file exe from a release updates itself; a build of many
files (a developer's) only shows the release's page. Settings: `CheckUpdates`, `InstallUpdates` (both true),
`UpdateRepository`.

**Gears…** in the tray menu opens the settings at Gears: the gear table, applied at once without a restart (the gear becomes the one nearest
the ratio you ride; each rider's remembered gear moves the same way). Every choice says, for your weight, the cadence
of a 12 % climb at 150 W in gear 1, the speed at 95 rpm in the hardest gear and how much one step changes the power on
the flat; a strip shows the gears on a line (equal steps equally apart) with the start gear and the gears in use now.
Also there: the start gear, "hold + or − to keep shifting" (after 0.5 s one gear every 0.25 s; B held stays the ride
mode switch) and "smooth shifts" (the resistance changes over about a second, as a real bike speeds up, instead of at
once). **On a flat road (FLAT)**: FLAT's own gears, since a flat road needs none of a climbing table's easy half:
"Flat-road gears" (the default: 30 gears 1.60–5.00, steps of 4 %; at 90 rpm gears 4–19 ride 60–300 W and gear 30
about 1000 W, for a sprint), "the same as in SIM", or your own; a second strip shows them over the SIM gears. Going
between SIM and FLAT keeps the load: the gear becomes the one nearest the ratio you chose last, so going back lands in
the same gear (the gear window shows the number in the table of the mode, e.g. 24 / 30 in SIM, 11 / 30 in FLAT).
Why the tables: in the rides so far the flat took 71 % of the time in gears 11–12, climbs of 8 % and more
were all in gear 1 at 57–70 rpm, and gears 15–24 were used 3 % of the time (PLAN.md, "Gears").

**MyWhoosh's screen.** Menus, turns at junctions and reading the rider work from what MyWhoosh shows: they were
mapped on MyWhoosh 6.3 full screen at 1920×1080 and are scaled to other 16:9 screens (other shapes are untested).
MyWhoosh from the Microsoft Store is started by itself; for another install give the path to `MyWhoosh.exe` in
`MyWhooshLaunch`. With MyWhoosh on a phone, tablet or another computer the wizard's Firewall card lets
`TrainerBridge.exe` in (DirCon listens on TCP 36868; Bonjour answers on UDP 5353).

To build it yourself: the .NET 10 SDK, then `.\scripts\release.ps1` (the zip in `artifacts\`) or
`dotnet publish src\TrainerBridge -c Release -o out` (needs the .NET 10 Desktop Runtime to run).
The calibration of the gear mode (`TrainerSim*`, see "Settings") is tuned for the D500 V2. On another trainer the
gears will work, but the load may differ from the calculated one; you can adjust it from the ride log `logs\ride-*.csv`.

## How to ride

1. Start the bridge (a desktop shortcut is handy). The bridge runs in the tray; the window with the gear number
   appears in the bottom left corner (above MyWhoosh's Menu button) when MyWhoosh is running, and hides when it is
   closed. At its bottom a small drawing for each link: the trainer, the Click (with the left one: left, right) and the
   app (a screen: MyWhoosh). Green: connected, amber: reconnecting, red and struck through: not connected.
2. Start MyWhoosh. It connects to "Trainer Bridge" by itself (after the first setup, see below), and after the
   bridge restarts it also reconnects by itself.
3. Ride. In Free Ride the mode is SIM (the first time; later the mode you chose last, see 5): gears change the load.
   In a workout the mode is ERG: the trainer holds the
   workout's power, and gears do not affect it. A workout stands still until you pedal, and MyWhoosh sends no targets
   then: the bridge keeps the last one, so the first pedal strokes already meet it. Only after 20 seconds of pedalling
   without a target (ERG switched off in MyWhoosh) does it go back to the gears. MyWhoosh sends the grade only while
   the avatar is moving; until the
   first pedal strokes the window shows "trainer free". If Gradient is off in MyWhoosh, it sends no grades at all,
   and the bridge keeps a flat road with gears.
4. The Click turns itself off after 66 seconds without presses (that is how it behaves without the Zwift app). To
   prevent this, the bridge (while MyWhoosh is connected) sends the Click a RESET about every 50 seconds (not in the
   middle of a series of shifts): it reboots and is back online in 3–5 seconds, no need to wake it. A press during
   those few seconds is lost. If the Click falls asleep anyway, the first press wakes it (Windows reconnects it by
   itself within a second), and the following presses change gear. With the left Click connected and enabled (see 11:
   by the Zwift app or an unlock helper) the right one does not fall asleep at all, and the bridge sends neither of
   them a RESET: both work without a break. Used alone, the right Click keeps its RESET. The Click reports
   its battery charge in steps of 12.5 %; at 25 % and below the window shows a warning.
5. In a workout (ERG), "+" and "B" change the intensity by ±5 % (from 50 to 150 %); the window shows
   "105 %  target … W". A new workout starts at 100 %; MyWhoosh reconnecting within the workout (a Wi-Fi drop of
   less than 30 seconds) keeps it. The gear and the intensity survive a restart of the bridge.
   **The gear window** shows what the buttons do: the big number is what "+" and B change now (the gear "12 / 24"; in
   a workout with ERG its intensity "100 %"; in the own ERG its power "185 W"), with the "+" and B badges beside it.
   **Ride modes: SIM, FLAT, ERG — hold B for 3 seconds in a ride for the next one.** The window shows the switch
   SIM | FLAT | ERG with the active mode highlighted (white, blue, amber) and the B badge next to it. Once B is held
   past 0.4 s (a press to shift shows nothing) the ring around that B fills and "keep holding: FLAT in 1.1 s" counts
   down; when the ring is full it flashes green and the highlight slides over.
   - **SIM**: MyWhoosh's grades with the gears (free ride).
   - **FLAT**: the gears on a flat road, 0 % ("FLAT  workout" in a workout, "FLAT  0 %" in free ride).
   - **ERG**: in a workout MyWhoosh's targets; in free ride the bridge's own power ("ERG  own  now 183 W", the big
     number its target). The own power starts at the power you ride now (rounded to 5 W; standing still, at the last
     own power, 150 W the first time), "+" / B (or the left Click's "−") change it by 10 W (`OwnErgStepW`), and it
     survives a restart of the bridge.
   B held goes SIM → FLAT → ERG → SIM, and the mode is remembered for that MyWhoosh mode (free ride, after a workout)
   and that MyWhoosh account (the rider read on the home screen or in the pause menu; `state.json`): the next free ride
   starts in the mode chosen in free ride last time, and the window says so ("free ride: FLAT as last time"). The first
   time it is what MyWhoosh asks for: ERG in a workout, SIM in free ride.
   **A workout starts in the mode set before it.** On the screens a workout starts from (the workout's own with Load,
   a calendar day with a workout, and the world and route choice after its Load) the legend shows
   "B Workout starts in ERG | FLAT" with the mode it will start in lit; **hold B** there to switch it. It is
   remembered for that account, and B held within a workout changes that workout only (a Wi-Fi drop within it keeps
   the choice): the next workout starts in the start mode again, and the window says so when it is FLAT
   ("workout: FLAT (start mode)").
   In a workout with ERG MyWhoosh sends no grades, so there SIM is grey and B held goes ERG ↔ FLAT (to ride a
   workout's route with its grades, switch ERG off in MyWhoosh: SIM can then be chosen).
   The short step of that B press (a gear, 5 %, 10 W) is taken back as soon as B is held past 0.4 s, so letting go
   before the 3 s does nothing at all.
   **After a workout** (MyWhoosh shows its summary and, once it is closed, rides on along the route with its grades)
   the mode is FLAT the first time, as in the workout ridden with the gears, until the next ride: "FLAT  after workout"
   in the window (`FlatAfterWorkout: false` — free ride's mode instead); B held there is remembered for after workouts. The same when ERG is
   switched off in a workout.
   **Sprints in a workout ridden in ERG** are ridden in the FLAT gears: when MyWhoosh's target jumps to twice the one
   before or more, and to 400 W or more (124 → 495 W), the trainer stops holding the target and the window shows
   "SPRINT" with the gear. It starts in the gear that gives the sprint's power at your cadence then; "+" / "−" shift,
   and the next sprint starts in the gear you shifted to. When the target falls back the workout is in ERG again, and
   the gear you had before the sprint comes back. Heavy intervals (1.5–1.8 times the target before) stay in ERG.
   Settings → Gears → Sprints in the gears switches it off (`SprintsInGears: false`); A sprint from sets the 400 W
   (`SprintMinW`).
   **Cinema mode.** While a film fills the screen in front of MyWhoosh (VLC, a browser's full-screen video, any app
   but MyWhoosh), the gear window gives way to a small badge in that screen's top left corner: the big number, the mode
   in its colour, the grade and power or the target, a warning, and the countdown while B is held. MyWhoosh's sound is
   off meanwhile and comes back when MyWhoosh is in front again (a sound you muted yourself stays muted). The gears, B
   held and steering go on as usual; menus and turns wait, since the bridge clicks only into MyWhoosh. Settings →
   About you → Cinema mode (`CinemaMode`) and MyWhoosh quiet in cinema mode (`CinemaMute`), both on by default.
6. **Junctions.** Before a junction MyWhoosh shows tiles with arrows at the bottom: Z — left, Y — straight, A — right
   (with the left Click in use its ←, ↑ and → instead, see 11).
   The bridge finds the tile on the screen and clicks it with the mouse (there is no other way to choose a turn in
   MyWhoosh: there is neither a key nor an OpenBikeControl command for it); after the click the cursor moves to the
   bottom right corner, out of sight (`HidePointer: false` puts it back where it was). On the top edge of each tile the
   bridge draws a circle in the button's color with its letter or arrow (dim on the tile that is already selected). If the
   junction has no such direction, nothing happens. The result is written to the log
   (`junction [straight] right: clicked Right … -> chosen`). Tile detection is tuned for a 1920×1080 screen.
   With no tiles, Z and A, while held, move the rider sideways on the road (OpenBikeControl buttons 0x18/0x19). To
   enable this, once: MyWhoosh's connection screen → the OpenBikeControl icon at the top right → Yes.
7. **MyWhoosh menus from the Click.** When a MyWhoosh menu is on screen (profile selection and login, devices, the home screen,
   worlds and routes, workouts, categories and the workout card, the calendar and a day in it, events and an event,
   the garage, settings, pause, the ride summary and "Save your Ride (Unsaved)", the ride reward, LEVEL UP, a
   milestone, "yes / no" questions), the Click buttons control it:
   - Y / Z / A / B — the frame up / left / right / down, to the nearest item in that direction (the letters on the
     Click form a diamond); on worlds and routes they move MyWhoosh's own focus (with OpenBikeControl on; while it is
     off, for example after setting the devices up by hand, the frame moves over the world and route cards and "+"
     clicks them); a route is chosen as soon as MyWhoosh's frame rests on it: its map shows on the right, and Ride
     starts it;
   - "+" — press the selected item;
   - hold "+" (0.6 s) — back (the arrow in the corner, Cancel, No, Resume Ride, Skip);
   - hold Y — the screen's main button (Free Ride, Ride, Resume Ride, Load, Participate, Done, Upload, Save…); on
     the profile selection screen, the profile under the frame (the first one while the frame is elsewhere), and on a
     calendar day with several workouts the one under the frame;
   - on the home screen also: hold Z — calendar, hold A — workouts, hold B — settings.
   - at the end of a ride: **hold B, then A** (the pause menu, the workout summary) — save and exit: the bridge presses
     End Ride, Upload, closes the reward, claims LEVEL UP and a milestone, closes the streak rules and goes on to the home screen by
     itself (on the ride summary hold B needs no second button: Upload is its main button anyway). Every screen after
     a workout also closes with a hold of "+" or Y.
   Where a letter has a hold action, a short press of that letter moves the frame on release. With the left Click
   in use, a short press of a letter does nothing; its arrows move the frame (see 11). The exception is a hold that
   asks first (Z held: close MyWhoosh; B held: save and exit): the right Click's A confirms it, and any other button
   of either Click cancels it (the left Click's → too, though it moves the frame the way A does).
   In the garage "+" shows the framed item on the rider or the bike (the frame alone does not: on the way from the
   left column to Equip it would have chosen the right column's card), and the description's button is an item:
   Unlock (buys it: press twice; then "Congratulations! … Okay", a known screen too) or Equip (puts on the item shown).
   A from any card of the right column reaches that button, and once the item is on the frame goes back to its card.
   One button per action in the hints: where back and the main button are the same (Resume Ride, close) only Y is
   shown, and a screen with a single item (LEVEL UP, the ride reward) shows just "+ Claim" / "+ Close".
   On screen: "+" on the selected item, Y / Z / A / B on the items the frame will move to; circles with an arc are
   buttons to hold; the legend in words (the cross laid out as a diamond, as on the Click) sits in a spot chosen for
   each screen: by the action buttons, on a free strip, or over something the bridge does not touch (in the garage,
   as a column on the right). The gear window hides in menus, but not in the pause menu: the ride goes on behind it.
   When the bridge presses MyWhoosh's power button (held Z, then A) the frame, the badges and the gear window go at
   once, while MyWhoosh takes a few seconds to close.
   **The frame follows the button itself**: the bridge finds the button's real outline on the screen (pills, rounded
   cards, circles, outlined buttons, a selected tab round on one end only, the back button cut by the screen's corner)
   and draws an antialiased ring a few pixels around it with each corner's own radius. Where a button cannot be told
   from its surroundings (a white icon on a white page, a tab in its bar), a square item gets a circle and a low one a
   pill. The frame glides to the next button on the same screen, and about 30 times a second the framed button is
   looked at again: when MyWhoosh animates it (it grows, pulses, shifts a little) the frame follows its outline.
   After a click or a scroll the bridge looks at the screen every 40 ms until it has settled, so the frame shows on
   the new screen right when MyWhoosh's animation ends (during the slide itself it is hidden).
   **Holding** a button for an action fills a ring around its badge (and the "Hold:" badge in the legend) while you
   hold it: full means it fires, then it flashes; let go early and it shrinks back. Holding B in a ride (the ride modes,
   switch) fills the ring around B in the gear window.
   Scrolling: the workout grid has "‹ scroll" / "scroll ›" items at its edges (MyWhoosh scrolls it only with its own
   focus, so the bridge presses OpenBikeControl left/right; the mouse wheel while OpenBikeControl is off); the event list and the garage have "scroll up" /
   "scroll down" items at the top and bottom (mouse wheel). Scrolling is continuous: on the last card in a direction, pressing
   on in that direction scrolls the list and the frame stays at the edge (it never stops on the scroll strips at a
   list's edges), so holding the course through a list is just
   pressing the same letter again. The calendar has month arrows; a day opens with the frame on its workout's Load,
   and with several workouts the frame goes over each one's Load. In settings, on the
   Equipment tab: Gradient has presets 0 / 50 / 100 %, Gear Step ±10 % (the bridge drags the slider), hold Y — Save.
   In a ride, a long press of Y (0.8 s) opens the pause menu (the Y badge with an arc sits on the Menu button). The
   pause menu has "Devices", and **holding A** opens the device screen, connects OpenBikeControl and the sensors that
   are not connected yet, and returns to the pause menu. Its settings icon (the cog) opens the settings during the ride:
   Equipment, Gradient 0 / 50 / 100 %; Save or Cancel goes straight back to the ride (not to the pause menu). After a ride is uploaded, "+" closes the reward window.
   Closing MyWhoosh takes **two different buttons**: hold Z, then A (any other button or 4 s cancels), in the settings
   and on the screens of its start: the profile selection, the login and the device screen (the last two have no power
   button, so the bridge goes on by itself: back to the profiles, or through the settings). On the profile selection
   screen the power button is also an item: "+" twice. MyWhoosh closes immediately, without asking, so the bridge asks
   itself.
   The profile selection screen has every profile card and the dashed "+" card (another account), found wherever they
   are; "+" on it opens MyWhoosh's login, where the frame moves over Email, Password, the eye, Remember Me, Login and
   the rest: "+" on a field only clicks into it, the keyboard types the text (the bridge never types anything there).
   While the riding view's HUD shows (the Menu button at the bottom left), the screen is the ride whatever else seems
   to match, so the world behind the HUD is never taken for a menu.
   Logout and Reset H/W are left out of the navigation. Screens are recognized by colors at check points (captured at
   1920×1080, MyWhoosh 6.3); if a screen is not recognized (MyBunch, Arcade, etc.), the buttons work as in a ride.
   **The screen graph** (`ScreenGraph.cs`): the bridge knows where each item leads, remembers where it has been, and
   after a press expects the right screen. If a press led somewhere else or to an unfamiliar screen, the log gets
   `screen graph: …`, and `logs\shots` gets a screenshot (a new screen variant is added from it). A test makes sure
   that every item, back, main and held button of every screen has its entry in the graph (the password reset and
   the sign-up on the login screen lead to screens not seen yet: a screenshot is saved when they show).
   MyWhoosh's **loading screens** (the splash with the forest road, the logo and "LOADING...", before and after a ride
   and at start-up; the white one with the cyclist logo and a percentage, after Next on the device screen; and a world
   loading after Ride or Load: its picture, the route's name on a purple label, "Loading <route>...") are known
   screens too: nothing to press, and not the ride (the gear window stays hidden, the buttons do
   nothing); the graph expects it after Ride, Load, Participate, Upload and the like.
   `TrainerBridge.exe menu` — what the bridge sees now, where it came from and what it expects.
   `TrainerBridge.exe shot hints [N] [ms]` — the screen with the frame, the badges and the legend drawn in (they are
   left out of ordinary screenshots), N of them ms apart for an animation.
8. **Auto setup.** After profile selection MyWhoosh shows the device connection screen; there **holding A**
   starts auto setup. If MyWhoosh is not connected to OpenBikeControl, the bridge presses its icon and Yes at once.
   Then it waits until MyWhoosh has reconnected its saved devices (15 s after the screen opened and 6 s after the last
   change of MyWhoosh's connection to the bridge: a tile that is connecting is blue, and a tap would cancel it), and
   presses each still-blue tile from `AutoConnectTiles` once (trainer or Power Source, Secondary Power, heart rate,
   cadence, controls; the bridge finds the tiles on the screen, their set depends on what is connected). In the list it
   pairs the one device that fits: for the trainer and Power Source only a network device (LAN: the bridge itself), for
   Secondary Power anything but the bridge (the power meter); if several fit, none is paired and the list is closed
   (a "+" meant to go on would pair the first one: pair the right one by hand). A sensor that is
   not found (heart rate strap not worn, power meter asleep) is skipped: the list is closed and the setup goes on.
   While the bridge presses through the setup (the icon and Yes, a tile and Pair) the Click buttons do nothing in the
   menu, so that none answers MyWhoosh's question before the bridge does.
   The trainer tile is never tapped while MyWhoosh is connected to the bridge (it is green or about to be). When it is
   done and the trainer is connected, the bridge presses Ride. `AutoConnect: true` — also start it on its own, once
   per session. OpenBikeControl alone needs no hold: whenever a device screen shows (the start one or the one from the
   pause menu) and MyWhoosh is not connected to it, the bridge presses the icon and Yes after 2 s (`AutoObc`, on by
   default), so steering, the world and route lists and the menus work after a setup by hand too.
   Cadence and the controls need no hold either: MyWhoosh finds its power source and heart rate again at each start, but
   not these two. 3 s after it connected to the bridge, the bridge pairs each that is still blue with itself, once per
   session (`AutoBridgeTiles`; leave `cadence` out of it if MyWhoosh takes the cadence from another device).
   **A forgotten bridge.** Tapping a connected tile asks "Forget this device?"; Yes on the trainer tile makes MyWhoosh
   drop the bridge but keep its network connection to it open, and while that is open MyWhoosh leaves the bridge out of
   its device lists. When a device screen shows no power source (Power Source blue) although MyWhoosh has been
   connected to the bridge for 20 s or more, the bridge closes that connection: then Power Source lists "Trainer
   Bridge" (LAN) again, and holding A pairs it. The device screen of a ride also has a second look (a clean-up icon at
   the top right, the other icons moved left, seen after going back from a device list); both are known.
   **The rider.** On the home screen and in the pause menu the bridge reads (with the OCR built into Windows) the
   MyWhoosh profile's name and weight ("Weight: 72 kg", "Male | 180cm | 72kg"): the physics then uses that weight plus
   the bike (`BikeMassKg`, 11 kg) instead of `RiderMassKg`, and each rider keeps their own last gear (another profile
   gets theirs, a new one the start gear). The gear window shows "Name · 72 kg" when the ride starts; `status` has a
   "rider:" line; the riders are kept in `state.json` (`ReadRider: false` turns it off).
9. After the ride: tray icon → "Exit (release the trainer)". If you just close MyWhoosh, the bridge releases the
   trainer by itself after 5 seconds.
10. **Starting MyWhoosh from the Click.** While MyWhoosh is not running, the bridge leaves the Click alone (no
    keep-alive), so it falls asleep after about a minute. Press any of its buttons: when it wakes up and connects,
    the middle of the screen shows "MyWhoosh is closed. Hold: Y Start MyWhoosh". Hold Y, then press A to confirm
    (any other button cancels); the offer goes away after 30 s or once MyWhoosh runs.
11. **The left Click v2** (optional, `LeftClickAddress`; the setup wizard finds it). In a MyWhoosh menu its arrows
    move the frame in their direction and "−" goes back. On the right Click, "+" and every hold work as before (held
    Y is the main button), but a short Y / Z / A / B does nothing, except to answer a hold that asks first (A
    confirms closing MyWhoosh, or save and exit). The hints then show the arrows (↑ ← → ↓ in blue)
    instead of Y / Z / A / B, and "−" on the back button. In a ride ← and →
    steer, at a junction ←, ↑ and → click the tile that way (the badges on the tiles show the arrows; the right Click's
    letters then keep their ride actions: Z and A steer, Y held opens the pause menu), and "−" is the step down (the
    gear, the ERG intensity or the own ERG power): "+" on the right goes up, "−" on the left goes down, and B on the
    right only changes the ride mode (held 3 s); the gear window shows "+" and "−". ↓ is free for now. Once the left Click
    has connected it counts as in use (through its RESETs and naps); until then B steps down as before.
    The gear window has a drawing for each puck (left with "−", right with two buttons; amber while it reconnects); in
    a menu, where the gear window is hidden, the legend says "Left Click reconnecting…" for those seconds.
    **Enable the left Click once a day, and neither Click needs a restart.** Not enabled, the left puck stops sending
    presses about 50 s after it connects (it says nothing, the presses just stop) and the right one falls asleep 66 s
    after the last press, so while MyWhoosh runs the bridge restarts (RESET) both: the left one every 40 s
    (`LeftClickKeepAliveSeconds`), the right one every 50 s, at a pause in the presses; each is back in a few seconds,
    and presses in those seconds are lost. Enabled, with both Clicks in use together, neither needs a restart: both
    work without a break (with the left one connected the right one does not fall asleep). The right Click alone is
    restarted every 50 s either way. Enabling goes through Zwift's servers, so it needs the internet (about once a
    day); without it everything works, with the restarts. Two ways to enable it (`ClickUnlockBy`):
    - **The Zwift app** (a free Zwift account is enough): pair the Click there (start Zwift, let it find the Click,
      close it: no ride needed); it stays enabled for about a day, through reconnects and restarts. Before the bridge
      can do it for you, start Zwift once, sign in and pair the trainer and both Clicks there, so that Zwift finds them
      by itself later. The settings window finds Zwift where Windows lists it or in the usual folders; when it is not
      there it offers to install it (with winget, from Zwift's own site), zwift.com/download (Zwift is not in the
      Microsoft Store), or to choose ZwiftLauncher.exe in a folder of its own. With
      `ClickUnlockBy: Zwift` the bridge does it itself: when MyWhoosh is started from the Click's offer and the Click
      was last paired in the Zwift app 20 h ago or more (or the bridge has seen it not enabled since), it starts the
      Zwift app first (through its launcher, signed in already; LET'S GO is found by its words), waits until Zwift has
      connected the left Click, closes Zwift and starts MyWhoosh, all in
      a minute or two. The top of the screen says "Zwift is starting: wait" while Zwift loads. Once Zwift is on its
      pairing or home screen and looks for devices, a big orange panel in the middle of the screen says "Press the left
      Click now": that is the moment to press it. A few seconds after Zwift has connected it, Zwift's
      window goes and MyWhoosh starts (Zwift finishes quitting out of sight). Until then the bridge leaves the right
      Click alone too, so that Zwift gets the left one quickly. `TrainerBridge.exe zwift` does the same at once, without
      MyWhoosh.
    - **An unlock helper** (`ClickUnlockBy: Helper`, the default): a small program that enables the Click without the
      Zwift app. It does not come with Trainer Bridge: ask the developer for it, lex019020@proton.me.

    The bridge tells from the puck's first seconds after each connection whether it is enabled (it then asks for the
    unlock once instead of twice); `TrainerBridge.exe status` says which it is. Right after the bridge's own Zwift step
    the puck asks nothing at all (it has not rebooted since the Zwift app had it): within `ZwiftUnlockHours` of that
    pairing this counts as enabled too, so neither Click is restarted. A puck that has been connected longer
    when MyWhoosh starts gets its restart at once. Two minutes after MyWhoosh is gone the bridge lets the left Click go
    so that it falls asleep (connected, it never does and runs its battery down); once MyWhoosh runs again a press wakes
    it, like the right one.

Do not run BikeControl at the same time as the bridge: the Click and the trainer accept only one connection.

## First MyWhoosh setup

Settings → Equipment:
- **Virtual Shifting: Off** (the bridge handles the gears).
- **Direct Connect: On**, Auto Connect: On.
- **Reset H/W Save Data** — forget old devices (otherwise MyWhoosh will try to connect to the trainer directly,
  and the trainer accepts only one controller).

Then, with the bridge running, in the device connection window:
- **Smart Trainer / Controllable**: "Trainer Bridge" (network / Direct Connect icon).
- **Power** and **Cadence**: also "Trainer Bridge".
- **Heart Rate**: the heart rate monitor directly, as before.
- Connect the power meter on the bike, if you have one, directly in MyWhoosh; the bridge does not touch it. If you
  want the power to go through the bridge: `PowerMeterAddress` and `PowerSource: Auto` in the settings, and in
  MyWhoosh Power → Trainer Bridge.
- **Gradient** in Equipment softens the grades MyWhoosh sends to the trainer (50 % halves them, off means no grades).
  The bridge takes the grade it receives as is: for honest climbs set 100 %, for easy ones 50 %.

## Settings

`%APPDATA%\TrainerBridge\config.json` — only what you need to change (all keys and default values are in
`config.defaults.json` next to it; the bridge writes it on start).

- `TrainerAddress`, `ClickAddress`, `PowerMeterAddress` — Bluetooth addresses (the setup wizard, or `TrainerBridge.exe scan`).
- `RiderMassKg` — the mass of the rider with the bike until MyWhoosh's weight is read, `BikeMassKg` — the bike
  (added to the weight read in MyWhoosh), `StartGear` — the gear after start and for a rider seen the first time
  (0, the default: the gear nearest ratio 2.40, the flat cruising gear).
- `Gears`: `Zwift` (default, 24 gears 0.75–5.49), `Climbing` (24 gears 0.50–3.50), `Fine` (30 gears 0.50–3.50) or
  `Custom` (`GearEasiest`, `GearHardest`, `GearCount`, equal steps); `GearRatios` — a list of your own instead.
  `GearRepeat` (true), `GearRepeatDelayMs` (500), `GearRepeatMs` (250) — holding "+" / the left "−";
  `ShiftSmoothingS` (0) — how long a shift takes to settle.
- `FlatGears`: the gears in FLAT — `FlatRoad` (default, 30 gears 1.60–5.00), `Same` (the table of `Gears`) or
  `Custom` (`FlatGearEasiest`, `FlatGearHardest`, `FlatGearCount`).
- `PowerSource`: `Trainer` (default, the bridge does not touch the power meter), `Auto` (the power meter while it
  sends data, otherwise the trainer), `Meter`. `MeterSmoothingS` (3) — the power meter's power is its mean over this
  many seconds (0: each reading as it comes); a single-sided crank's figure swings from one pedal stroke to the next.
- `LogPowerMeter` (false) — an experiment: with `PowerSource: Trainer` the bridge still connects to the power meter at
  `PowerMeterAddress`, only to write its power and cadence into the ride log next to the trainer's; MyWhoosh still
  gets the trainer's power and cadence, and cannot pair that power meter itself (most take one connection).
  `TrainerBridge.exe power-report` then shows, ride by ride, how far apart the two are and whether the gap grows as the
  trainer warms up (see "Commands").
  Any power meter or cadence sensor of the bridge is held only while MyWhoosh runs (or is connected to the bridge from
  another device): about 10 s after it is closed the meter is let go, so it can fall asleep and its maker's app can
  connect to it.
- `SecondPowerMeterAddress` (empty) — for the same experiment, another power meter on the same bike (power pedals next to
  a crank): the bridge connects to it only to write its power, cadence and left pedal's share into the ride log.
- `CadenceAddress` — the cadence from a power meter's crank turns (Cycling Power) or a cadence sensor (Cycling Speed
  and Cadence) at this address; empty (default): the trainer's. A device that takes one connection (a power meter,
  usually) is not found by MyWhoosh while the bridge holds it: a power meter chosen in Settings sends its power through
  the bridge too (`PowerMeterAddress`, `PowerSource: Auto`). While it is not connected the trainer's cadence is used,
  and 0 while it sends nothing (the cranks stopped).
- `GearMode`: `TrainerSim` (default: the trainer is in simulation mode, the bridge computes the full force on the
  virtual bike in the gear — rolling, grade and air — at the current flywheel speed and passes it to the trainer as a
  grade, several times per second and immediately on each shift), `Power` (the bridge sets the trainer's power — it
  feels like ERG) or `GradeOffset` (the grade is shifted by `GradePerGear` %).
- `TrainerSim` calibration for the D500 V2 (tuned from the ride log `logs\ride-*.csv`): `TrainerGearRatio` 2.6
  (the trainer's speed/cadence with the Zwift Cog, visible in `status`; the cadence check learns the real one while
  you ride and starts from this), `TrainerSimMassKg` 85 (how the trainer
  responds to grade), `TrainerCwFactor` 0.26 (what share of the FTMS air resistance it applies — that is why air is
  passed as grade).
- `CdA`, `Crr`, `GradeScale`, `MaxPowerW`, `WheelCircumferenceM` — gear physics.
  On the flat at 90 rpm with the Zwift gears: 1st gear ≈ 10 W, 12th ≈ 130 W, 24th hits `MaxPowerW`.
- `JunctionClicks: false` — do not choose turns; `ClickJunction` — which buttons map to which direction;
  `JunctionHints: false` — no circles above the tiles; `ClickButtonColors` — their colors;
  `ClickObcButtons` — what the buttons do when there is no junction.
- `OverlayCorner`: `BottomLeft` (default), `TopLeft`, `TopRight`, `BottomRight`; `ShowOverlay: false` — no window;
  `OverlayOnlyWithMyWhoosh: false` — always show the window.
- `CinemaMode: false` — no cinema mode (the gear window stays over a full-screen film); `CinemaMute: false` —
  MyWhoosh keeps its sound in cinema mode.
- `ClickKeepAlive`: `Reset` (default, a RESET `ClickKeepAliveSeconds` = 50 s after the Click connects, only while
  MyWhoosh is connected, and not while the left Click is connected and enabled) or `None` (the Click
  falls asleep after 66 s). Frequent reboots drain the Click's battery faster.
- `LeftClickAddress` — the left Click v2 (empty: none); `LeftClickKeepAlive`: `Auto` (default: a RESET only while the
  puck is not enabled), `Reset` (always, the old way) or `None` (never);
  `LeftClickKeepAliveSeconds` (40, at most 44) — its RESET after each connection, before it locks at about 50 s. Its
  ← → steer through `ClickObcButtons` / `ClickJunction` under the names `Left` and `Right` (built in: 0x18 / 0x19 and
  the tile on that side), and ↑ picks a tile under the name `Up` (built in: straight).
- `ClickUnlockBy` — how the left Click gets enabled: `Helper` (default: an unlock helper; put it next to
  TrainerBridge.exe, named `click-unlock-helper*.exe`, and that is all: it is found even while the bridge runs, and
  updates leave it there; or give its path in `ClickUnlockHelper`. It does not come with Trainer Bridge, ask the
  developer for it: lex019020@proton.me), `Zwift` (the Zwift app before MyWhoosh, see How to ride, 11; it needs the Zwift app signed in
  to a Zwift account, a free one is enough, with the trainer and both Clicks paired there once; `ZwiftUnlockHours`
  (20) — how old its last pairing of the Click may be, `ZwiftLauncher` — the launcher, empty: found where Windows
  lists the Zwift app or in the usual folders) or `None`. Not enabled, the bridge restarts both Clicks
  about once a minute; enabled either way and both in use, neither; the right Click alone is restarted either way. In the settings window: Trainer and Clicks → Enable the left Click (shown with a left Click).
- `LaunchOffer: false` — no offer to start MyWhoosh from a woken Click; `MyWhooshLaunch` — how to start it (the
  Microsoft Store app by default, or a path to `MyWhoosh.exe`).
- `ErgIntensityStep` / `ErgIntensityMin` / `ErgIntensityMax` — the intensity step and limits in ERG.
- `RideSwitch: false` — no ride modes on holding B in a ride (always what MyWhoosh asks for); `RideSwitchHoldMs` (3000) — how long to hold B;
  `OwnErgStepW` (10) — the own ERG's step.
- `SprintsInGears: false` — a workout's sprints in ERG as well; `SprintJump` (2.0) — how many times the target before
  a sprint's is; `SprintMinW` (400) — the least target that is a sprint (MyWhoosh's watts, before the intensity).
- `MenuNavigation: false` — leave the Click buttons alone in MyWhoosh menus; `MenuHoldMs` (600) — how long to hold a
  button in menus; `MenuLongPressMs` (800) — how long to hold Y in a ride to open the pause menu.
- Network: `DeviceName` ("Trainer Bridge", the name MyWhoosh lists), `DirConPort` (36868), `ObcEnabled` /
  `ObcPort` (true, 36867: OpenBikeControl, for steering), `ControlPort` (36890: the commands such as `status`, on this
  computer only), `DataRateHz` (2: trainer data to MyWhoosh per second), `AppGoneSeconds` (5: seconds without
  MyWhoosh before the trainer is released).
- Load: `MinPowerW` (30) — the lowest target; `MaxPowerRateWps` (250) — how fast the computed target may change per
  second; `LowCadenceRpm` (20) — below it the trainer gets a light flat road instead of a power target;
  `CadenceSmoothing` (0.6); `ClickBatteryLowPercent` (25) — when the window warns about a Click's battery.
- Helpers: `AutoConnect` (false: the device screen connects the missing devices when A is held; true: also by itself,
  once per MyWhoosh session), `AutoObc` (true: OpenBikeControl is turned on there by itself), `AutoBridgeTiles`
  (`["cadence", "speed / control"]`: the tiles paired there with the bridge by themselves; `[]` = none), `ReadRider` (true: the
  profile's name and weight are read), `HidePointer` (true: after the bridge clicks, the mouse pointer goes to the
  bottom right corner instead of back), `FlatAfterWorkout` (true: after a workout the road stays flat until the next
  ride).
- `ScreenshotOnLetterButtons: true` — for debugging: a screenshot in `logs\shots` when Z/Y/A is pressed;
  `HintsInCaptures: true` — the hints show up in screenshots (normally they are kept out of captures so they do not get in the way of recognition).

Logs: `%APPDATA%\TrainerBridge\logs\bridge-YYYY-MM-DD.log` (every MyWhoosh command is logged; a new file each day,
kept 14 days), `ride-YYYY-MM-DD.csv` — the ride second by second (gear, grade, power, cadence; kept).

## Commands

```powershell
TrainerBridge.exe                       # the bridge with the window and the tray
TrainerBridge.exe setup                 # the setup wizard
TrainerBridge.exe setup-checks          # what this computer needs, as text (also over SSH)
TrainerBridge.exe update                # install a newer release now (the single-file exe; the bridge closed)
TrainerBridge.exe set KEY VALUE         # write one setting into config.json (restart the bridge to apply)
TrainerBridge.exe --version             # the version
TrainerBridge.exe setup-preview dir      # the wizard's pages drawn into pictures (developer tool)
TrainerBridge.exe settings-preview dir climbing   # the settings' pages, the gears page with that table
TrainerBridge.exe settings-preview dir 1536x826   # ... in a window that size (1920×1080 at 125 %, as maximized)
TrainerBridge.exe overlay-preview out.png 5      # the gear window in its states, 5 times its size (the website's pictures)
TrainerBridge.exe badge-preview out.png 3        # cinema mode's badge in its states, 3 times its size
TrainerBridge.exe make-icon src\TrainerBridge\app.ico docs\logo.png   # the logo (Ui/AppIcon.cs) as the icon file and picture
TrainerBridge.exe scan 15               # find the trainer and the Click, suggest addresses for config.json
TrainerBridge.exe status                # state of the running bridge
TrainerBridge.exe shutdown              # close the running bridge (releases the trainer)
TrainerBridge.exe gear up|down|12       # change gear on the running bridge
TrainerBridge.exe junction [left|straight|right]   # what is on screen / click a tile
TrainerBridge.exe menu                  # which MyWhoosh screen the bridge recognized, its items and the selected one
TrainerBridge.exe press +|b|a|y|z [ms]  # press a Click button (to test menus and junctions)
TrainerBridge.exe press up|down|left|right|minus [ms]   # a left Click button
TrainerBridge.exe click-test 90 --left ADDR --frames    # the left Click's frames, presses and RESETs
TrainerBridge.exe click-test 160 --left ADDR --keepalive auto   # is the left Click enabled (RESET only if not)
TrainerBridge.exe zwift                 # the Zwift app pairs the left Click now (ClickUnlockBy Zwift)
TrainerBridge.exe click X Y / probe X Y # click a point in MyWhoosh / pixel color (mapping menus)
TrainerBridge.exe log 50                # tail of the running bridge's log
TrainerBridge.exe trainer-test info     # trainer capabilities (no load)
TrainerBridge.exe click-test 60         # Click presses to the console
TrainerBridge.exe meter-test 60         # power meter data to the console (--second: SecondPowerMeterAddress)
TrainerBridge.exe power-report          # the trainer's power against the power meter's in the last day's ride logs
TrainerBridge.exe power-report 2026-12-14 --block 10   # ... of that day, in 10-minute blocks (or name the files)
TrainerBridge.exe dircon-probe          # connect to a DirCon trainer like MyWhoosh does (a check of the server)
```

The ride log `logs\ride-YYYY-MM-DD.csv` has a row per second while MyWhoosh rides: the mode, the gear, what the
trainer was told, its speed, cadence and power (`power`), and, when the bridge holds a power meter (`LogPowerMeter`,
or `PowerSource` `Auto` / `Meter`), the meter's mean power since the row before (`meter_power`), its cadence
(`meter_cadence`) and, from a dual-sided one, the left pedal's own watts (`meter_left`); `meter2_*` is the same of the
meter at `SecondPowerMeterAddress`. Each day has its own file. `power-report` reads them: for each ride (from its first
pedal stroke; 5 minutes without one begin another) every source's power in blocks of minutes, then each two against each
other: the gap and how far it wanders, how much it changes per hour at the same power (as the trainer warms up), and,
when the power varied by 60 W or more, whether it is an offset in watts or a percentage (ride some steps for that). A
single-sided meter doubles one leg, so its gap holds the legs' balance too: next to a dual-sided meter compare a left-only
one with that meter's `left x2`.

The `trainer-test power|sim ... --yes` commands change the trainer's load — use them only when someone is pedaling
the bike and MyWhoosh is not connected to the trainer. The bridge must be closed then (the trainer and the Click hold
a single connection).

## Questions

**Can I use a Zwift Click with MyWhoosh?** Yes, a Zwift Click v2, through this bridge: the bridge connects to the Click
over Bluetooth, and its buttons shift the bridge's virtual gears, switch the ride mode, change a workout's intensity
and work MyWhoosh's menus. In MyWhoosh set Virtual Shifting off and pick "Trainer Bridge" as the trainer.

**Do I need the Zwift app?** No, but with the left Click not enabled the bridge has to restart both Clicks about once a
minute: the left one every 40 s (it stops sending presses about 50 s after it connects), the right one every 50 s (it
falls asleep); a press in the few seconds a restart takes is lost. Enabled, with both Clicks in use, neither needs a
restart: both work without a break, which also saves their batteries. Two ways: pair the Click in the Zwift app once a day (start Zwift, let it
find the Click, close it; no ride, a free account is enough; with `ClickUnlockBy: Zwift` the bridge does that itself
before MyWhoosh), or an unlock helper, which does not come with Trainer Bridge: ask the developer for it,
lex019020@proton.me. With the right Click alone it is restarted every 50 s either way.

**Which trainers work?** A smart trainer with Bluetooth FTMS (power and simulation control). The load in the gears is
calibrated on a Van Rysel D500 V2; on another trainer the gears work, but the load may differ from the calculated one
(`TrainerSim*` in the settings).

**Does MyWhoosh have to run on the same computer?** No: on a phone, tablet or another computer on the same network it
finds the bridge too (with Bonjour and the Windows Firewall allowing it). Turns at junctions and menu control need
MyWhoosh on the same Windows computer, because the bridge reads its screen and clicks with the mouse.

**Does it need the internet or an account?** No. It talks to GitHub only to look for a newer release (`CheckUpdates: false`
turns that off).

**Is there a version for macOS?** Yes, an early one by [Konstantin Ždanović](https://github.com/zdanovic) ([`mac-v…` releases](https://github.com/lex019020/trainer-bridge/releases?q=mac-v&expanded=true), macOS 13 or later,
Apple Silicon or Intel), a menu-bar app on the same `TrainerBridge.Core` engine (`src/TrainerBridge.Mac`). It rides with the
trainer, both Zwift Clicks, a power meter or cadence sensor, DirCon and OpenBikeControl. What reads MyWhoosh's screen
(menus from the Click, turns at junctions, OpenBikeControl → Yes, reading your weight, cinema mode), the setup wizard
and enabling the left Click are Windows-only so far. Installing is in the release's notes (the app is not notarized,
so macOS asks once before it opens it); building from source is in [mac/README.md](mac/README.md), status and
architecture notes in [docs/macos.md](docs/macos.md).

## Development

```powershell
dotnet test                                   # unit tests (physics, FTMS, DirCon, Click, menus, junction tiles)
git config core.hooksPath .githooks           # once per clone: no pushes straight to main
```

`main` takes changes through pull requests only: work on a branch, push it, `gh pr create`. GitHub's branch
protection guards `main`, and `.githooks/pre-push` refuses a push to it on your computer as well
(`ALLOW_MAIN_PUSH=1` for a deliberate exception). Every pull request and every change of `main` is built and tested on
GitHub (`.github/workflows/ci.yml`: Windows, `dotnet build` and `dotnet test`; the test results are kept with the
run); a pull request is merged only when that check is green.

Releases are made by GitHub too (`.github/workflows/release.yml`): a pull request that raises `<Version>` in
`Directory.Build.props` publishes, once merged, the release `v<version>` with the self-contained zip
(`scripts/release.ps1`), after the tests pass. Its text is `docs/releases/v<version>.md` (installing and what's new,
for people), followed by GitHub's list of the merged pull requests. A version that already has its tag publishes
nothing. macOS releases are separate and started by hand (`.github/workflows/release-mac.yml`): the tag
`mac-v<version>` from `mac/VERSION`, the text `docs/releases/mac-v<version>.md`, and never marked as the latest
release, so `/releases/latest` and the Windows updates stay on Windows.

If the bridge runs on another computer (by the TV), `scripts\laptop.ps1` builds here and works with it over SSH
(the host name from `~/.ssh/config`: the `-HostAlias` parameter, the `TRAINER_BRIDGE_HOST` variable or the
`scripts\laptop.host` file, which is not in git):

```powershell
.\scripts\laptop.ps1 -Deploy -Start           # build, install on that computer and start in the user's session
.\scripts\laptop.ps1 -Stop                    # close the bridge there (make sure no ride is on)
.\scripts\laptop.ps1 -Status                  # bridge state (trainer, Click, MyWhoosh)
.\scripts\laptop.ps1 -Logs -Tail 100 [-Follow]
.\scripts\laptop.ps1 -Summary -Since 17:00:00 # drops and reconnects in the log after a ride
.\scripts\laptop.ps1 -Run 'trainer-test info' # checks over SSH: trainer-test, click-test, meter-test, dircon-probe
.\scripts\laptop.ps1 -Screenshot              # screenshot to .\screenshots
.\scripts\laptop.ps1 -Shortcut                # desktop shortcut
.\scripts\laptop.ps1 -Exec 'Get-Process'      # any PowerShell there
.\scripts\release.ps1 [-Publish]              # self-contained zip for another PC (-Publish: a GitHub release)
```

Code layout: `src/TrainerBridge.Core` — everything not tied to the OS, including the engine
(`Engine/BridgeEngine.cs`): FTMS, the DirCon server, OpenBikeControl, the Click protocol, gear physics, junctions; it
needs the operating system only through the interfaces in `Platform/IPlatform.cs`. `src/TrainerBridge` — their
implementation for Windows (`Platform/WindowsPlatform.cs`: BLE on WinRT, mDNS via Bonjour `dns-sd`, screen capture
and mouse), the window, the tray and the commands. `src/TrainerBridge.Mac` — the macOS implementation (`net10.0-macos`:
CoreBluetooth, native Bonjour `DNSServiceRegister`, menu bar, click-through HUD; see [mac/README.md](mac/README.md)).
`tests/TrainerBridge.Tests` — xUnit (MyWhoosh junction screenshots in `Data/`). The plan and verified facts about
protocols and devices — `PLAN.md`. macOS port status and platform notes — [docs/macos.md](docs/macos.md).

The Zwift Click and OpenBikeControl protocols were worked out from the open source code of BikeControl and
qdomyos-zwift; the code here is original, their files were not copied (BikeControl has a non-commercial license,
qdomyos-zwift is GPL-3.0).

## Contributors

- [lex019020](https://github.com/lex019020): the bridge.
- [Konstantin Ždanović](https://github.com/zdanovic): the macOS version (`src/TrainerBridge.Mac`, `mac/`), pull request #36.

Ideas, bug reports and pull requests are welcome: see [Development](#development).

## License

Trainer Bridge — copyright (C) 2026 lex019020 and the contributors above. This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3
of the License, or (at your option) any later version. It is distributed in the hope that it will be useful, but
WITHOUT ANY WARRANTY; see [LICENSE](LICENSE) for the full text.

Not affiliated with or endorsed by Zwift, MyWhoosh or Decathlon (Van Rysel); their names and products belong to their
owners and are mentioned only to say what this works with. The screenshots in `tests/TrainerBridge.Tests/Data` are
small crops of MyWhoosh's screen, kept as test data for the junction detection.
