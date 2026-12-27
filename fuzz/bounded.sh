# Sourced by the run scripts. libFuzzer's -max_total_time counts the reading of the saved corpus, so a large corpus can use up all
# of it and leave no time to try anything new. Here the two are timed apart: the corpus is replayed first under its own limit, and
# the requested seconds start when libFuzzer reports that it has read it (the INITED line).
#
#   fuzz_bounded <seconds> <log> <libFuzzer host> <arguments...>
#
# FUZZ_REPLAY_LIMIT (seconds, default 300) bounds the replay. A replay over it fails the run, since part of the corpus was not run.
# A finding during the replay or the search fails the run with libFuzzer's status. The last line printed, and left in FUZZ_TIMES, is
# "fuzz-time: replay=<s>s search=<s>s new_inputs=<n>".
fuzz_bounded() {
  local seconds="$1" log="$2"
  shift 2
  local limit="${FUZZ_REPLAY_LIMIT:-300}" begun=$SECONDS inited="" interrupted="" status=0 pid tail_pid
  : >"$log"
  # SIGINT ends libFuzzer with its final statistics and exit status 72. The time limit given to it only backs up the one kept here.
  "$@" -max_total_time=$((limit + seconds + 60)) >"$log" 2>&1 &
  pid=$!
  tail -n +1 -f --pid="$pid" "$log" &
  tail_pid=$!
  while kill -0 "$pid" 2>/dev/null; do
    if [[ -z "$inited" ]]; then
      if grep -qaE '^#[0-9]+[[:space:]]+INITED' "$log"; then
        inited=$SECONDS
      elif ((SECONDS - begun >= limit)); then
        interrupted=replay
        kill -INT "$pid" 2>/dev/null || true
        break
      fi
    elif ((SECONDS - inited >= seconds)); then
      interrupted=search
      kill -INT "$pid" 2>/dev/null || true
      break
    fi
    sleep 1
  done
  wait "$pid" || status=$?
  local ended=$SECONDS
  wait "$tail_pid" || true
  # Stopping it was our doing, not a finding.
  if [[ -n "$interrupted" && "$status" == 72 ]]; then
    status=0
  fi

  local loaded total new=0 replay search=0
  loaded=$(grep -aE '^#[0-9]+[[:space:]]+INITED' "$log" | head -1 | sed -E 's/^#([0-9]+).*/\1/' || true)
  total=$(grep -a '^stat::number_of_executed_units' "$log" | tail -1 | awk '{print $2}' || true)
  if [[ -n "$loaded" ]]; then
    # A replay that ends between two looks at the log is timed as ending at the second one.
    inited=${inited:-$ended}
    replay=$((inited - begun))
    search=$((ended - inited))
    [[ -z "$total" ]] || new=$((total - loaded))
  else
    replay=$((ended - begun))
  fi
  if [[ "$interrupted" == replay ]]; then
    echo "the corpus was not replayed within ${limit} s (FUZZ_REPLAY_LIMIT): shrink it or raise the limit" >&2
    status=1
  fi
  FUZZ_TIMES="fuzz-time: replay=${replay}s search=${search}s new_inputs=${new}"
  echo "$FUZZ_TIMES"
  return "$status"
}
