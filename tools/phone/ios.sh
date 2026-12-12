#!/bin/bash
# Safari in an iOS simulator showing the pages named in $@ (needs Xcode; reuses an existing iPhone device, which is left shut down at the end).
set -u
here="$(cd "$(dirname "$0")" && pwd)"; W="$here/.cache"; mkdir -p "$W/ios"
PORT=${HTTP_PORT:-18441}
dev=$(xcrun simctl list devices available | grep -E 'iPhone' | head -1 | sed -E 's/.*\(([0-9A-F-]{36})\).*/\1/')
echo "device $dev"; xcrun simctl list devices | grep "$dev"
xcrun simctl boot "$dev" 2>&1 | head -2; xcrun simctl bootstatus "$dev" -b 2>&1 | tail -1
( cd "$here" && exec python3 -m http.server $PORT --bind 127.0.0.1 >"$W/http.log" 2>&1 ) & HP=$!
trap 'kill $HP 2>/dev/null; xcrun simctl shutdown "$dev" 2>/dev/null' EXIT
for mode in light dark; do
  xcrun simctl ui "$dev" appearance $mode
  for p in "$@"; do
    xcrun simctl openurl "$dev" "http://127.0.0.1:$PORT/$p"; sleep 8
    xcrun simctl io "$dev" screenshot "$W/ios/${p%.html}-$mode.png" 2>&1 | tail -1
  done
done
ls -l "$W/ios"
