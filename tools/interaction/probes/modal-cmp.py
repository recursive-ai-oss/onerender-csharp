#!/usr/bin/env python3
"""Mean absolute channel difference between chrome-<n>.png and ours-<n>.png in a folder, whole image and the part outside the dialog.
Usage: modal-cmp.py <dir>"""
import glob, os, sys
from PIL import Image, ImageChops
d = sys.argv[1]
for c in sorted(glob.glob(os.path.join(d, "chrome-modal-*.png"))):
    n = os.path.basename(c)[len("chrome-"):]
    o = os.path.join(d, "ours-" + n)
    a, b = Image.open(c).convert("RGB"), Image.open(o).convert("RGB")
    diff = ImageChops.difference(a, b)
    px = list(diff.getdata())
    mean = sum(sum(p) for p in px) / (3 * len(px))
    # outside the centered dialog: skip a 220x120 box in the middle
    w, h = a.size
    out = [p for i, p in enumerate(px) if not (w // 2 - 110 <= i % w < w // 2 + 110 and h // 2 - 60 <= i // w < h // 2 + 60)]
    mean_out = sum(sum(p) for p in out) / (3 * len(out))
    print("%s mean=%.3f outside-dialog=%.3f max=%d" % (n, mean, mean_out, max(max(p) for p in px)))
    sbs = Image.new("RGB", (w * 3, h), "white"); sbs.paste(a, (0, 0)); sbs.paste(b, (w, 0)); sbs.paste(diff.point(lambda v: min(255, v * 4)), (2 * w, 0))
    sbs.save(os.path.join(d, "cmp-" + n))
