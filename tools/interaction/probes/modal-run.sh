#!/usr/bin/env bash
# Chrome's capture of each modal-*.html probe next to ours, and the mean difference.
# Usage (on a node, from the repo root): tools/interaction/probes/modal-run.sh <out-dir>   (needs google-chrome; ours comes from the test ModalCaptureTests)
set -eu
out="$(mkdir -p "$1" && cd "$1" && pwd)"; root="$PWD"
for f in "$root"/tools/interaction/probes/modal-*.html; do
  n="$(basename "$f" .html)"
  WINDOW=380x220 WAIT=1 FOCUS=body python3 "$root/tools/interaction/spelling-shot.py" "$f" "$out/chrome-$n.png" > /dev/null
done
echo "$out"
