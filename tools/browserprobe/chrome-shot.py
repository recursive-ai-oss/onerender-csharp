#!/usr/bin/env python3
"""Screenshots HTML files in Chrome at a viewport size and device pixel ratio.

usage: chrome-shot.py <chrome> <WxH> <dpr> <outdir> page.html...
Writes <outdir>/<name>-dpr<dpr>.png per page. Talks to Chrome over its debugging pipe; standard library only.
"""
import base64, fcntl, json, os, shutil, subprocess, sys, tempfile, time

chrome, size, dpr, outdir, *pages = sys.argv[1:]
w, h = (int(x) for x in size.split("x"))
os.makedirs(outdir, exist_ok=True)
prof = tempfile.mkdtemp(prefix="cs-")
r1, w1 = os.pipe(); r2, w2 = os.pipe()
w1, r2 = fcntl.fcntl(w1, fcntl.F_DUPFD, 100), fcntl.fcntl(r2, fcntl.F_DUPFD, 100)
os.dup2(r1, 3); os.dup2(w2, 4)
proc = subprocess.Popen([chrome, "--headless=new", "--no-sandbox", "--disable-gpu", "--force-color-profile=srgb", "--allow-file-access-from-files",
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
    send("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": float(dpr), "mobile": False}, s)
    # A page that is not focused paints its selection in the inactive colour; emulate focus so captures show the active one.
    send("Emulation.setFocusEmulationEnabled", {"enabled": True}, s)
    for p in pages:
        send("Page.navigate", {"url": "file://" + os.path.abspath(p)}, s)
        time.sleep(0.8)
        name = os.path.splitext(os.path.basename(p))[0]
        open(os.path.join(outdir, f"{name}-dpr{dpr}.png"), "wb").write(base64.b64decode(send("Page.captureScreenshot", {"format": "png"}, s)["data"]))
finally:
    try: os.killpg(proc.pid, 9)
    except OSError: pass
    shutil.rmtree(prof, ignore_errors=True)
