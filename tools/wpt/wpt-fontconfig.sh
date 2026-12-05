#!/usr/bin/env bash
# Writes the fontconfig file Chrome runs the WPT reftests under: the package fonts (what the engine registers by default)
# plus the fonts web-platform-tests expects to be installed by name, Ahem (<wpt>/fonts/Ahem.ttf). The same files the engine
# sees through WptSystemFonts, so both renderers resolve every family from identical bytes.
# Usage: wpt-fontconfig.sh <wpt checkout> <out.conf>        prints the out.conf path
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
wpt="$(cd "${1:?wpt checkout}" && pwd)"
out="$(mkdir -p "$(dirname "${2:?output file}")" && cd "$(dirname "$2")" && pwd)/$(basename "$2")"
stage="$out.fonts"
rm -rf "$stage"; mkdir -p "$stage"
find "$here/../../src/OneRender.Fonts/fonts" -type f \( -name '*.ttf' -o -name '*.otf' \) -exec cp {} "$stage"/ \;
find "$here/../../src/OneRender.Fonts.Cjk/fonts" -type f -name "*.ttc" -exec cp {} "$stage"/ \;
cp "$wpt/fonts/Ahem.ttf" "$stage/Ahem.ttf"
"$here/../geomdiff/scripts/fontconfig.sh" "$stage" "$out" "$out.cache"
