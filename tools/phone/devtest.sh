#!/bin/bash
# Builds the engine's tests against the pinned local feed and runs the classes named in $@ (xunit -class filters), then renders the phone pages.
set -u
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../.." && pwd)"; W="$here/.cache"
mkdir -p "$W/nuget" "$W/tmp" "$W/art" "$W/logs"
export PATH=~/dotnet10:$PATH DOTNET_ROOT=~/dotnet10 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 DOTNET_PROCESSOR_COUNT=4
export NUGET_PACKAGES="$W/nuget" TMPDIR="$W/tmp" ONERENDER_ARTIFACTS="$W/art"
cd "$repo"
nice dotnet build tests/OneRender.Tests/OneRender.Tests.csproj -c Release -m:4 -v q -clp:NoSummary -p:RestoreAdditionalProjectSources="$repo/tools/localfeed" > "$W/logs/build.log" 2>&1; echo "build rc=$?"
grep -E 'error|warning' "$W/logs/build.log" | sort -u | head -20
dll=$(find "$W/art" -path '*bin/OneRender.Tests*' -name OneRender.Tests.dll | head -1)
args=(); for c in "$@"; do args+=(-class "$c"); done
cd "$(dirname "$dll")" && nice dotnet OneRender.Tests.dll "${args[@]}" 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | grep -E 'FAIL|Total|error|Assert|Expected|Actual|at OneRender' | head -60
