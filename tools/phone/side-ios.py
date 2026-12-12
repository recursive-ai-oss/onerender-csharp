"""Safari (left) next to the engine (right), same rows: side-ios.py <safari.png> <ours.png> <out.png> <css-y0> <css-h>. The simulator screenshot has the status bar above the page."""
import sys
from PIL import Image
sa, ou, out, y0, h = sys.argv[1], sys.argv[2], sys.argv[3], float(sys.argv[4]), float(sys.argv[5])
dpr, off = 3, 186.5
a = Image.open(sa).convert("RGB"); b = Image.open(ou).convert("RGB")
ya, yb = round(y0 * dpr + off), round(y0 * dpr)
hh = round(h * dpr)
ca = a.crop((0, ya, 640, min(a.height, ya + hh))); cb = b.crop((0, yb, 640, min(b.height, yb + hh)))
w = ca.width // 2 + 0
canvas = Image.new("RGB", (ca.width + cb.width + 20, max(ca.height, cb.height)), (255, 0, 255))
canvas.paste(ca, (0, 0)); canvas.paste(cb, (ca.width + 20, 0))
canvas.crop((0, 0, 1000 * 2 + 20, canvas.height)) if False else None
canvas.save(out); print(out, canvas.size)
