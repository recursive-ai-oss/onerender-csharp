# Shared environment for the emulator scripts: a private AVD home, adb key and adb server so nothing outside the workspace is touched.
R="$PWD"; W="$R/.cache"; mkdir -p "$W/emu/avd" "$W/emu/user" "$W/emu/home"
unset DBUS_SESSION_BUS_ADDRESS DISPLAY WAYLAND_DISPLAY XDG_RUNTIME_DIR
: "${ANDROID_HOME:?set ANDROID_HOME to an Android SDK with the API 35 Google Play x86_64 system image}"
export ANDROID_SDK_ROOT=$ANDROID_HOME
export ANDROID_AVD_HOME=$W/emu/avd ANDROID_USER_HOME=$W/emu/user ANDROID_EMULATOR_HOME=$W/emu/user
export ANDROID_ADB_SERVER_PORT=${ANDROID_ADB_SERVER_PORT:-5147}
adbx=$ANDROID_HOME/platform-tools/adb
if [ ! -f "$ANDROID_USER_HOME/adbkey" ]; then "$adbx" keygen "$ANDROID_USER_HOME/adbkey" >/dev/null 2>&1; fi
mkdir -p "$W/emu/home/.android"; cp "$ANDROID_USER_HOME/adbkey" "$ANDROID_USER_HOME/adbkey.pub" "$W/emu/home/.android/"
export ADB_VENDOR_KEYS=$ANDROID_USER_HOME/adbkey HOME=$W/emu/home
EMU_PORT=${EMU_PORT:-5654}; SER=emulator-$EMU_PORT
adb() { "$adbx" -s "$SER" "$@"; }
