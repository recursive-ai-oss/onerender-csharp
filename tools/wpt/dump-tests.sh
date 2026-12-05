#!/usr/bin/env bash
# Renders the WPT-relative test paths listed in $LIST through the engine and through Chrome, saving every image (OUT, default ~/onerender/dump-tests)
# so tools/wpt/contact-sheet.py can lay a test, its reference and both renderers side by side. Run on a worker.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; cd "$here/../../.."
home="${ONERENDER_HOME:-$HOME/onerender}"; export ONERENDER_CACHE="$home/cache"
export DOTNET_ROOT="$HOME/dotnet10" PATH="$HOME/dotnet10:$PATH" ONERENDER_ARTIFACTS="$home/artifacts-wpt" TMPDIR="$home/tmp" DOTNET_CLI_HOME="$home/cli-home" NUGET_PACKAGES="$home/nuget" MSBUILDDISABLENODEREUSE=1
mkdir -p "$TMPDIR"
commit=$(tr -d '[:space:]' < tools/wpt/WPT_COMMIT)
wpt="$ONERENDER_CACHE/wpt/$commit"
R="$ONERENDER_ARTIFACTS/bin/OneRender.WptRunner/release/OneRender.WptRunner.dll"
list="${LIST:?LIST=file of WPT-relative test paths}"; out="${OUT:-$home/dump-tests}"
rm -rf "$out"; mkdir -p "$out"
chrome="$(tools/wpt/fetch-chrome.sh)"; conf="$(tools/wpt/wpt-fontconfig.sh "$wpt" "$home/cache/wpt-fonts.conf")"
dotnet "$R" run --wpt "$wpt" --renderer onerender --tests-file "$list" --dump "$out/onerender" --timeout 90 --parallel 8 > "$out/onerender.txt" || true
dotnet "$R" run --wpt "$wpt" --renderer chrome --chrome "$chrome" --fontconfig "$conf" --tests-file "$list" --dump "$out/chrome" --timeout 90 --parallel 6 > "$out/chrome.txt" || true
wc -l "$out"/*.txt
