#!/usr/bin/env python3
"""Lays the dumped images of WPT tests side by side so a failure can be looked at.

Usage: contact-sheet.py <wpt checkout> <out.png> <tests.txt> <dump-dir>[=label] [<dump-dir>[=label] ...]

For every test in tests.txt (one WPT-relative path per line) a row shows, per dump directory (written by the runner's
`--dump`), the test and its first `match`/`mismatch` reference, each scaled to one third and cropped to the top-left
of the 800 x 600 window. Needs Pillow.
"""
import os, re, sys
from PIL import Image, ImageDraw

wpt, out, tests_file, *dumps = sys.argv[1:]
tests = [l.strip() for l in open(tests_file, encoding="utf-8") if l.strip()]
LINK = re.compile(r"<link\b[^>]*\brel=[\"']?(match|mismatch)[\"']?[^>]*>", re.I)
HREF = re.compile(r"\bhref=[\"']?([^\"'\s>]+)", re.I)
W, H = 267, 200


def ref_of(test):
    try:
        text = open(os.path.join(wpt, test), encoding="utf-8", errors="replace").read()
    except OSError:
        return None
    for m in LINK.finditer(text):
        h = HREF.search(m.group(0))
        if h:
            path = os.path.normpath(os.path.join(os.path.dirname(test), h.group(1)))
            return m.group(1), path.replace(os.sep, "/")
    return None


def load(d, path):
    for name in (path.replace("/", "_") + ".png", path.replace("/", "_") + ".p1.png"):
        f = os.path.join(d, name)
        if os.path.exists(f):
            im = Image.open(f).convert("RGB")
            return im.crop((0, 0, min(im.width, 800), min(im.height, 600))).resize((W, H), Image.BILINEAR)
    return None


dirs = [d.split("=", 1) if "=" in d else (d, os.path.basename(d.rstrip("/"))) for d in dumps]
cols = len(dirs) * 2
sheet = Image.new("RGB", (cols * (W + 4), len(tests) * (H + 16)), (200, 200, 255))
dr = ImageDraw.Draw(sheet)
for r, t in enumerate(tests):
    y = r * (H + 16)
    dr.text((2, y + 2), t[-150:], fill=(0, 0, 0))
    ref = ref_of(t)
    for c, (d, label) in enumerate(dirs):
        for k, p in enumerate((t, ref[1] if ref else None)):
            im = load(d, p) if p else None
            x = (c * 2 + k) * (W + 4)
            if im is not None:
                sheet.paste(im, (x, y + 14))
            tag = f"{label} {'test' if k == 0 else (ref[0] if ref else 'ref')}"
            dr.text((x + 2, y + 14), tag, fill=(255, 0, 255))
sheet.save(out)
print(out, sheet.size)
