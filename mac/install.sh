#!/bin/bash
set -euo pipefail

# Build (if needed) and install TrainerBridge.app into /Applications, then launch it.
ROOT="$(cd "$(dirname "$0")" && pwd)"
APP_SRC="/tmp/TrainerBridgeBuild/TrainerBridge.app"
APP_DST="/Applications/TrainerBridge.app"

if [ ! -d "$APP_SRC" ]; then
    "$ROOT/build.sh"
fi

echo "Stopping running TrainerBridgeMac (if any)..."
pkill -TERM TrainerBridgeMac 2>/dev/null || true
sleep 1

echo "Installing to $APP_DST..."
rm -rf "$APP_DST"
ditto --norsrc "$APP_SRC" "$APP_DST"
xattr -cr "$APP_DST"

echo "Launching $APP_DST..."
open -a "$APP_DST"
echo "Installed and launched!"
