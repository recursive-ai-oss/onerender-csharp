#!/bin/bash
# Renders the pages named in $@ with the engine at the phone's size (412 x 1164 CSS px, ratio 2.625) into .cache/ours/.
# PHONE=1 turns the phone theme on in the shot tool. Builds the shot tool against the pinned local feed.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../.." && pwd)"; W="$here/.cache"
mkdir -p "$W/ours" "$W/nuget" "$W/tmp" "$W/art"
export PATH=~/dotnet10:$PATH DOTNET_ROOT=~/dotnet10 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 DOTNET_PROCESSOR_COUNT=4
export NUGET_PACKAGES="$W/nuget" TMPDIR="$W/tmp" ONERENDER_ARTIFACTS="$W/art" ONERENDER_SHOT_DPR=${DPR:-2.625} ONERENDER_SHOT_THEME=${THEME:-android}
nice dotnet build "$repo/tools/shot/OneRender.Shot.csproj" -c Release -m:4 -v q -clp:NoSummary -p:RestoreAdditionalProjectSources="$repo/tools/localfeed" 2>&1 | grep -E 'error|Warn|Elapsed' | head -20
dll=$(find "$W/art" "$repo/artifacts" ~/onerender -path '*bin/OneRender.Shot*' -name OneRender.Shot.dll 2>/dev/null | head -1)
[ -n "$dll" ] || { echo "no shot dll"; exit 1; }
for p in "$@"; do
  # The page's own height at the phone's width, then one image of that height.
  dotnet "$dll" "$W/ours" ${VIEW:-412x1164} "$here/$p"
done
