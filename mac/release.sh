#!/bin/bash
set -euo pipefail

# Build Universal TrainerBridge.app and package into DMG + ZIP in artifacts/
# Usage: ./mac/release.sh

ROOT="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$ROOT/.." && pwd)"

if [ -z "${VERSION:-}" ]; then
    VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$REPO/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
    VERSION="${VERSION:-0.5.0}"
fi
export VERSION

"$ROOT/build.sh" --universal

STAGE_APP="/tmp/TrainerBridgeBuild/TrainerBridge.app"
DMG_SRC="/tmp/TrainerBridgeBuild/dmg-root"
ART="$REPO/artifacts"
BASE="TrainerBridge-${VERSION}-macos-universal"
ZIP_OUT="$ART/${BASE}.zip"
DMG_OUT="$ART/${BASE}.dmg"
SHA_OUT="$ART/${BASE}.sha256"

mkdir -p "$ART"
rm -f "$ZIP_OUT" "$DMG_OUT" "$SHA_OUT"

echo "Creating ZIP: $ZIP_OUT"
ditto -c -k --sequesterRsrc --keepParent "$STAGE_APP" "$ZIP_OUT"

echo "Creating DMG: $DMG_OUT"
rm -rf "$DMG_SRC"
mkdir -p "$DMG_SRC"
ditto --norsrc "$STAGE_APP" "$DMG_SRC/TrainerBridge.app"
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
