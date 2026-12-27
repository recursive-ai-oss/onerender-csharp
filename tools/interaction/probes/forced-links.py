#!/usr/bin/env python3
"""Chrome (a black box) with forced-colors emulated: prints the computed color of a link under an author `a { color: inherit }`, and of plain text.
Usage: forced-links.py <page.html>   Environment: CHROME."""
import http.client, json, os, signal, subprocess, sys, tempfile, time
import importlib.util
spec = importlib.util.spec_from_file_location("shot", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "forms", "shot-page.py"))
ns = {}
exec(compile(open(spec.origin).read().split("\ndef main()")[0], spec.origin, "exec"), ns)
WS = ns["WS"]
page = os.path.abspath(sys.argv[1])
p = subprocess.Popen([os.environ.get("CHROME", "google-chrome"), "--headless=new", "--no-sandbox", "--disable-gpu", "--remote-debugging-port=0", "--user-data-dir=" + tempfile.mkdtemp(), "about:blank"],
                     stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True, start_new_session=True)
try:
    port = None
    for line in p.stderr:
        if "DevTools listening on ws://127.0.0.1:" in line:
            port = int(line.split("127.0.0.1:")[1].split("/")[0]); break
    c = http.client.HTTPConnection("127.0.0.1", port); c.request("GET", "/json")
    pg = [t for t in json.loads(c.getresponse().read()) if t["type"] == "page"][0]
    ws = WS(port, "/devtools/page/" + pg["id"])
    ws.send("Emulation.setEmulatedMedia", {"features": [{"name": "forced-colors", "value": "active"}, {"name": "prefers-color-scheme", "value": "light"}]})
    ws.send("Page.navigate", {"url": "file://" + page}); time.sleep(1)
    for sel in ("#u", "#t"):
        r = ws.send("Runtime.evaluate", {"expression": "getComputedStyle(document.querySelector(%s)).color" % json.dumps(sel), "returnByValue": True})
        print(sel, r.get("result", {}).get("value"))
finally:
    os.killpg(p.pid, signal.SIGTERM)
    p.wait()
