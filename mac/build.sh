#!/bin/bash
set -euo pipefail

# Build TrainerBridge.app for macOS.
# Usage:
#   ./mac/build.sh                # native architecture (fast dev build)
#   ./mac/build.sh --universal    # universal binary (arm64 + x86_64)
# Optional env vars:
#   CODESIGN_IDENTITY="-"         # ad-hoc (default) or Developer ID / local cert name
#   VERSION="0.5.0"               # overrides Directory.Build.props <Version>

ROOT="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$ROOT/.." && pwd)"
SRC="$ROOT/TrainerBridgeMac/Sources"
RES="$ROOT/TrainerBridgeMac/Resources"
STAGE="/tmp/TrainerBridgeBuild/TrainerBridge.app"
OUT="$ROOT/build/TrainerBridge.app"
BIN="$STAGE/Contents/MacOS/TrainerBridgeMac"
UNIVERSAL=false

for arg in "$@"; do
    case "$arg" in
        --universal) UNIVERSAL=true ;;
        *) echo "Unknown option: $arg" >&2; exit 2 ;;
    esac
done

# Read version from Directory.Build.props unless overridden
if [ -z "${VERSION:-}" ]; then
    VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$REPO/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
    VERSION="${VERSION:-0.5.0}"
fi

SOURCES=(
    "$SRC/Core/Ftms.swift"
    "$SRC/Core/ZwiftClick.swift"
    "$SRC/Core/Gears.swift"
    "$SRC/Core/Config.swift"
    "$SRC/Net/MdnsAdvertiser.swift"
    "$SRC/Net/DirConServer.swift"
    "$SRC/Net/ObcServer.swift"
    "$SRC/Ble/BleManager.swift"
    "$SRC/Engine/BridgeEngine.swift"
    "$SRC/Ui/OverlayPanel.swift"
    "$SRC/Ui/AppDelegate.swift"
    "$SRC/main.swift"
)

FRAMEWORKS=(
    -framework Foundation
    -framework CoreBluetooth
    -framework Network
    -framework AppKit
    -framework SwiftUI
)

rm -rf "$STAGE"
mkdir -p "$STAGE/Contents/MacOS" "$STAGE/Contents/Resources"
cp -X "$ROOT/TrainerBridgeMac/Info.plist" "$STAGE/Contents/Info.plist"
if [ -f "$RES/AppIcon.icns" ]; then
    cp -X "$RES/AppIcon.icns" "$STAGE/Contents/Resources/AppIcon.icns"
fi

/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$STAGE/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $VERSION" "$STAGE/Contents/Info.plist"

if [ "$UNIVERSAL" = true ]; then
    echo "Compiling TrainerBridgeMac $VERSION (Universal: arm64 + x86_64)..."
    mkdir -p /tmp/TrainerBridgeBuild/arch
    swiftc -O -target arm64-apple-macos13.0 \
        -module-cache-path /tmp/swift-module-cache \
        "${FRAMEWORKS[@]}" "${SOURCES[@]}" \
        -o /tmp/TrainerBridgeBuild/arch/TrainerBridgeMac-arm64
    swiftc -O -target x86_64-apple-macos13.0 \
        -module-cache-path /tmp/swift-module-cache \
        "${FRAMEWORKS[@]}" "${SOURCES[@]}" \
        -o /tmp/TrainerBridgeBuild/arch/TrainerBridgeMac-x86_64
    lipo -create \
        /tmp/TrainerBridgeBuild/arch/TrainerBridgeMac-arm64 \
        /tmp/TrainerBridgeBuild/arch/TrainerBridgeMac-x86_64 \
        -output "$BIN"
    rm -rf /tmp/TrainerBridgeBuild/arch
else
    ARCH="$(uname -m)"
    echo "Compiling TrainerBridgeMac $VERSION ($ARCH)..."
    swiftc -O -target "${ARCH}-apple-macos13.0" \
        -module-cache-path /tmp/swift-module-cache \
        "${FRAMEWORKS[@]}" "${SOURCES[@]}" \
        -o "$BIN"
fi

xattr -cr "$STAGE"

SIGN_ID="${CODESIGN_IDENTITY:--}"
if [ "$SIGN_ID" = "-" ]; then
    codesign --force --deep --sign - "$STAGE"
else
    codesign --force --deep --options runtime --timestamp --sign "$SIGN_ID" "$STAGE"
fi

rm -rf "$OUT"
mkdir -p "$(dirname "$OUT")"
ditto --norsrc "$STAGE" "$OUT"
echo "Built: $OUT (version $VERSION)"
