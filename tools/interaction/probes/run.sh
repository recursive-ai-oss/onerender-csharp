# Chrome captures for the interaction probes (run from the repository root, on a machine with Chrome): out/chrome-*.png
set -eu
P=tools/interaction
export CHROME=${CHROME:-google-chrome}
mkdir -p out
WINDOW=380x220 WAIT=1 FOCUS=body python3 $P/spelling-shot.py $PWD/$P/probes/rtl-resize.html out/chrome-rtl-resize.png
for d in 1 1.5 2; do
  DSF=$d WINDOW=300x100 FOCUS=textarea TEXT="helo wrld " python3 $P/spelling-shot.py $PWD/$P/probes/squiggle.html out/chrome-squiggle-$d.png
done
# Audio controls: keyboard focus on each part (Tab presses), then the pointer over the mute button with the volume slider open.
# The window is taller than the element so a focused part does not scroll the page.
for t in 1 2 3 4 5 6; do
  DSF=1 WINDOW=430x80 WAIT=1 FOCUS=body TABS=$t python3 $P/spelling-shot.py $PWD/$P/probes/audio-controls.html out/chrome-audio-tab$t.png
done
for hx in 345 360; do
  DSF=1 WINDOW=430x80 WAIT=1 FOCUS=body HOVER=$hx,35 python3 $P/spelling-shot.py $PWD/$P/probes/audio-controls.html out/chrome-audio-hover$hx.png
done
google-chrome --version
python3 $P/probes/forced-links.py $PWD/$P/probes/forced-links.html
