"""Puts the emulator's slice N of a page next to the engine's render of the same rows: side.py <page> <slice> <out.png> [crop-height-px]."""
import sys
from PIL import Image
page, n, out = sys.argv[1], int(sys.argv[2]), sys.argv[3]
dpr = 2.625
chrome = Image.open(f".cache/out/{page}-{n}.png").convert("RGB")
ours = Image.open(f".cache/ours/{page}.png").convert("RGB")
top = round(float(open(f'.cache/out/{page}-{n}.y').read()) * dpr)
h = min(chrome.height, ours.height - top)
if len(sys.argv) > 4:
    h = min(h, int(sys.argv[4]))
a = chrome.crop((0, 0, chrome.width, h)); b = ours.crop((0, top, ours.width, top + h))
canvas = Image.new("RGB", (a.width + b.width + 20, h), (255, 0, 255))
canvas.paste(a, (0, 0)); canvas.paste(b, (a.width + 20, 0))
canvas.save(out)
print(out, canvas.size)
