#!/usr/bin/env bash
# Chrome (a black box, pinned build) and the engine side by side for hand-written pages: run.sh <pages-dir> <out-dir> [WxH]
# Writes <out-dir>/chrome/<page>.png and <out-dir>/ours/<page>.png. Runs on a machine with the SDK; fonts are the bundled ones for both.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
. "$here/../geomdiff/scripts/env.sh"
src="$(cd "${1:?pages dir}" && pwd)"; out="${2:?out dir}"; vp="${3:-640x340}"
mkdir -p "$out/chrome" "$out/ours"; out="$(cd "$out" && pwd)"
chrome=$("$GEOMDIFF_SCRIPTS/fetch-chrome.sh" | tail -1)
conf=$("$GEOMDIFF_SCRIPTS/fontconfig.sh" "$GEOMDIFF_REPO/src/OneRender.Fonts/fonts" "$ONERENDER_HOME/cache/fonts-shot.conf")
dotnet build "$here/OneRender.Shot.csproj" -v quiet -clp:NoSummary
dll=$(find "$ONERENDER_ARTIFACTS" -path '*bin/OneRender.Shot*' -name OneRender.Shot.dll | head -1)
pages=$(ls "$src"/*.html)
dotnet "$dll" "$out/ours" "$vp" $pages
shoot() { env -u DBUS_SESSION_BUS_ADDRESS -u TMPDIR FONTCONFIG_FILE="$conf" "$chrome" --headless=new --no-sandbox --disable-gpu --hide-scrollbars --font-render-hinting=none --disable-lcd-text \
    --force-color-profile=srgb --user-data-dir="$(mktemp -d /tmp/shot.XXXXXX)" --window-size="${vp/x/,}" --screenshot="$out/chrome/$1.png" "file://$2" > /dev/null 2>&1; }
for p in $pages; do
  n=$(basename "$p" .html)
  shoot "$n" "$p" 2>/dev/null || echo "chrome failed on $n"
done
