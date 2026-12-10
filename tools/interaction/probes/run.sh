set -eu
P=tools/interaction
export CHROME=${CHROME:-google-chrome}
mkdir -p out
WINDOW=380x220 WAIT=1 FOCUS=body python3 $P/spelling-shot.py $PWD/$P/probes/rtl-resize.html out/chrome-rtl-resize.png
for d in 1 1.5 2; do
  DSF=$d WINDOW=300x100 FOCUS=textarea TEXT="helo wrld " python3 $P/spelling-shot.py $PWD/$P/probes/squiggle.html out/chrome-squiggle-$d.png
done
# audio controls: keyboard focus on each part (Tab presses), then hover over the mute button with the volume slider open
for t in 1 2 3 4 5; do
  DSF=1 WINDOW=430x60 WAIT=1 FOCUS=body TABS=$t python3 $P/spelling-shot.py $PWD/$P/probes/audio-controls.html out/chrome-audio-tab$t.png
done
for hx in 330 345 360; do
  DSF=1 WINDOW=430x60 WAIT=1 FOCUS=body HOVER=$hx,35 python3 $P/spelling-shot.py $PWD/$P/probes/audio-controls.html out/chrome-audio-hover$hx.png
done
google-chrome --version
