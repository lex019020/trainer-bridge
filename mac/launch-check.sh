#!/bin/bash
set -euo pipefail

# Starts a built TrainerBridge.app for a few seconds and fails if it dies or never logs its start: catches a bundle
# macOS kills at launch (a broken signature) and a .NET runtime that cannot start (the JIT under the hardened runtime).
# Usage:
#   ./mac/launch-check.sh mac/build/TrainerBridge.app
#   ./mac/launch-check.sh mac/build/TrainerBridge.app --hardened mac/TrainerBridge.entitlements
# --hardened re-signs a copy ad-hoc with the hardened runtime and these entitlements, as a Developer ID build would be.
# An ad-hoc signature has no Team ID, so library validation would refuse the app's own dylibs: the copy also gets
# com.apple.security.cs.disable-library-validation (a Developer ID build passes it by its Team ID instead).
# --hardened means something only on a Mac with SIP on: GitHub's macOS runners have SIP off and give MAP_JIT to a
# hardened process even without com.apple.security.cs.allow-jit (checked 2026-12-21), so CI runs only the plain check.

APP="${1:?usage: launch-check.sh <TrainerBridge.app> [--hardened <entitlements.plist>] [--seconds N]}"
shift
ENTITLEMENTS=""
SECONDS_ALIVE=15
while [ $# -gt 0 ]; do
    case "$1" in
        --hardened) ENTITLEMENTS="${2:?--hardened needs an entitlements file}"; shift 2 ;;
        --seconds) SECONDS_ALIVE="${2:?--seconds needs a number}"; shift 2 ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
done

WORK="$(mktemp -d)"
APP_BIN="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$APP/Contents/Info.plist")"
MATCH_PATTERN="$(basename "$WORK")/TrainerBridge.app/Contents/MacOS/$APP_BIN"
cleanup() {
    pkill -f "$MATCH_PATTERN" 2>/dev/null || true
    rm -rf "$WORK"
}
trap cleanup EXIT
COPY="$WORK/TrainerBridge.app"
ditto "$APP" "$COPY"

if [ -n "$ENTITLEMENTS" ]; then
    cp "$ENTITLEMENTS" "$WORK/check.entitlements"
    /usr/libexec/PlistBuddy -c "Add :com.apple.security.cs.disable-library-validation bool true" "$WORK/check.entitlements"
    codesign --force --options runtime --timestamp=none --entitlements "$WORK/check.entitlements" --sign - "$COPY"
    echo "launch check: hardened runtime, entitlements:"
    codesign -d --entitlements - "$COPY" 2>/dev/null | grep -o "com\.apple\.security\.[a-z.-]*" | sed 's/^/  /' || true
else
    echo "launch check: as built"
fi
codesign -d -v "$COPY" 2>&1 | grep -E "flags=|Runtime Version" | sed 's/^/  /' || true

# The app logs "TrainerBridge Mac starting" to TrainerBridge/logs/bridge-<day>.log once .NET runs its start.
count_starts() {
    local n=0 f
    for f in "$HOME/Library/Application Support/TrainerBridge/logs"/bridge-*.log "$HOME/.config/TrainerBridge/logs"/bridge-*.log; do
        if [ -f "$f" ]; then n=$((n + $(grep -c "TrainerBridge Mac starting" "$f" || true))); fi
    done
    echo "$n"
}
STARTS_BEFORE="$(count_starts)"

MARK="$WORK/started"
touch "$MARK"
# Launch via LaunchServices (`open`) so macOS TCC uses TrainerBridge.app's own Info.plist
# (NSBluetoothAlwaysUsageDescription) rather than blaming the parent terminal app.
open -n -g -W -F -o "$WORK/out.log" --stderr "$WORK/err.log" "$COPY" > "$WORK/open.log" 2>&1 &
PID=$!

alive=true
for _ in $(seq "$SECONDS_ALIVE"); do
    sleep 1
    if ! kill -0 "$PID" 2>/dev/null; then alive=false; break; fi
done

if [ "$alive" = true ]; then
    pkill -f "$MATCH_PATTERN" 2>/dev/null || true
    kill "$PID" 2>/dev/null || true
    wait "$PID" 2>/dev/null || true
    # Alive is not enough: its log must show that .NET ran the app's start this time.
    if [ "$(count_starts)" -le "$STARTS_BEFORE" ]; then
        echo "launch check: still running after $SECONDS_ALIVE s, but its log never showed the start" >&2
        tail -n 40 "$WORK/open.log" "$WORK/out.log" "$WORK/err.log" >&2 || true
        exit 1
    fi
    echo "launch check: still running after $SECONDS_ALIVE s and started: OK"
    exit 0
fi

status=0
wait "$PID" || status=$?
if [ "$status" -ne 0 ]; then
    echo "launch check: the app failed to launch or died (open exit status $status)" >&2
else
    echo "launch check: the app exited early" >&2
fi
sleep 1
echo "--- stdout/stderr" >&2
tail -n 40 "$WORK/open.log" "$WORK/out.log" "$WORK/err.log" >&2 || true
find "$HOME/.config" "$HOME/Library/Application Support" -path "*TrainerBridge*" -name "*.log" -newer "$MARK" -print0 2>/dev/null |
    while IFS= read -r -d '' log; do
        echo "--- $log" >&2
        tail -n 20 "$log" >&2
    done || true
find "$HOME/Library/Logs/DiagnosticReports" -name "TrainerBridge*" -newer "$MARK" -print0 2>/dev/null |
    while IFS= read -r -d '' report; do
        echo "--- $report" >&2
        head -c 3000 "$report" >&2
        echo >&2
    done || true
exit 1
