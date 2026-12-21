#!/bin/bash
set -euo pipefail

# Build TrainerBridge.app for macOS from src/TrainerBridge.Mac (TrainerBridge.Core + net10.0-macos).
# Usage:
#   ./mac/build.sh                # native architecture (osx-arm64 or osx-x64)
#   ./mac/build.sh --universal    # universal app bundle (osx-arm64 + osx-x64)
# Optional env vars:
#   CODESIGN_IDENTITY="-"         # ad-hoc (default) or Developer ID / local cert name
#   VERSION="0.1.0"               # overrides mac/VERSION

ROOT="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$ROOT/.." && pwd)"
PROJ="$REPO/src/TrainerBridge.Mac/TrainerBridge.Mac.csproj"
OUT="$ROOT/build/TrainerBridge.app"
UNIVERSAL=false

for arg in "$@"; do
    case "$arg" in
        --universal) UNIVERSAL=true ;;
        *) echo "Unknown option: $arg" >&2; exit 2 ;;
    esac
done

if [ -z "${VERSION:-}" ]; then
    if [ -f "$ROOT/VERSION" ]; then
        VERSION="$(tr -d '[:space:]' < "$ROOT/VERSION")"
    fi
    VERSION="${VERSION:-0.1.0}"
fi

if [ "$UNIVERSAL" = true ]; then
    echo "Publishing TrainerBridge.Mac $VERSION (Universal: osx-arm64 + osx-x64)..."
    # Microsoft.macOS SDK automatically sets RuntimeIdentifiers=osx-x64;osx-arm64 in Release when no -r is passed.
    dotnet publish "$PROJ" -c Release \
        -p:Version="$VERSION" \
        -p:EnableCodeSigning=false
    SEARCH_DIR="$REPO/src/TrainerBridge.Mac/bin/Release/net10.0-macos"
else
    ARCH="$(uname -m)"
    RID="osx-arm64"
    if [ "$ARCH" = "x86_64" ]; then RID="osx-x64"; fi
    echo "Publishing TrainerBridge.Mac $VERSION ($RID)..."
    dotnet publish "$PROJ" -c Release -r "$RID" \
        -p:Version="$VERSION" \
        -p:EnableCodeSigning=false
    SEARCH_DIR="$REPO/src/TrainerBridge.Mac/bin/Release/net10.0-macos/$RID"
fi

# .NET 10 macOS SDK names the bundle after ApplicationTitle ("Trainer Bridge.app"),
# while older SDKs used AssemblyName ("TrainerBridge.Mac.app"). Check publish/ and root.
BUILT=""
for candidate in \
    "$SEARCH_DIR/Trainer Bridge.app" \
    "$SEARCH_DIR/publish/Trainer Bridge.app" \
    "$SEARCH_DIR/TrainerBridge.Mac.app" \
    "$SEARCH_DIR/publish/TrainerBridge.Mac.app"; do
    if [ -d "$candidate" ]; then
        BUILT="$candidate"
        break
    fi
done

if [ -z "$BUILT" ]; then
    echo "Expected app bundle not found under: $SEARCH_DIR" >&2
    find "$SEARCH_DIR" -maxdepth 3 -name "*.app" 2>/dev/null || true
    exit 1
fi

echo "Found built bundle: $BUILT"

rm -rf "$OUT"
mkdir -p "$(dirname "$OUT")"
ditto --norsrc "$BUILT" "$OUT"
xattr -cr "$OUT"

SIGN_ID="${CODESIGN_IDENTITY:--}"
# Apple's `codesign --deep` does not recurse into Contents/MonoBundle/*.dylib, and lipo invalidates
# original arm64 dylib signatures on Apple Silicon (causing immediate SIGKILL on launch).
# Sign every native library inside Contents/ explicitly before signing the outer .app bundle.
if [ "$SIGN_ID" = "-" ]; then
    find "$OUT/Contents" -type f \( -name "*.dylib" -o -name "*.so" \) -exec codesign --force --timestamp=none --sign - {} \;
    codesign --force --timestamp=none --sign - "$OUT"
else
    find "$OUT/Contents" -type f \( -name "*.dylib" -o -name "*.so" \) -exec codesign --force --options runtime --timestamp --sign "$SIGN_ID" {} \;
    codesign --force --options runtime --timestamp --sign "$SIGN_ID" "$OUT"
fi

codesign -v --strict "$OUT"
find "$OUT/Contents" -type f \( -name "*.dylib" -o -name "*.so" \) -exec codesign -v {} \;

EXEC_NAME="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$OUT/Contents/Info.plist")"
EXEC_PATH="$OUT/Contents/MacOS/$EXEC_NAME"
echo "Built: $OUT (version $VERSION)"
lipo -info "$EXEC_PATH"
if [ "$UNIVERSAL" = true ]; then
    lipo -info "$EXEC_PATH" | grep -q "arm64"
    lipo -info "$EXEC_PATH" | grep -q "x86_64"
fi
