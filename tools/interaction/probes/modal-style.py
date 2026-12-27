#!/usr/bin/env python3
"""Prints Chrome's computed style of the dialog and its ::backdrop in modal-default.html. Usage: modal-style.py <page.html> (needs google-chrome)."""
import http.client, json, os, signal, subprocess, sys, tempfile, time
here = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(here, "..", "..", "forms", "shot-page.py")).read().split("\ndef main()")[0]
ns = {}
exec(compile(src, "shot-page", "exec"), ns)
prof = tempfile.mkdtemp()
p = subprocess.Popen([os.environ.get("CHROME", "google-chrome"), "--headless=new", "--no-sandbox", "--disable-gpu", "--remote-debugging-port=0", "--user-data-dir=" + prof, "about:blank"],
                     stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True, start_new_session=True)
try:
    port = None
    for line in p.stderr:
        if "DevTools listening on ws://127.0.0.1:" in line:
            port = int(line.split("127.0.0.1:")[1].split("/")[0]); break
    c = http.client.HTTPConnection("127.0.0.1", port); c.request("GET", "/json")
    pg = [t for t in json.loads(c.getresponse().read()) if t["type"] == "page"][0]
    ws = ns["WS"](port, "/devtools/page/" + pg["id"])
    ws.send("Page.navigate", {"url": "file://" + os.path.abspath(sys.argv[1])}); time.sleep(1)
    js = """(()=>{const d=document.getElementById('d');const o={};for(const [n,pe] of [['dialog',null],['backdrop','::backdrop']]){const s=getComputedStyle(d,pe);o[n]={};
      for(const k of ['display','position','borderTopStyle','borderTopWidth','borderTopColor','borderBottomColor','borderTopLeftRadius','boxShadow','outline','backgroundColor','color','padding','margin','inset','width','height','zIndex','overflow','opacity','pointerEvents'])o[n][k]=s[k];}
      o.rect=JSON.stringify(d.getBoundingClientRect());return JSON.stringify(o,null,1)})()"""
    r = ws.send("Runtime.evaluate", {"expression": js, "returnByValue": True})
    print(r["result"]["value"])
finally:
    os.killpg(p.pid, signal.SIGTERM); p.wait()
