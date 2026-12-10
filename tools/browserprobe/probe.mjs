// Black-box probe of a browser's touch resize: probe.mjs <chrome> <out.json>
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [chrome, out] = process.argv.slice(2);
const dir = mkdtempSync(join(tmpdir(), 'tp-'));
const proc = spawn(chrome, ['--headless=new', '--no-sandbox', '--disable-gpu', '--remote-debugging-port=0', `--user-data-dir=${dir}`, 'about:blank'], { stdio: 'ignore', detached: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let portFile = join(dir, 'DevToolsActivePort');
for (let i = 0; i < 100 && !existsSync(portFile); i++) await sleep(100);
const [port] = readFileSync(portFile, 'utf8').split('\n');
const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
const ws = new WebSocket(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
await new Promise((r) => (ws.onopen = r));
let id = 0;
const pending = new Map();
ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { pending.get(d.id)(d); pending.delete(d.id); } };
const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const ev = async (expr) => (await send('Runtime.evaluate', { expression: expr, returnByValue: true })).result.result.value;

const html = `<!doctype html><meta name=viewport content="width=device-width"><style>
body{margin:0;height:3000px} textarea{position:absolute;left:40px;top:300px;width:200px;height:100px;resize:both;margin:0;box-sizing:border-box}
#d{position:absolute;left:40px;top:600px;width:200px;height:100px;resize:both;overflow:auto;border:1px solid;box-sizing:border-box}
</style><textarea id=t>hello world</textarea><div id=d>box</div><script>
window.log=[];for(const t of ['pointerdown','pointermove','pointerup','pointercancel','touchstart','touchmove','touchend','mousedown','click','selectstart'])document.addEventListener(t,e=>window.log.push(t),{passive:true,capture:true});
</script>`;
await send('Page.enable');
await send('Emulation.setDeviceMetricsOverride', { width: 400, height: 800, deviceScaleFactor: 2, mobile: true });
await send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 });
await send('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(html) });
await sleep(800);

const touch = (type, x, y) => send('Input.dispatchTouchEvent', { type, touchPoints: type === 'touchEnd' ? [] : [{ x, y, radiusX: 1, radiusY: 1, force: 1, id: 1 }] });
const results = [];
const PTS = JSON.parse(process.argv[4] || '[]');
for (const [sel, top] of [['t', 300], ['d', 600]]) {
  for (const [dx, dy] of PTS) {
    {
      {
      await ev(`(()=>{const e=document.getElementById('${sel}');e.style.width='200px';e.style.height='100px';window.scrollTo(0,${top - 150});window.log=[];window.getSelection().removeAllRanges();return 0})()`);
      const r = await ev(`(()=>{const b=document.getElementById('${sel}').getBoundingClientRect();return [b.right,b.bottom]})()`);
      const [rx, ry] = r;
      const sx = rx + dx, sy = ry + dy;
      await touch('touchStart', sx, sy);
      for (let i = 1; i <= 8; i++) { await touch('touchMove', sx + i * 5, sy + i * 4); await sleep(16); }
      await touch('touchEnd');
      await sleep(60);
      const res = await ev(`(()=>{const e=document.getElementById('${sel}');const b=e.getBoundingClientRect();return {w:b.width,h:b.height,scrollY:Math.round(scrollY),sel:String(getSelection()).length,log:[...new Set(window.log)].join(',')}})()`);
      results.push({ el: sel, dx, dy, ...res });
      }
    }
  }
}
writeFileSync(out, JSON.stringify(results, null, 1));
for (const x of results) console.log(x.el, x.dx, x.dy, x.w + 'x' + x.h, x.scrollY, x.log ? 'PAGE:' + x.log : 'grip');
ws.close();
try { process.kill(-proc.pid); } catch {}
process.exit(0);
