# Trainer Bridge for macOS

Native Swift menu-bar & HUD application for macOS 13+ (Universal Binary: Apple Silicon + Intel) that lets **Zwift Click v2** (Right + Left) control virtual gears, ride modes (`SIM` / `FLAT` / `ERG` / `SPRINT`), steering, camera, and menus in **MyWhoosh** with an FTMS smart trainer (calibrated for Van Rysel / Decathlon D500 V2).

## Install from Release DMG

1. Download `TrainerBridge-<version>-macos-universal.dmg` from a `mac-v<version>` GitHub Release (macOS releases are versioned independently in `mac/VERSION` so they never interfere with Windows `v<version>` releases).
2. Open the `.dmg` and drag **TrainerBridge.app** into **Applications**.
3. On first launch of an unsigned open-source build, clear macOS's quarantine flag once in Terminal:
   ```bash
   xattr -cr /Applications/TrainerBridge.app
   ```
4. Launch **TrainerBridge** from Applications (or Spotlight) and allow **Bluetooth** and **Local Network** permissions.

## Build & Install Locally

```bash
# Fast native build -> mac/build/TrainerBridge.app
./mac/build.sh

# Build + install directly to /Applications/TrainerBridge.app and launch
./mac/install.sh

# Build Universal (arm64 + x86_64) DMG, ZIP, and SHA-256 -> artifacts/
./mac/release.sh
```

To sign with a local certificate or Apple Developer ID (avoids repeated Bluetooth prompts across rebuilds):
```bash
CODESIGN_IDENTITY="Your Certificate Name" ./mac/build.sh
```

## Homebrew Cask

A ready-to-use Cask formula template is in [`mac/Casks/trainer-bridge.rb`](Casks/trainer-bridge.rb). Copy it into your own `homebrew-tap` repository (`Casks/trainer-bridge.rb`) and update `version` + `sha256` from the `.sha256` file in each release.

## MyWhoosh Setup

In **MyWhoosh → Settings → Equipment**:
- **Direct Connect:** On
- **Virtual Shifting:** Off (handled by Trainer Bridge with D500 V2 physics)
- Click **Reset H/W Save Data** if MyWhoosh previously paired your trainer directly over Bluetooth.

On the MyWhoosh Device Connection screen:
- Connect **Trainer Bridge** as Smart Trainer / Controllable, Power, and Cadence.
- Click the **OpenBikeControl** icon (top right) → **Yes**.

## Button Mapping (Zwift Click v2 Right + Left)

| Puck | Button | Ride Mode | Menu Mode (hold `Y` 0.8 s) |
|---|---|---|---|
| Right | `+` (tap / hold) | Gear Up (ERG: `+5%` / `+10 W`) | Select (`0x14`) |
| Right | `B` (hold 2.5 s) | Cycle `SIM → FLAT → ERG` *(tap: Gear Down if Left puck disconnected)* | Back (`0x15`) |
| Right | `Z` / `A` (hold) | Steer Left / Right (`0x18` / `0x19`) | Left (`0x12`) / Select (`0x14`) |
| Right | `Y` | Tap: Camera (`0x40`); Hold 0.8 s: Toggle Menu Mode | Exit Menu Mode |
| Left | `−` (tap / hold) | Gear Down (ERG: `-5%` / `-10 W`) | Back (`0x15`) |
| Left | `←` / `→` (hold) | Steer Left / Right (`0x18` / `0x19`) | Left / Right (`0x12` / `0x13`) |
| Left | `↑` / `↓` | Menu (`0x16`) / Back (`0x15`) | Up / Down (`0x10` / `0x11`) |

Config and logs live in `~/Library/Application Support/TrainerBridge/`.
