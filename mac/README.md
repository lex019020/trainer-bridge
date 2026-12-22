# Trainer Bridge for macOS

macOS menu-bar and HUD application (`src/TrainerBridge.Mac`, `net10.0-macos`) built on the shared `TrainerBridge.Core` engine via `IPlatform` (see [`docs/macos.md`](../docs/macos.md)). Ported by [Konstantin Ždanović](https://github.com/zdanovic) (#36).

## Install a Release

Download `TrainerBridge-<version>-macos-universal.dmg` from the latest
[`mac-v…` release](https://github.com/lex019020/trainer-bridge/releases?q=mac-v&expanded=true) (macOS 13+, Apple
Silicon or Intel) and drag `TrainerBridge.app` into Applications. The app is signed ad hoc, not with a Developer ID,
and is not notarized, so macOS refuses to open it the first time: try to open it once, then System Settings → Privacy
& Security → **Open Anyway**, or run `xattr -cr /Applications/TrainerBridge.app`. Allow Bluetooth and Local Network
when asked. The release notes list what works on the Mac so far.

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

A `Developer ID Application: …` identity is signed with the hardened runtime (needed for notarization) and
[`mac/TrainerBridge.entitlements`](TrainerBridge.entitlements): `com.apple.security.cs.allow-jit`, which the .NET JIT
needs under the hardened runtime. Other identities are signed without the hardened runtime: only Developer ID is notarized,
and ad-hoc or self-signed signatures have no Team ID, so library validation would refuse the app's own dylibs.
`HARDENED_RUNTIME=1` or `0` overrides this, for example for an identity given as a SHA-1 hash.
`./mac/launch-check.sh mac/build/TrainerBridge.app` starts a built app for 15 s and fails if it dies or never logs its
start; CI runs it on every build. GitHub's macOS runners have SIP off and do not enforce the hardened runtime, so check
that part on a Mac with SIP on: with `--hardened mac/TrainerBridge.entitlements` the app should keep running, and with
`--hardened` and an empty entitlements file (no `allow-jit`) it is expected to die.

## Releases

macOS releases use the separate `mac-v<version>` tag prefix with `--latest=false` (triggered manually via the `release (macOS)` workflow) so GitHub's `/releases/latest` stays on Windows releases for the Windows auto-updater. The version comes from [`mac/VERSION`](VERSION) (or the workflow's input), and the release text from `docs/releases/mac-v<version>.md` when that file exists, followed by GitHub's list of merged pull requests. Raise `mac/VERSION` and add that file in a pull request, merge it, then run the workflow on `main`.

## MyWhoosh Setup

In **MyWhoosh → Settings → Equipment**:
- **Direct Connect:** On
- **Virtual Shifting:** Off (handled by Trainer Bridge)
- **Important (macOS Bluetooth sharing):** Unlike Windows, macOS CoreBluetooth cannot open the trainer's FTMS service exclusively. If MyWhoosh (or another app such as BikeControl) previously paired your trainer directly over Bluetooth, unpair / reset hardware data so two apps do not control resistance at the same time.

On the MyWhoosh Device Connection screen:
- Connect **Trainer Bridge** as Smart Trainer / Controllable, Power, and Cadence.
- Click the **OpenBikeControl** icon → **Yes**.

On first launch without a configured `TrainerAddress`, Trainer Bridge automatically runs a 20-second Bluetooth scan and saves discovered CoreBluetooth UUIDs into `config.json` (accessible via **Open Config Folder** in the menu bar). You can re-run discovery anytime via **Scan for Devices…**.

## Left Click Unlock Helper

With `ClickUnlockBy: Helper` (the default), place your executable `click-unlock-helper` (after `chmod +x` and clearing quarantine with `xattr -d com.apple.quarantine`) in Trainer Bridge's config folder (**Open Config Folder**, `~/Library/Application Support/TrainerBridge/`) — recommended because it survives app updates without modifying the signed `.app` bundle — or next to `TrainerBridge.app`. You can also set an explicit path via `ClickUnlockHelper` in `config.json`.
