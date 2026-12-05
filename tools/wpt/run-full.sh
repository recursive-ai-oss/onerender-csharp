#!/usr/bin/env bash
# Runs the WPT reftests end to end in stages, resumably, so a long run fits several short leases:
#
#   tools/wpt/run-full.sh setup            fetch the pinned WPT checkout (and Chrome for the chrome stage), build the runner
#   tools/wpt/run-full.sh onerender        run the engine over the modules; stops after BUDGET_MIN minutes and exits 3 if modules are left
#   tools/wpt/run-full.sh chrome           the same through the pinned Chrome for Testing (rarely rerun)
#   tools/wpt/run-full.sh rerun            judge the chrome failures again one at a time and keep passes (load noise)
#   tools/wpt/run-full.sh report           rate table, skip buckets and failure lists from what the stages wrote
#
# A stage that exits 3 has more to do: run the same command again; finished modules are kept (--resume). Delete a module's json to rerun it.
# Every stage runs from the repository root, whatever the caller's directory.
#
# Environment (defaults):
#   ONERENDER_HOME  worker state: caches, build output, results             ($HOME/onerender)
#   TAG             names this run's results directory                       (run)
#   SET             module set: core (the original thirty), css (the rest of css/), or all   (all)
#   MODULES         comma-separated module ids instead of SET                (unset)
#   BUDGET_MIN      minutes after which no new module starts                (18)
#   PARALLEL        tests judged at once                                     (8 for onerender, 6 for chrome)
#   SCROLLBARS      classic or hidden, for both renderers                    (classic)
#   TIMEOUT         seconds before one test is recorded as a timeout         (90)
#   ONLY            rerun stage: a file of test ids to judge again (default: every failure)
#   EXTRA           more runner arguments, for example "--include-manual"
# Results: $ONERENDER_HOME/wpt-results/$TAG/<commit>/<renderer>/<module>.json and the report beside them.
set -euo pipefail
stage="${1:?stage: setup | onerender | chrome | rerun | report}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
cd "$repo"

home="${ONERENDER_HOME:-$HOME/onerender}"
export ONERENDER_CACHE="${ONERENDER_CACHE:-$home/cache}"
tag="${TAG:-run}"
results="$home/wpt-results/$tag"
commit="$(tr -d '[:space:]' < "$here/WPT_COMMIT")"
set_name="${SET:-all}"
budget="${BUDGET_MIN:-18}"
scrollbars="${SCROLLBARS:-classic}"
timeout_s="${TIMEOUT:-90}"

if [ -x "$HOME/dotnet10/dotnet" ]; then export DOTNET_ROOT="$HOME/dotnet10" PATH="$HOME/dotnet10:$PATH"; fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_HOME="$home/cli-home" NUGET_PACKAGES="${NUGET_PACKAGES:-$home/nuget}"
export ONERENDER_ARTIFACTS="${ONERENDER_ARTIFACTS:-$home/artifacts-wpt}"
export TMPDIR="${TMPDIR:-$home/tmp}"
mkdir -p "$TMPDIR" "$results"
runner="$ONERENDER_ARTIFACTS/bin/OneRender.WptRunner/release/OneRender.WptRunner.dll"
wpt="$ONERENDER_CACHE/wpt/$commit"

select_args=()
if [ -n "${MODULES:-}" ]; then select_args+=(--module "$MODULES")
elif [ "$set_name" != all ]; then select_args+=(--set "$set_name"); fi
# shellcheck disable=SC2206
extra=(${EXTRA:-})

case "$stage" in
  setup)
    "$here/fetch-wpt.sh"
    [ "${CHROME:-1}" = 1 ] && "$here/fetch-chrome.sh"
    dotnet build tools/OneRender.WptRunner -c Release -v quiet -clp:NoSummary
    ;;
  onerender)
    [ -f "$runner" ] || { echo "run '$0 setup' first" >&2; exit 2; }
    code=0
    dotnet "$runner" run --wpt "$wpt" --renderer onerender --out "$results" --resume --budget-min "$budget" \
      --scrollbars "$scrollbars" --timeout "$timeout_s" --parallel "${PARALLEL:-8}" ${select_args[@]+"${select_args[@]}"} ${extra[@]+"${extra[@]}"} || code=$?
    exit "$code"
    ;;
  chrome)
    [ -f "$runner" ] || { echo "run '$0 setup' first" >&2; exit 2; }
    chrome="$("$here/fetch-chrome.sh")"
    conf="$("$here/wpt-fontconfig.sh" "$wpt" "$home/cache/wpt-fonts.conf")"
    code=0
    dotnet "$runner" run --wpt "$wpt" --renderer chrome --chrome "$chrome" --fontconfig "$conf" --out "$results" --resume \
      --budget-min "$budget" --scrollbars "$scrollbars" --timeout "$timeout_s" --parallel "${PARALLEL:-6}" ${select_args[@]+"${select_args[@]}"} ${extra[@]+"${extra[@]}"} || code=$?
    exit "$code"
    ;;
  rerun)
    # Judges every chrome failure again, one at a time, and keeps a pass (a browser under load sometimes draws a page before its web font arrives).
    [ -f "$runner" ] || { echo "run '$0 setup' first" >&2; exit 2; }
    chrome="$("$here/fetch-chrome.sh")"
    conf="$("$here/wpt-fontconfig.sh" "$wpt" "$home/cache/wpt-fonts.conf")"
    dotnet "$runner" run --wpt "$wpt" --renderer chrome --chrome "$chrome" --fontconfig "$conf" --out "$results" --rerun-failures "${RERUNS:-2}" ${ONLY:+--only "$ONLY"} \
      --scrollbars "$scrollbars" --timeout "$timeout_s" --parallel 1 ${select_args[@]+"${select_args[@]}"} ${extra[@]+"${extra[@]}"}
    ;;
  report)
    [ -f "$runner" ] || { echo "run '$0 setup' first" >&2; exit 2; }
    set_args=(); [ "$set_name" != all ] && set_args=(--set "$set_name")
    dotnet "$runner" report --results "$results/$commit" --renderers chrome,onerender --out "$results/$commit/report" ${set_args[@]+"${set_args[@]}"}
    ;;
  *) echo "unknown stage $stage" >&2; exit 2 ;;
esac
