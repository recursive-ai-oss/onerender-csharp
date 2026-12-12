#!/bin/bash
# Boots a Pixel 6 emulator (API 35, Chrome from the Play image) and keeps it up for $1 seconds (default 1200).
set -u
. "$(dirname "$0")/env.sh"
AVDM=$(ls $ANDROID_HOME/cmdline-tools/*/bin/avdmanager | head -1)
echo no | $AVDM create avd -n phone -k "system-images;android-35;google_apis_playstore;x86_64" -d pixel_6 --force >"$W/avd.log" 2>&1 || { tail -5 "$W/avd.log"; exit 1; }
"$adbx" start-server
timeout "${1:-1200}" nice -n 19 $ANDROID_HOME/emulator/emulator -avd phone -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader_indirect -port $EMU_PORT -memory 3072 -no-metrics
"$adbx" -s "$SER" emu kill >/dev/null 2>&1; "$adbx" kill-server
