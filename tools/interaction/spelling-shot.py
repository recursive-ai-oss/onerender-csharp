#!/usr/bin/env python3
"""Chrome (a black box) over the DevTools Protocol: opens a page, focuses the element named by FOCUS, types TEXT into it with Input.insertText,
waits for the spell checker, then writes a screenshot (and the box of every element matched by RECTS). Used to read how Chrome draws a spelling error.
Usage: spelling-shot.py <page.html> <out.png>   Environment: DSF (device scale factor), TABS (Tab presses after focus), HOVER ("x,y" pointer position), CHROME, FOCUS (selector, default textarea), TEXT, WINDOW (default 500x200), LANG_ARG."""
import base64, http.client, json, os, signal, subprocess, sys, tempfile, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "forms"))
import importlib.util
spec = importlib.util.spec_from_file_location("shot", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "forms", "shot-page.py"))
src = open(spec.origin).read().split("\ndef main()")[0]
ns = {}
exec(compile(src, spec.origin, "exec"), ns)
WS = ns["WS"]

def main():
    page, out = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
    w, h = (int(x) for x in os.environ.get("WINDOW", "500x200").split("x"))
    prof = tempfile.mkdtemp()
    p = subprocess.Popen([os.environ.get("CHROME", "google-chrome"), "--headless=new", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--font-render-hinting=none",
                          "--disable-lcd-text", "--force-color-profile=srgb", "--lang=en-US", "--remote-debugging-port=0", "--user-data-dir=" + prof, "about:blank"],
                         stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True, start_new_session=True)
    try:
        port = None
        for line in p.stderr:
            if "DevTools listening on ws://127.0.0.1:" in line:
                port = int(line.split("127.0.0.1:")[1].split("/")[0]); break
        c = http.client.HTTPConnection("127.0.0.1", port); c.request("GET", "/json")
        pg = [t for t in json.loads(c.getresponse().read()) if t["type"] == "page"][0]
        ws = WS(port, "/devtools/page/" + pg["id"])
        ws.send("Emulation.setFocusEmulationEnabled", {"enabled": True})
        ws.send("Emulation.setDeviceMetricsOverride", {"width": w, "height": h, "deviceScaleFactor": float(os.environ.get("DSF", "1")), "mobile": False})
        ws.send("Page.navigate", {"url": "file://" + page}); time.sleep(0.8)
        sel = os.environ.get("FOCUS", "textarea")
        ws.send("Runtime.evaluate", {"expression": "document.querySelector(%s).focus()" % json.dumps(sel)})
        if os.environ.get("TEXT"):
            ws.send("Input.insertText", {"text": os.environ["TEXT"]})
        for _ in range(int(os.environ.get("TABS", "0"))):
            for t in ("rawKeyDown", "keyUp"):
                ws.send("Input.dispatchKeyEvent", {"type": t, "key": "Tab", "code": "Tab", "windowsVirtualKeyCode": 9})
        if os.environ.get("HOVER"):
            hx, hy = (float(v) for v in os.environ["HOVER"].split(","))
            ws.send("Input.dispatchMouseEvent", {"type": "mouseMoved", "x": hx, "y": hy})
            time.sleep(0.3)
            ws.send("Input.dispatchMouseEvent", {"type": "mouseMoved", "x": hx + 1, "y": hy})
        time.sleep(float(os.environ.get("WAIT", "3")))
        r = ws.send("Runtime.evaluate", {"expression": "document.querySelector(%s).value ?? document.querySelector(%s).textContent" % (json.dumps(sel), json.dumps(sel)), "returnByValue": True})
        print("text:", r.get("result", {}).get("value"))
        shot = ws.send("Page.captureScreenshot", {"format": "png"})
        open(out, "wb").write(base64.b64decode(shot["data"]))
    finally:
        os.killpg(p.pid, signal.SIGTERM)
        p.wait()

main()
