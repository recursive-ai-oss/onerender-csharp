// Black-box probe of a browser's audio/video controls menu: media-menu.mjs <chrome> <outdir> [top] [width] [kind]
// Opens the overflow menu and then the playback speed list on a media element placed `top` px down the page, and
// writes the boxes of the user-agent shadow tree (DevTools DOM, pierce) and a screenshot after each step.
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, existsSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [chrome, out, topArg = '8', widthArg = '300', kind = 'audio'] = process.argv.slice(2);
mkdirSync(out, { recursive: true });
const dir = mkdtempSync(join(tmpdir(), 'mm-'));
const proc = spawn(chrome, ['--headless=new', '--no-sandbox', '--disable-gpu', '--force-color-profile=srgb', '--hide-scrollbars', '--font-render-hinting=none', '--disable-lcd-text', '--remote-debugging-port=0', `--user-data-dir=${dir}`, 'about:blank'], { stdio: 'ignore', detached: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
try {
  const portFile = join(dir, 'DevToolsActivePort');
  for (let i = 0; i < 100 && !existsSync(portFile); i++) await sleep(100);
  const [port] = readFileSync(portFile, 'utf8').split('\n');
  const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
  const ws = new WebSocket(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((r) => (ws.onopen = r));
  let id = 0;
  const pending = new Map();
  ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { pending.get(d.id)(d); pending.delete(d.id); } };
  const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });

  // A short silent WAV so the element has a source.
  const n = 8000, buf = Buffer.alloc(44 + n * 2);
  buf.write('RIFF', 0); buf.writeUInt32LE(36 + n * 2, 4); buf.write('WAVEfmt ', 8); buf.writeUInt32LE(16, 16); buf.writeUInt16LE(1, 20); buf.writeUInt16LE(1, 22);
  buf.writeUInt32LE(8000, 24); buf.writeUInt32LE(16000, 28); buf.writeUInt16LE(2, 32); buf.writeUInt16LE(16, 34); buf.write('data', 36); buf.writeUInt32LE(n * 2, 40);
  const src = 'data:audio/wav;base64,' + buf.toString('base64');
  const w = Number(widthArg);
  const html = `<!doctype html><style>body{margin:0;height:1200px;background:#fff}${kind} {position:absolute;left:20px;top:${topArg}px;width:${w}px}</style><${kind} id=m controls src="${src}"></${kind}>`;
  await send('Page.enable'); await send('DOM.enable');
  await send('Emulation.setDeviceMetricsOverride', { width: 600, height: 700, deviceScaleFactor: 1, mobile: false });
  await send('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(html) });
  await sleep(1200);

  async function boxes() {
    const doc = (await send('DOM.getDocument', { depth: -1, pierce: true })).result.root;
    const rows = [];
    async function walk(nd, depth, inShadow) {
      if (nd.nodeType === 1 && inShadow) {
        const attrs = {};
        const a = nd.attributes || [];
        for (let i = 0; i + 1 < a.length; i += 2) attrs[a[i]] = a[i + 1];
        const bm = await send('DOM.getBoxModel', { nodeId: nd.nodeId });
        const q = bm.result && bm.result.model && bm.result.model.border;
        let box = null;
        if (q) box = [q[0], q[1], q[4] - q[0], q[5] - q[1]].map((x) => Math.round(x * 100) / 100);
        rows.push({ depth, tag: nd.localName, pseudo: attrs.pseudo || '', cls: attrs.class || '', id: nd.nodeId, box });
      }
      for (const c of nd.children || []) await walk(c, depth + 1, inShadow);
      for (const s of nd.shadowRoots || []) await walk(s, depth + 1, true);
    }
    await walk(doc, 0, false);
    return rows;
  }
  const click = async (x, y) => {
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y });
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', clickCount: 1 });
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', clickCount: 1 });
    await sleep(500);
  };
  const shot = async (name) => writeFileSync(join(out, name), Buffer.from((await send('Page.captureScreenshot', { format: 'png' })).result.data, 'base64'));
  const center = (b) => [b[0] + b[2] / 2, b[1] + b[3] / 2];
  const dump = (name, rows) => writeFileSync(join(out, name), rows.map((r) => `${' '.repeat(r.depth)}${r.tag} ${r.pseudo || r.cls} ${r.box ? r.box.join(' ') : '-'}`).join('\n'));

  let rows = await boxes();
  dump('closed.txt', rows); await shot('closed.png');
  const overflow = rows.find((r) => r.pseudo.includes('overflow-button') && r.box && r.box[2] > 0);
  if (!overflow) { console.log('no overflow button'); }
  else {
    await click(...center(overflow.box));
    rows = await boxes(); dump('menu.txt', rows); await shot('menu.png');
    const item = rows.find((r) => r.pseudo.includes('playback-speed-button') && r.box && r.box[2] > 0);
    if (item) {
      await click(...center(item.box));
      rows = await boxes(); dump('speed.txt', rows); await shot('speed.png');
    } else console.log('no speed item');
  }
  ws.close();
} finally {
  try { process.kill(-proc.pid); } catch {}
}
process.exit(0);
