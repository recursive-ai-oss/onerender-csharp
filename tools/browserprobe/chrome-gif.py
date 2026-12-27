#!/usr/bin/env python3
"""Chrome's frames of GIF files, for comparing disposal and blending with the engine's.

usage: chrome-gif.py <chrome> <dir>
For every <dir>/*.gif (frames that last one second each, looping) writes <dir>/chrome-<name>-<k>.png: the page 0.5 s, 1.5 s and 2.5 s after load.
Talks to Chrome over its debugging pipe, so it needs nothing but the standard library.
"""
import base64, fcntl, json, os, shutil, subprocess, sys, tempfile, time

chrome, out = sys.argv[1], os.path.abspath(sys.argv[2])
prof = tempfile.mkdtemp(prefix="cg-")
# Chrome reads commands on fd 3 and answers on fd 4. Our ends are moved well above them first.
r1, w1 = os.pipe()
r2, w2 = os.pipe()
w1, r2 = os.dup(w1) + 0, os.dup(r2)
w1, r2 = fcntl.fcntl(w1, fcntl.F_DUPFD, 100), fcntl.fcntl(r2, fcntl.F_DUPFD, 100)
os.dup2(r1, 3); os.dup2(w2, 4)

proc = subprocess.Popen(
    [chrome, "--headless=new", "--no-sandbox", "--disable-gpu", "--force-color-profile=srgb", "--allow-file-access-from-files",
     "--remote-debugging-pipe", f"--user-data-dir={prof}", "about:blank"],
    stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True, pass_fds=(3, 4))
os.close(3); os.close(4)
rd = os.fdopen(r2, "rb", buffering=0); wr = os.fdopen(w1, "wb", buffering=0)
buf = b""; nid = 0

def send(method, params=None, session=None):
    global nid, buf
    nid += 1
    msg = {"id": nid, "method": method, "params": params or {}}
    if session:
        msg["sessionId"] = session
    wr.write(json.dumps(msg).encode() + b"\0")
    while True:
        while b"\0" not in buf:
            buf += rd.read(65536)
        line, buf = buf.split(b"\0", 1)
        d = json.loads(line)
        if d.get("id") == nid:
            return d.get("result", {})

try:
    tid = send("Target.createTarget", {"url": "about:blank"})["targetId"]
    ses = send("Target.attachToTarget", {"targetId": tid, "flatten": True})["sessionId"]
    send("Page.enable", session=ses)
    send("Emulation.setDeviceMetricsOverride", {"width": 8, "height": 8, "deviceScaleFactor": 1, "mobile": False}, ses)
    for f in sorted(x for x in os.listdir(out) if x.endswith(".gif")):
        name = f[:-4]
        with open(os.path.join(out, name + ".html"), "w") as h:
            h.write(f'<!doctype html><body style="margin:0;background:#fff"><img src="{f}" style="display:block">')
        send("Page.navigate", {"url": "file://" + os.path.join(out, name + ".html")}, ses)
        time.sleep(0.3)
        t0 = time.time()
        for k in range(3):
            time.sleep(max(0, 0.5 + k - (time.time() - t0)))
            shot = send("Page.captureScreenshot", {"format": "png"}, ses)
            with open(os.path.join(out, f"chrome-{name}-{k}.png"), "wb") as o:
                o.write(base64.b64decode(shot["data"]))
finally:
    try:
        os.killpg(proc.pid, 9)
    except OSError:
        pass
    shutil.rmtree(prof, ignore_errors=True)
