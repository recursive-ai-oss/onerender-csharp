#!/usr/bin/env bash
# Scroll metrics of hand-written pages, the engine and Chrome (a black box, pinned build) side by side: metrics.sh <pages-dir> [WxH]
# Prints a line per element with an id (and the root) where the two differ, and "same" for pages that match.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
. "$here/../geomdiff/scripts/env.sh"
src="$(cd "${1:?pages dir}" && pwd)"; vp="${2:-400x300}"
chrome=$("$GEOMDIFF_SCRIPTS/fetch-chrome.sh" | tail -1)
feed=();[ -d "$GEOMDIFF_REPO/tools/localfeed" ] && feed=("-p:RestoreAdditionalProjectSources=$GEOMDIFF_REPO/tools/localfeed")
dotnet build "$here/OneRender.Shot.csproj" -v quiet -clp:NoSummary "${feed[@]}" | tail -5
dll=$(find "$ONERENDER_ARTIFACTS" -path '*bin/OneRender.Shot*' -name OneRender.Shot.dll | head -1)
expr='(()=>{const m=e=>({sw:e.scrollWidth,cw:e.clientWidth,sh:e.scrollHeight,ch:e.clientHeight,sl:Math.round(e.scrollLeft),st:Math.round(e.scrollTop)});const r=e=>{e.scrollTo(-99999,-99999);const a=[Math.round(e.scrollLeft),Math.round(e.scrollTop)];e.scrollTo(99999,99999);const b=[Math.round(e.scrollLeft),Math.round(e.scrollTop)];e.scrollTo(0,0);return {minL:a[0],minT:a[1],maxL:b[0],maxT:b[1]}};const m2=e=>({...m(e),...r(e)});const o={html:m2(document.documentElement)};for(const e of document.querySelectorAll("[id]"))o[e.id]=m2(e);return o})()'
for p in "$src"/*.html; do
  n=$(basename "$p" .html)
  ours=$(timeout 60 dotnet "$dll" metrics "$vp" "$p" || echo "{}")
  theirs=$(timeout 60 python3 "$here/../browserprobe/chrome-eval.py" "$chrome" "$p" "$expr" --size "$vp")
  echo "== $n"
  python3 - "$ours" "$theirs" <<'PY'
import json, sys
a, b = json.loads(sys.argv[1]), json.loads(sys.argv[2])
bad = 0
for k in b:
    if a.get(k) != b[k]:
        bad += 1
        print(f"  {k}: ours {a.get(k)}  chrome {b[k]}")
print("  same" if not bad else f"  {bad} differ")
PY
done
