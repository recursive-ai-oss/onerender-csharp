#!/usr/bin/env python3
"""Prints Chrome's answers for the pages of PointerSelectionInRowsTests: caretPositionFromPoint at the centre of the name and of the grey line,
the word a double click on the grey line selects, and the text a drag from the start of the name to the centre of the grey line selects.

usage: caret-rows-chrome.py <chrome>      (standard library only; talks to Chrome over its debugging pipe)
"""
import fcntl, json, os, shutil, subprocess, sys, tempfile, time

BADGE = "<span id=badge style='%swidth:32px;height:32px;flex-shrink:0;background:#eee;font-size:12px;align-items:center;justify-content:center;display:flex'>P0</span>"
CLIP = "white-space:nowrap;overflow:hidden;text-overflow:ellipsis"

def row(row_style, badge_style, text_style, wrap="display:flex;flex:1;flex-direction:column;min-width:0"):
    return ("<div id=row style='font:14px/20px sans-serif;padding:8px 12px;gap:12px;align-items:center;%s'>" % row_style + BADGE % badge_style +
            "<span style='%s'><span id=name style='%s'>Person 0</span><span id=mail style='%s;font-size:12px;line-height:16px'>person0@example.com</span></span></div>" % (wrap, text_style, text_style))

PAGES = {
    "flex row, ellipsis, rounded badge": row("display:flex", "border-radius:9999px;", CLIP),
    "flex row, no clip": row("display:flex", "", "white-space:nowrap"),
    "flex row, plain text": row("display:flex", "", ""),
    "flex row, square badge": row("display:flex", "", CLIP),
    "grid row": row("display:grid;grid-template-columns:32px 1fr", "border-radius:9999px;", CLIP, "display:grid;min-width:0"),
    "inline-flex badge": row("display:flex", "border-radius:9999px;", CLIP).replace("display:flex'>P0", "display:inline-flex'>P0"),
    "clipped column, nowrap": row("display:flex", "", "white-space:nowrap;overflow:hidden"),
}
HEAD = "<!DOCTYPE html><html><head><style>html,body{margin:0}div,p,span,button,a{box-sizing:border-box}</style></head><body>"

chrome = sys.argv[1]
prof = tempfile.mkdtemp(prefix="cr-")
r1, w1 = os.pipe(); r2, w2 = os.pipe()
w1, r2 = fcntl.fcntl(w1, fcntl.F_DUPFD, 100), fcntl.fcntl(r2, fcntl.F_DUPFD, 100)
os.dup2(r1, 3); os.dup2(w2, 4)
proc = subprocess.Popen([chrome, "--headless=new", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--remote-debugging-pipe", f"--user-data-dir={prof}", "about:blank"],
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
def ev(s, expr):
    return send("Runtime.evaluate", {"expression": expr, "returnByValue": True}, s).get("result", {}).get("value")
def mouse(s, t, x, y, clicks=0, buttons=0):
    send("Input.dispatchMouseEvent", {"type": t, "x": x, "y": y, "button": "left" if t != "mouseMoved" or buttons else "none", "buttons": buttons, "clickCount": clicks}, s)
try:
    tid = send("Target.createTarget", {"url": "about:blank"})["targetId"]
    s = send("Target.attachToTarget", {"targetId": tid, "flatten": True})["sessionId"]
    send("Page.enable", session=s)
    send("Emulation.setDeviceMetricsOverride", {"width": 400, "height": 120, "deviceScaleFactor": 1, "mobile": False}, s)
    out = {}
    for name, body in PAGES.items():
        path = os.path.join(prof, "p.html")
        open(path, "w").write(HEAD + body + "</body></html>")
        send("Page.navigate", {"url": "file://" + path}, s)
        time.sleep(0.6)
        c = lambda i: ev(s, "(r=>[r.left+r.width/2,r.top+r.height/2])(document.getElementById('%s').getBoundingClientRect())" % i)
        left = ev(s, "document.getElementById('name').getBoundingClientRect().left")
        res = {}
        for i in ("name", "mail"):
            x, y = c(i)
            res["caret_" + i] = ev(s, "(p=>p?[p.offsetNode.parentNode.id,p.offset]:null)(document.caretPositionFromPoint(%f,%f))" % (x, y))
        x, y = c("mail")
        ev(s, "getSelection().removeAllRanges()")
        for n in (1, 2):
            mouse(s, "mousePressed", x, y, n, 1); mouse(s, "mouseReleased", x, y, n, 0)
        res["dblclick"] = ev(s, "getSelection().toString()")
        ev(s, "getSelection().removeAllRanges()")
        x1, y1 = c("name"); x1 = left + 2
        mouse(s, "mousePressed", x1, y1, 1, 1); mouse(s, "mouseMoved", x, y, 0, 1); mouse(s, "mouseReleased", x, y, 1, 0)
        res["drag"] = ev(s, "getSelection().toString()")
        out[name] = res
    print(json.dumps(out, indent=1))
finally:
    try: os.killpg(proc.pid, 9)
    except Exception: pass
    shutil.rmtree(prof, ignore_errors=True)
