#!/usr/bin/env python3
"""Evaluates a JavaScript expression in Chrome on an HTML file and prints the result as JSON; can also write a screenshot.

usage: chrome-eval.py <chrome> <page.html> <expression> [--forced] [--dark] [--touch] [--shot out.png] [--size WxH]
--forced emulates forced-colors: active, --dark prefers-color-scheme: dark, --touch a phone-like touch-only device (mobile viewport, touch emulation: pointer and any-pointer coarse). Talks to Chrome over its debugging pipe; standard library only.
"""
import argparse, base64, fcntl, json, os, shutil, subprocess, tempfile, time

ap = argparse.ArgumentParser()
ap.add_argument("chrome"); ap.add_argument("page"); ap.add_argument("expr")
ap.add_argument("--forced", action="store_true"); ap.add_argument("--dark", action="store_true"); ap.add_argument("--touch", action="store_true")
ap.add_argument("--shot"); ap.add_argument("--size", default="400x300")
a = ap.parse_args()
w, h = (int(x) for x in a.size.split("x"))
prof = tempfile.mkdtemp(prefix="ce-")
r1, w1 = os.pipe(); r2, w2 = os.pipe()
w1, r2 = fcntl.fcntl(w1, fcntl.F_DUPFD, 100), fcntl.fcntl(r2, fcntl.F_DUPFD, 100)
os.dup2(r1, 3); os.dup2(w2, 4)
proc = subprocess.Popen([a.chrome, "--headless=new", "--no-sandbox", "--disable-gpu", "--force-color-profile=srgb", "--allow-file-access-from-files",
    "--hide-scrollbars", "--font-render-hinting=none", "--disable-lcd-text", "--remote-debugging-pipe", f"--user-data-dir={prof}", "about:blank"],
    stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True, pass_fds=(3, 4))
os.close(3); os.close(4)
rd = os.fdopen(r2, "rb", buffering=0); wr = os.fdopen(w1, "wb", buffering=0)
buf = b""; nid = 0
def send(method, params=None, session=None):
    global nid, buf
    nid += 1
    msg = {"id": nid, "method": method, "params": params or {}}
    if session: msg["sessionId"] = session
    wr.write(json.dumps(msg).encode() + b"\0")
    while True:
        while b"\0" not in buf: buf += rd.read(65536)
        line, buf = buf.split(b"\0", 1)
        d = json.loads(line)
        if d.get("id") == nid: return d.get("result", {})
try:
    tid = send("Target.createTarget", {"url": "about:blank"})["targetId"]
    s = send("Target.attachToTarget", {"targetId": tid, "flatten": True})["sessionId"]
    send("Page.enable", session=s)
    send("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": 1, "mobile": a.touch}, s)
    if a.touch: send("Emulation.setTouchEmulationEnabled", {"enabled": True, "maxTouchPoints": 5}, s)
    feats = []
    if a.forced: feats.append({"name": "forced-colors", "value": "active"})
    if a.dark: feats.append({"name": "prefers-color-scheme", "value": "dark"})
    if feats: send("Emulation.setEmulatedMedia", {"features": feats}, s)
    send("Page.navigate", {"url": "file://" + os.path.abspath(a.page)}, s)
    time.sleep(1.0)
    res = send("Runtime.evaluate", {"expression": a.expr, "returnByValue": True, "awaitPromise": True}, s)
    print(json.dumps(res.get("result", {}).get("value", res)))
    if a.shot:
        open(a.shot, "wb").write(base64.b64decode(send("Page.captureScreenshot", {"format": "png"}, s)["data"]))
finally:
    try: os.killpg(proc.pid, 9)
    except OSError: pass
    shutil.rmtree(prof, ignore_errors=True)
