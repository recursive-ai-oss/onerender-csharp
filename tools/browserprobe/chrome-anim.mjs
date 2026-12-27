// Chrome side of the animated image comparison: node chrome-anim.mjs <chrome> <out-dir>
// Writes <out-dir>/demo.gif, <out-dir>/chrome-0500.png and chrome-2500.png (the page 0.5 s and 2.5 s after load), and prints how long
// Chrome shows a frame whose file asks for 0, 10, 20, 50 and 100 ms.
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, existsSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const [chrome, outArg] = process.argv.slice(2);
const out = resolve(outArg);
mkdirSync(out, { recursive: true });

// ---- GIF writer: global palette, per-frame delay in centiseconds, variable-width LZW as the GIF89a specification describes.
function lzw(indices, minCode) {
  const clear = 1 << minCode, end = clear + 1;
  const bytes = []; let acc = 0, have = 0;
  const put = (code, width) => { acc |= code << have; have += width; while (have >= 8) { bytes.push(acc & 255); acc >>>= 8; have -= 8; } };
  let width = minCode + 1, next = end + 1, dict = new Map();
  put(clear, width);
  let w = String.fromCharCode(indices[0]);
  const codeOf = (str) => (str.length === 1 ? str.charCodeAt(0) : dict.get(str));
  for (let i = 1; i < indices.length; i++) {
    const c = String.fromCharCode(indices[i]);
    if (dict.has(w + c) || false) { w += c; continue; }
    put(codeOf(w), width);
    dict.set(w + c, next++);
    if (next - 1 === (1 << width) && width < 12) width++;
    if (next >= 4095) { put(clear, width); dict = new Map(); width = minCode + 1; next = end + 1; }
    w = c;
  }
  put(codeOf(w), width); put(end, width);
  if (have > 0) bytes.push(acc & 255);
  return bytes;
}
function gif(w, h, palette, frames, loop) {
  const o = [...Buffer.from('GIF89a'), w & 255, w >> 8, h & 255, h >> 8, 0x80 | 2, 0, 0];
  for (let i = 0; i < 8; i++) o.push(...(palette[i] ?? [0, 0, 0]));
  if (loop >= 0) o.push(0x21, 0xff, 11, ...Buffer.from('NETSCAPE2.0'), 3, 1, loop & 255, loop >> 8, 0);
  for (const f of frames) {
    o.push(0x21, 0xf9, 4, 0, f.delay & 255, f.delay >> 8, 0, 0, 0x2c, 0, 0, 0, 0, w & 255, w >> 8, h & 255, h >> 8, 0, 3);
    const data = lzw(f.pixels, 3);
    for (let i = 0; i < data.length; i += 255) { const n = Math.min(255, data.length - i); o.push(n, ...data.slice(i, i + n)); }
    o.push(0);
  }
  o.push(0x3b);
  return Buffer.from(o);
}
const pal = [[255, 255, 255], [220, 30, 30], [30, 160, 60], [40, 70, 220], [250, 200, 20], [0, 0, 0], [140, 140, 140], [255, 140, 0]];
const W = 96, H = 64;
const scene = (k) => { const px = new Array(W * H).fill(0); for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) {
  const cx = 16 + k * 32, d = (x - cx) ** 2 + (y - 32) ** 2;
  px[y * W + x] = d < 14 * 14 ? 1 + k : (x < 3 || y < 3 || x >= W - 3 || y >= H - 3 ? 5 : (x + y) % 16 < 2 ? 6 : 0); } return px; };
writeFileSync(join(out, 'demo.gif'), gif(W, H, pal, [0, 1, 2].map((k) => ({ pixels: scene(k), delay: 200 })), 0));
const solid = (c) => new Array(64).fill(c);
for (const cs of [0, 1, 2, 3, 4, 5, 10]) writeFileSync(join(out, `d${cs}.gif`), gif(W, H, pal, [{ pixels: scene(0), delay: cs }, { pixels: scene(2), delay: cs }], 0));

writeFileSync(join(out, 'done.gif'), gif(W, H, pal, [0, 1].map((k) => ({ pixels: scene(k), delay: 10 })), 1));
writeFileSync(join(out, 'idle.html'), '<!doctype html><body style="margin:8px"><img src="done.gif" style="display:block"><p>after load</p>');
const dir = mkdtempSync(join(tmpdir(), 'ca-'));
const proc = spawn(chrome, ['--headless=new', '--no-sandbox', '--disable-gpu', '--allow-file-access-from-files', '--remote-debugging-port=0', `--user-data-dir=${dir}`, 'about:blank'], { stdio: 'ignore', detached: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const portFile = join(dir, 'DevToolsActivePort');
for (let i = 0; i < 100 && !existsSync(portFile); i++) await sleep(100);
const [port] = readFileSync(portFile, 'utf8').split('\n');
const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
const ws = new WebSocket(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
await new Promise((r) => (ws.onopen = r));
let id = 0; const pending = new Map(); const waiters = [];
ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { pending.get(d.id)(d); pending.delete(d.id); } else if (d.method) waiters.forEach((w) => w(d)); };
const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const loaded = () => new Promise((r) => { const w = (d) => { if (d.method === 'Page.loadEventFired') { waiters.splice(waiters.indexOf(w), 1); r(); } }; waiters.push(w); });
await send('Page.enable');
await send('Emulation.setDeviceMetricsOverride', { width: 200, height: 120, deviceScaleFactor: 1, mobile: false });

writeFileSync(join(out, 'anim.html'), '<!doctype html><body style="margin:8px;background:#fff;font:14px sans-serif"><img src="demo.gif" style="display:block"><p>after load</p>');
let l = loaded(); await send('Page.navigate', { url: 'file://' + join(out, 'anim.html') }); await l;
const t0 = Date.now();
for (const t of [500, 2500]) {
  await sleep(Math.max(0, t - (Date.now() - t0)));
  const shot = await send('Page.captureScreenshot', { format: 'png' });
  writeFileSync(join(out, `chrome-${String(t).padStart(4, '0')}.png`), Buffer.from(shot.result.data, 'base64'));
  console.log('captured at', Date.now() - t0, 'ms after load');
}

// How long is a frame whose file asks for N centiseconds? Screenshots force frames; count how often the picture changes between them.
for (const c of [2, 3, 4, 5]) {
  if (c === 20) writeFileSync(join(out, 'd20.gif'), gif(W, H, pal, [{ pixels: scene(0), delay: 20 }, { pixels: scene(2), delay: 20 }], 0));
  writeFileSync(join(out, `delay${c}.html`), `<!doctype html><body style="margin:0"><img src="d${c}.gif" style="display:block">`);
  l = loaded(); await send('Page.navigate', { url: 'file://' + join(out, `delay${c}.html`) }); await l;
  let prev = '', changes = 0, shots = 0; const start = Date.now(); const stamps = [];
  while (Date.now() - start < 2000) {
    const d = (await send('Page.captureScreenshot', { format: 'png', clip: { x: 0, y: 0, width: 96, height: 64, scale: 1 } })).result.data;
    shots++;
    if (prev && d !== prev) { changes++; stamps.push(Date.now() - start); }
    prev = d;
  }
  console.log(`file delay ${c * 10} ms: ${changes} picture changes in 2 s over ${shots} screenshots`, stamps.slice(0, 6).join(','));
}
ws.close();
try { process.kill(-proc.pid); } catch {}
process.exit(0);
