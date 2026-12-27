export PATH=~/dotnet10:$PATH DOTNET_ROOT=~/dotnet10 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 DOTNET_PROCESSOR_COUNT=4
export NUGET_PACKAGES=$PWD/.cache/nuget TMPDIR=$PWD/.cache/tmp; mkdir -p $TMPDIR
set -eu
dotnet build -p:RestoreAdditionalProjectSources=$PWD/tools/localfeed tools/appscale/OneRender.AppScale.csproj -c Release -m:4 -v q -clp:NoSummary -o $PWD/.cache/out 2>&1 | tail -20
for a in "$@"; do echo "== $a"; dotnet $PWD/.cache/out/OneRender.AppScale.dll $a; done
