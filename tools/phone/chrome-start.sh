#!/bin/bash
# Serves this directory on a free port, points the emulator's Chrome at the named page and takes a screen shot of what it shows.
set -u
. "$(dirname "$0")/env.sh"
PAGE=${1:-controls.html}; PORT=${HTTP_PORT:-18437}
mkdir -p "$W/out"
( cd "$(dirname "$0")" && exec python3 -m http.server $PORT --bind 127.0.0.1 >"$W/http.log" 2>&1 ) & HP=$!
trap 'kill $HP 2>/dev/null' EXIT
adb reverse tcp:$PORT tcp:$PORT
adb shell am force-stop com.android.chrome
adb shell am start -n com.android.chrome/com.google.android.apps.chrome.Main -a android.intent.action.VIEW -d "http://localhost:$PORT/$PAGE" >/dev/null
sleep "${WAIT:-15}"
adb exec-out screencap -p > "$W/out/start.png"
adb shell dumpsys window | grep -m3 -i 'mCurrentFocus'
ls -l "$W/out"
