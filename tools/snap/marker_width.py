#!/usr/bin/env python3
"""Black-box probe: the width of an inside list marker at several font sizes, read through offsetWidth in headless Chrome ($CHROME)."""
import os, subprocess, sys, tempfile

HTML = """<!doctype html><html><body style="margin:0;font-family:'Liberation Sans'"><div id=out></div><script>
const r=[];for(const t of ['disc','circle','square']){for(const fs of [10,12,14,16,20,24,32,48]){
const o=document.createElement('ol');o.style.cssText='margin:0;padding:0;float:left;clear:left;list-style:'+t+' inside;font-size:'+fs+'px';
o.innerHTML='<li>x</li>';document.body.appendChild(o);const x=document.createElement('span');x.style.cssText='font-size:'+fs+'px;position:absolute';x.textContent='x';document.body.appendChild(x);
r.push(t+' '+fs+' '+(o.offsetWidth-x.offsetWidth));}}
document.getElementById('out').textContent=r.join('|');</script></body></html>"""

with tempfile.NamedTemporaryFile('w', suffix='.html', delete=False) as f:
    f.write(HTML)
out = subprocess.run([os.environ["CHROME"], "--headless=new", "--no-sandbox", "--disable-gpu", "--dump-dom", "file://" + f.name], capture_output=True, text=True, timeout=60).stdout
i = out.index('id="out">') + 9
print(out[i:out.index('</div>', i)].replace('|', '\n'))
