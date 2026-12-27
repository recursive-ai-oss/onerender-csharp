#!/bin/bash
# Everything the phone theme is compared on: both schemes at rest, and each kind of control focused (light).
cd "$(dirname "$0")" || exit 1
bash ./capture.sh controls.html controls-dark.html
for f in t1 num dt sel cb rd rg btn ta fl; do TAG=-f-$f FOCUS="#$f" bash ./capture.sh controls.html 2>&1 | grep -v mCurrentFocus; done
ls .cache/out | wc -l
