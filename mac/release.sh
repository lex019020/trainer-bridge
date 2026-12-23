#!/bin/bash
set -euo pipefail

# Build Universal TrainerBridge.app and package into DMG + ZIP + SHA-256 in artifacts/.
# Usage: ./mac/release.sh

ROOT="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$ROOT/.." && pwd)"

if [ -z "${VERSION:-}" ]; then
    if [ -f "$ROOT/VERSION" ]; then
        VERSION="$(tr -d '[:space:]' < "$ROOT/VERSION")"
    fi
    VERSION="${VERSION:-0.1.0}"
fi
export VERSION

"$ROOT/build.sh" --universal

APP_SRC="$ROOT/build/TrainerBridge.app"
DMG_SRC="/tmp/TrainerBridgeBuild/dmg-root"
ART="$REPO/artifacts"
BASE="TrainerBridge-${VERSION}-macos-universal"
ZIP_OUT="$ART/${BASE}.zip"
DMG_OUT="$ART/${BASE}.dmg"
SHA_OUT="$ART/${BASE}.sha256"

mkdir -p "$ART"
rm -f "$ZIP_OUT" "$DMG_OUT" "$SHA_OUT"

echo "Creating ZIP: $ZIP_OUT"
ditto -c -k --sequesterRsrc --keepParent "$APP_SRC" "$ZIP_OUT"

echo "Creating DMG: $DMG_OUT"
rm -rf "$DMG_SRC"
mkdir -p "$DMG_SRC"
ditto --norsrc "$APP_SRC" "$DMG_SRC/TrainerBridge.app"
ln -s /Applications "$DMG_SRC/Applications"

cat > "$DMG_SRC/Install-README.txt" <<EOF
Trainer Bridge $VERSION for macOS (Universal: Apple Silicon + Intel)

1. Drag "TrainerBridge.app" into the "Applications" folder.
2. If macOS says the app cannot be verified on first launch (unsigned open-source build), run in Terminal:
       xattr -cr /Applications/TrainerBridge.app
   Then open TrainerBridge from Applications.
3. Grant Bluetooth and Local Network permissions when prompted.
4. In MyWhoosh -> Settings -> Equipment:
   - Direct Connect: On
   - Virtual Shifting: Off
   - Connect "Trainer Bridge" as Smart Trainer / Power / Cadence
   - Click the OpenBikeControl icon -> Yes
EOF

TMP_DMG="/tmp/TrainerBridgeBuild/${BASE}.dmg"
mkdir -p "$(dirname "$TMP_DMG")"
rm -f "$TMP_DMG"
hdiutil create \
    -volname "Trainer Bridge $VERSION" \
    -srcfolder "$DMG_SRC" \
    -ov \
    -format UDZO \
    -imagekey zlib-level=9 \
    "$TMP_DMG" >/dev/null
mv "$TMP_DMG" "$DMG_OUT"
rm -rf "$DMG_SRC"

(cd "$ART" && shasum -a 256 "${BASE}.dmg" "${BASE}.zip" > "${BASE}.sha256")

echo "Release artifacts ready:"
ls -lh "$DMG_OUT" "$ZIP_OUT" "$SHA_OUT"
cat "$SHA_OUT"
