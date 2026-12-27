// Records what headless Chrome (a black box) reports for a page that reads env(): element rectangles with emulated safe-area insets.
// Usage: node probe.mjs <chrome> <page.html> <out.json> [top right bottom left]
// The page is shown in a 400x300 viewport; the output holds, per element id, [x, y, width, height] from getBoundingClientRect.
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [chrome, page, out] = process.argv.slice(2, 5);
const [top, right, bottom, left] = process.argv.slice(5).map(Number);
const dir = mkdtempSync(join(tmpdir(), 'envprobe-'));
const proc = spawn(chrome, ['--headless=new', '--disable-gpu', '--no-sandbox', '--hide-scrollbars', '--remote-debugging-port=0', '--user-data-dir=' + dir, 'about:blank'], { detached: true, stdio: ['ignore', 'ignore', 'pipe'] });
const url = await new Promise((res, rej) => {
  let buf = '';
  proc.stderr.on('data', d => { buf += d; const m = /DevTools listening on (ws:\/\/\S+)/.exec(buf); if (m) res(m[1]); });
  setTimeout(() => rej(new Error('no devtools')), 20000);
});
const ws = new WebSocket(url);
await new Promise(r => ws.addEventListener('open', r));
let id = 0; const pending = new Map();
ws.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } });
const send = (method, params = {}, sessionId) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params, sessionId })); });
try {
  const { result: { targetId } } = await send('Target.createTarget', { url: 'about:blank' });
  const { result: { sessionId } } = await send('Target.attachToTarget', { targetId, flatten: true });
  const s = (m, p) => send(m, p, sessionId);
  await s('Page.enable');
  await s('Emulation.setDeviceMetricsOverride', { width: 400, height: 300, deviceScaleFactor: 1, mobile: false });
  if (!Number.isNaN(top)) {
    const r = await s('Emulation.setSafeAreaInsetsOverride', { insets: { top, right, bottom, left } });
    if (r.error) throw new Error('setSafeAreaInsetsOverride: ' + JSON.stringify(r.error));
  }
  const html = readFileSync(page, 'utf8');
  await s('Page.navigate', { url: 'about:blank' });
  const { result: { frameTree } } = await s('Page.getFrameTree');
  await s('Page.setDocumentContent', { frameId: frameTree.frame.id, html });
  await new Promise(r => setTimeout(r, 300));
  const expr = `(() => { const o = {}; for (const e of document.querySelectorAll('[id]')) { const r = e.getBoundingClientRect(); o[e.id] = [r.x, r.y, r.width, r.height]; } return { viewport: [innerWidth, innerHeight], elements: o }; })()`;
  const { result } = await s('Runtime.evaluate', { expression: expr, returnByValue: true });
  const data = result.result.value;
  data.browser = (await send('Browser.getVersion')).result.product;
  data.insets = Number.isNaN(top) ? null : { top, right, bottom, left };
  writeFileSync(out, JSON.stringify(data, null, 1));
  console.log(JSON.stringify(data));
} finally {
  ws.close();
  try { process.kill(-proc.pid, 'SIGKILL'); } catch {}
}
process.exit(0);
