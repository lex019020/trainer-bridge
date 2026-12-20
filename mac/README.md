# Trainer Bridge for macOS

macOS menu-bar and HUD application (`src/TrainerBridge.Mac`, `net10.0-macos`) built on the shared `TrainerBridge.Core` engine via `IPlatform` (see [`docs/macos.md`](../docs/macos.md)).

## What Is Included (Milestone 1)

- Shared `TrainerBridge.Core` engine: virtual FTMS trainer over Direct Connect, OpenBikeControl, virtual gears (`TrainerSim` / `FLAT` / `ERG` / `SPRINT`), power smoothing, cadence selection, config validation, and state persistence.
- CoreBluetooth (`net10.0-macos`): FTMS trainer (`0x1826`), right & left Zwift Click v2 (`0x094A`: `0x0A` / `0x0B`), Cycling Power meter (`0x1818`), and CSC cadence sensor (`0x1816`), using CoreBluetooth UUIDs in `config.json`.
- Native in-process macOS Bonjour advertiser (`IMdnsAdvertiser` via `DNSServiceRegister` / `DNSServiceRegisterRecord`) for DirCon and OpenBikeControl — registrations are tied to the process socket so macOS cleans them up automatically even after a crash or Force Quit.
- Menu bar icon (`NSStatusItem`) and click-through always-on-top HUD panel drawing `engine.Overlay()`.

Not yet in Milestone 1 (planned next): ScreenCaptureKit (`IScreen`) and CGEvent (`IPointer`) for MyWhoosh menus and junction clicks, Vision OCR (`ITextReader`), and Zwift launcher (`IZwiftApp`).

## Prerequisites (Building Locally)

- macOS 13+ with Xcode installed (`xcode-select -p` pointing to `Xcode.app`)
- .NET 10 SDK with the macOS workload:
  ```bash
  dotnet workload install macos
  ```

## Build & Install Locally

```bash
# Fast native build -> mac/build/TrainerBridge.app
./mac/build.sh

# Build + install to /Applications/TrainerBridge.app and launch
./mac/install.sh

# Build Universal (osx-arm64 + osx-x64) DMG, ZIP, and SHA-256 -> artifacts/
./mac/release.sh
```

To sign with a local certificate or Apple Developer ID (avoids repeated Bluetooth prompts across rebuilds):
```bash
CODESIGN_IDENTITY="Your Certificate Name" ./mac/build.sh
```

## Releases

macOS releases use the separate `mac-v<version>` tag prefix with `--latest=false` (triggered manually via the `release (macOS)` workflow) so GitHub's `/releases/latest` stays on Windows releases for the Windows auto-updater.

## MyWhoosh Setup

In **MyWhoosh → Settings → Equipment**:
- **Direct Connect:** On
- **Virtual Shifting:** Off (handled by Trainer Bridge)
- **Important (macOS Bluetooth sharing):** Unlike Windows, macOS CoreBluetooth cannot open the trainer's FTMS service exclusively. If MyWhoosh (or another app such as BikeControl) previously paired your trainer directly over Bluetooth, unpair / reset hardware data so two apps do not control resistance at the same time.

On the MyWhoosh Device Connection screen:
- Connect **Trainer Bridge** as Smart Trainer / Controllable, Power, and Cadence.
- Click the **OpenBikeControl** icon → **Yes**.

On first launch without a configured `TrainerAddress`, Trainer Bridge automatically runs a 20-second Bluetooth scan and saves discovered CoreBluetooth UUIDs into `config.json` (accessible via **Open Config Folder** in the menu bar). You can re-run discovery anytime via **Scan for Devices…**.
