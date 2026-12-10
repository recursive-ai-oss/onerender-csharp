#!/usr/bin/env python3
"""Lists the box of every node inside the user-agent shadow tree of an element, for a page and a selector (CDP DOM domain, pierce).

usage: chrome-boxes.py <chrome> <page.html> <selector> [--size WxH]
One line per node: indent by depth, tag, pseudo id or class, then x y width height of its border box in CSS px.
Talks to Chrome over its debugging pipe; standard library only.
"""
import argparse, fcntl, json, os, shutil, subprocess, tempfile, time

ap = argparse.ArgumentParser()
ap.add_argument("chrome"); ap.add_argument("page"); ap.add_argument("selector")
ap.add_argument("--size", default="600x300")
a = ap.parse_args()
w, h = (int(x) for x in a.size.split("x"))
prof = tempfile.mkdtemp(prefix="cb-")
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


def walk(node, depth, s):
    name = node.get("nodeName", "")
    if node.get("nodeType") == 1:
        attrs = node.get("attributes", [])
        info = ""
        for i in range(0, len(attrs), 2):
            if attrs[i] in ("pseudo", "class", "id", "type"):
                info += f" {attrs[i]}={attrs[i + 1]}"
        try:
            b = send("DOM.getBoxModel", {"nodeId": node["nodeId"]}, s).get("model", {}).get("border")
            box = f"{b[0]:.3f} {b[1]:.3f} {b[4] - b[0]:.3f} {b[5] - b[1]:.3f}" if b else "-"
        except Exception:
            box = "-"
        print("  " * depth + name.lower() + info + "  " + box)
    elif node.get("nodeType") == 3 and node.get("nodeValue", "").strip():
        print("  " * depth + "#text " + repr(node["nodeValue"]))
    for sr in node.get("shadowRoots", []):
        for c in sr.get("children", []):
            walk(c, depth + 1, s)
    for c in node.get("children", []):
        walk(c, depth + 1, s)


try:
    tid = send("Target.createTarget", {"url": "about:blank"})["targetId"]
    s = send("Target.attachToTarget", {"targetId": tid, "flatten": True})["sessionId"]
    send("Page.enable", session=s)
    send("DOM.enable", session=s)
    send("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": 1, "mobile": False}, s)
    send("Page.navigate", {"url": "file://" + os.path.abspath(a.page)}, s)
    time.sleep(1.0)
    root = send("DOM.getDocument", {"depth": -1, "pierce": True}, s)["root"]
    q = send("DOM.querySelector", {"nodeId": root["nodeId"], "selector": a.selector}, s)

    def find(n):
        if n.get("nodeId") == q["nodeId"]:
            return n
        for sr in n.get("shadowRoots", []):
            for c in sr.get("children", []):
                if (r := find(c)):
                    return r
        for c in n.get("children", []):
            if (r := find(c)):
                return r
        return None

    walk(find(root), 0, s)
finally:
    try:
        os.killpg(proc.pid, 9)
    except OSError:
        pass
    shutil.rmtree(prof, ignore_errors=True)
