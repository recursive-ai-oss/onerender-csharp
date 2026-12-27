# Builds appscale once per pin set, so a run can compare OneHtml and OneFont previews side by side.
# usage: pins.sh <name> <OneHtml version> <OneFont version>
set -eu
export PATH=~/dotnet10:$PATH DOTNET_ROOT=~/dotnet10 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 DOTNET_PROCESSOR_COUNT=4
export NUGET_PACKAGES=$PWD/.cache/nuget TMPDIR=$PWD/.cache/tmp; mkdir -p $TMPDIR
cp Directory.Packages.props $TMPDIR/props.orig
sed -i -E "s|(RecursiveAI.OneHtml(.Accessibility)?\" Version=\")[^\"]+|\1$2|; s|(RecursiveAI.OneFont\" Version=\")[^\"]+|\1$3|" Directory.Packages.props
dotnet build -p:RestoreAdditionalProjectSources=$PWD/tools/localfeed tools/appscale/OneRender.AppScale.csproj -c Release -m:4 -v q -clp:NoSummary -o $PWD/.cache/out-$1 2>&1 | tail -5
cp $TMPDIR/props.orig Directory.Packages.props
