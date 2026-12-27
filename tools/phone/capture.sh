#!/bin/bash
# Captures the page(s) named in $@ (e.g. controls.html controls-dark.html) from the emulator's Chrome into .cache/out/.
set -u
. "$(dirname "$0")/env.sh"
PORT=${HTTP_PORT:-18437}; DT=${DEVTOOLS_PORT:-19311}
mkdir -p "$W/out"
( cd "$(dirname "$0")" && exec python3 -m http.server $PORT --bind 127.0.0.1 >"$W/http.log" 2>&1 ) & HP=$!
trap 'kill $HP 2>/dev/null' EXIT
adb reverse tcp:$PORT tcp:$PORT
# Chrome's first-run page: "Use without an account", then whatever follow-up asks for a plain dismissal.
if adb shell dumpsys window | grep -q FirstRunActivity; then adb shell input tap 540 2093; sleep 5; fi
adb shell am start -n com.android.chrome/com.google.android.apps.chrome.Main -a android.intent.action.VIEW -d about:blank >/dev/null; sleep 4
if adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1 && adb shell cat /sdcard/ui.xml | grep -q 'No thanks'; then adb shell input tap 590 1748; sleep 2; fi
for p in "$@"; do
  adb shell am force-stop com.android.chrome; sleep 2
  adb shell am start -n com.android.chrome/com.google.android.apps.chrome.Main -a android.intent.action.VIEW -d "http://localhost:$PORT/$p" >/dev/null
  sleep 8
  adb shell dumpsys window | grep -m1 mCurrentFocus
  adb forward tcp:$DT localabstract:chrome_devtools_remote
  DEVTOOLS_PORT=$DT timeout 120 node "$(dirname "$0")/cdp.mjs" "http://localhost:$PORT/$p" "$W/out/${p%.html}${TAG:-}" "${FOCUS:-}" || echo "capture of $p failed"
done
