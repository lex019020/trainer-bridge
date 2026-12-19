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
    dotnet publish "$PROJ" -c Release \
        -p:Version="$VERSION" \
        -p:RuntimeIdentifiers="osx-arm64;osx-x64" \
        -p:EnableCodeSigning=false
    BUILT="$REPO/src/TrainerBridge.Mac/bin/Release/net10.0-macos/TrainerBridge.Mac.app"
else
    ARCH="$(uname -m)"
    RID="osx-arm64"
    if [ "$ARCH" = "x86_64" ]; then RID="osx-x64"; fi
    echo "Publishing TrainerBridge.Mac $VERSION ($RID)..."
    dotnet publish "$PROJ" -c Release -r "$RID" \
        -p:Version="$VERSION" \
        -p:EnableCodeSigning=false
    BUILT="$REPO/src/TrainerBridge.Mac/bin/Release/net10.0-macos/$RID/TrainerBridge.Mac.app"
fi

if [ ! -d "$BUILT" ]; then
    echo "Expected app bundle not found at: $BUILT" >&2
    exit 1
fi

rm -rf "$OUT"
mkdir -p "$(dirname "$OUT")"
ditto --norsrc "$BUILT" "$OUT"
xattr -cr "$OUT"

SIGN_ID="${CODESIGN_IDENTITY:--}"
if [ "$SIGN_ID" = "-" ]; then
    codesign --force --deep --sign - "$OUT"
else
    codesign --force --deep --options runtime --timestamp --sign "$SIGN_ID" "$OUT"
fi

echo "Built: $OUT (version $VERSION)"
