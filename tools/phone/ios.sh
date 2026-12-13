#!/bin/bash
# Safari in an iOS simulator showing the pages named in $@ (needs Xcode). The device is created here and deleted at the end; no existing
# device is booted. A page's script may POST its measurements to /log?n=<name>; the capture waits for that file, so the screenshot is of the
# loaded page, and the file lands in .cache/ios/<name>.json. Pages without a script wait WAIT seconds (default 9). SCHEMES="light dark" picks the appearances.
set -u
here="$(cd "$(dirname "$0")" && pwd)"; W="$here/.cache"; mkdir -p "$W/ios"
PORT=${HTTP_PORT:-18441}
rt=${RUNTIME:-$(xcrun simctl list runtimes -j | python3 -c 'import json,sys; r=[x for x in json.load(sys.stdin)["runtimes"] if x["platform"]=="iOS" and x["isAvailable"]]; print(r[-1]["identifier"])')}
dev=$(xcrun simctl create "capture-$$" "${DEVICE:-iPhone 17}" "$rt") || exit 1
echo "device $dev ($rt)"
( cd "$here" && exec python3 logserver.py $PORT "$W/ios" >"$W/http.log" 2>&1 ) & HP=$!
trap 'kill $HP 2>/dev/null; xcrun simctl shutdown "$dev" 2>/dev/null; xcrun simctl delete "$dev" && echo "deleted $dev"' EXIT
xcrun simctl boot "$dev" 2>&1 | head -2; xcrun simctl bootstatus "$dev" -b 2>&1 | tail -1
sleep 2
for mode in ${SCHEMES:-light dark}; do
  xcrun simctl ui "$dev" appearance $mode
  for p in "$@"; do
    n=$(echo "${p%.html}" | tr '?=' '--')
    rm -f "$W/ios/$n.json"
    xcrun simctl openurl "$dev" "http://127.0.0.1:$PORT/$p" || { sleep 5; xcrun simctl openurl "$dev" "http://127.0.0.1:$PORT/$p"; }
    for i in $(seq 1 ${WAIT:-9}); do [ -f "$W/ios/$n.json" ] && break; sleep 1; done
    sleep 3
    xcrun simctl io "$dev" screenshot "$W/ios/$n-$mode.png" 2>&1 | tail -1
  done
done
ls "$W/ios"
