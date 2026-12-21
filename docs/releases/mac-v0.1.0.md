The first macOS version of Trainer Bridge: a menu-bar app on the same engine as the Windows one, built by
[@zdanovic](https://github.com/zdanovic) (#36). It is an early version: the trainer, the Clicks and MyWhoosh work, but
the features that read MyWhoosh's screen are Windows-only so far (see below).

## Install

1. Download `TrainerBridge-0.1.0-macos-universal.dmg` below (macOS 13 or later, Apple Silicon or Intel), open it and
   drag `TrainerBridge.app` into Applications. The `.zip` holds the same app; the `.sha256` file has both checksums.
2. The app is not signed with an Apple Developer ID or notarized, so macOS will not open it the first time. Either try
   to open it once, then System Settings → Privacy & Security → "Open Anyway"; or run this in Terminal:
   ```bash
   xattr -cr /Applications/TrainerBridge.app
   ```
3. Allow Bluetooth and Local Network when macOS asks: without Local Network, MyWhoosh does not find the bridge.
   Bonjour is part of macOS, so there is nothing else to install.
4. On the first start the bridge looks for your trainer, Clicks and power meter or cadence sensor for 20 seconds
   (turn the pedals, press a Click button) and saves them in `config.json`. Menu bar → "Scan for Devices…" looks again,
   "Open Config Folder" opens the settings.
5. MyWhoosh → Settings → Equipment: Virtual Shifting off, Direct Connect on. Pick "Trainer Bridge" as the smart
   trainer, power and cadence, then press the OpenBikeControl icon → Yes. If MyWhoosh or another app was paired with
   the trainer over Bluetooth before, reset that first (Reset H/W Save Data): macOS cannot keep a second app off the
   trainer.

Tested on macOS 26.1 (Apple Silicon) with a Van Rysel D500 V2, both Zwift Click v2 pucks and MyWhoosh on the same Mac:
a 31-minute ride without errors. Intel Macs are built for but not tested yet.

## What works

- The trainer over Bluetooth FTMS, with the same virtual gears, ride modes (SIM, FLAT, ERG) and sprints in the gears
  as on Windows.
- The right and left Zwift Click v2: gears, B held for the ride mode, the intensity in ERG.
- A power meter or cadence sensor for cadence (a power meter's power goes to MyWhoosh through the bridge).
- MyWhoosh on this Mac, or on a phone, tablet or another computer on the same network, over Direct Connect;
  steering through OpenBikeControl.
- The gear window, always on top and click-through, and the menu-bar icon with the links' state, the gear table and
  your weight.

## Not on the Mac yet

- Anything that reads MyWhoosh's screen or clicks in it: menus from the Click, turns at junctions, pressing
  OpenBikeControl → Yes for you, reading your weight, cinema mode.
- The setup wizard and the settings window: the settings are in `config.json` (see the
  [README](https://github.com/lex019020/trainer-bridge#settings)).
- Enabling the left Click (the Zwift app or an unlock helper). A left Click that is not enabled is restarted about
  every 40 s, as on Windows without enabling; a press during a restart is lost.
- Updating itself: download a newer `mac-v…` release when there is one.

Building from source, signing and the architecture: [mac/README.md](https://github.com/lex019020/trainer-bridge/blob/main/mac/README.md)
and [docs/macos.md](https://github.com/lex019020/trainer-bridge/blob/main/docs/macos.md).
