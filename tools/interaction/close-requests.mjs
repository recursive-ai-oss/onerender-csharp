// Records what Chrome (a black box) does for close requests on dialogs and popovers: Escape, outside clicks, and the events they fire, in
// order. Each scenario is a page and a list of steps; the answers go to testdata/interaction/chrome/close-requests.json, which the engine's
// tests replay natively and compare against.
// Usage: node close-requests.mjs <chrome-executable> <out.json> [extra chrome flags...]
// Steps: show:#id  modal:#id  popover:#id  hide:#id  esc  click:X,Y  click:#id  prevent:#id  allow:#id
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, existsSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [chrome, out, ...flags] = process.argv.slice(2);

const dlg = (id, attrs = '', inner = '<button>x</button>', style = '') => `<dialog id=${id} ${attrs} style="width:150px;height:80px;${style}">${inner}</dialog>`;
const pop = (id, attrs = 'popover', style = 'width:100px;height:50px') => `<div id=${id} ${attrs} style="${style}">${id}</div>`;
const page = (...parts) => `<!doctype html><html><body style="margin:0"><button id=b style="position:absolute;left:600px;top:500px">b</button>${parts.join('')}</body></html>`;

const scenarios = [];
const add = (name, html, steps) => scenarios.push({ name, html, steps });

// A dialog opened with show(): the closedby attribute decides, and an absent one means no close request.
for (const v of [null, 'none', 'closerequest', 'any', 'bogus']) {
  const attrs = v === null ? '' : `closedby=${v}`;
  add(`show-${v ?? 'default'}-escape`, page(dlg('d1', attrs)), ['show:#d1', 'esc', 'esc']);
  add(`show-${v ?? 'default'}-outside-click`, page(dlg('d1', attrs)), ['show:#d1', 'click:5,300', 'click:#d1 button', 'click:5,300']);
  add(`modal-${v ?? 'default'}-escape`, page(dlg('d1', attrs)), ['modal:#d1', 'esc', 'esc']);
  add(`modal-${v ?? 'default'}-backdrop-click`, page(dlg('d1', attrs)), ['modal:#d1', 'click:#d1 button', 'click:5,300', 'click:5,300']);
}

// A listener that cancels the cancel event keeps the dialog open.
add('modal-cancel-prevented', page(dlg('d1')), ['modal:#d1', 'prevent:#d1', 'esc', 'esc', 'allow:#d1', 'esc']);
add('show-cancel-prevented', page(dlg('d1', 'closedby=closerequest')), ['show:#d1', 'prevent:#d1', 'esc', 'allow:#d1', 'esc']);

// Popovers: auto and hint answer Escape and an outside click, manual neither.
for (const k of ['popover', 'popover=auto', 'popover=hint', 'popover=manual']) {
  const n = k.replace('popover=', '').replace('popover', 'bare');
  add(`popover-${n}-escape`, page(pop('p1', k)), ['popover:#p1', 'esc', 'esc']);
  add(`popover-${n}-outside-click`, page(pop('p1', k)), ['popover:#p1', 'click:#p1', 'click:5,300']);
}

// One stack in the order things opened.
add('popover-then-closerequest-dialog', page(pop('p1'), dlg('d1', 'closedby=closerequest')), ['popover:#p1', 'show:#d1', 'esc', 'esc', 'esc']);
add('closerequest-dialog-then-popover', page(pop('p1'), dlg('d1', 'closedby=closerequest')), ['show:#d1', 'popover:#p1', 'esc', 'esc', 'esc']);
add('popover-then-plain-dialog', page(pop('p1'), dlg('d1')), ['popover:#p1', 'show:#d1', 'esc', 'esc']);
add('plain-dialog-then-popover', page(pop('p1'), dlg('d1')), ['show:#d1', 'popover:#p1', 'esc', 'esc']);
add('popover-then-modal', page(pop('p1'), dlg('d1')), ['popover:#p1', 'modal:#d1', 'esc', 'esc']);
add('modal-then-popover', page(pop('p1'), dlg('d1')), ['modal:#d1', 'popover:#p1', 'esc', 'esc']);
add('modal-none-then-popover', page(pop('p1'), dlg('d1', 'closedby=none')), ['modal:#d1', 'popover:#p1', 'esc', 'esc', 'esc']);
add('modal-with-popover-inside', page(dlg('d1', '', pop('p1', 'popover', 'width:60px;height:30px'))), ['modal:#d1', 'popover:#p1', 'esc', 'esc']);
add('two-closerequest-dialogs', page(dlg('d1', 'closedby=closerequest'), dlg('d2', 'closedby=closerequest')), ['show:#d1', 'show:#d2', 'esc', 'esc', 'esc']);
add('two-any-dialogs-outside-click', page(dlg('d1', 'closedby=any'), dlg('d2', 'closedby=any')), ['show:#d1', 'show:#d2', 'click:5,300', 'click:5,300']);
add('any-dialog-and-popover-outside-click', page(dlg('d1', 'closedby=any'), pop('p1')), ['show:#d1', 'popover:#p1', 'click:5,300', 'click:5,300']);
add('popover-and-any-dialog-outside-click', page(dlg('d1', 'closedby=any'), pop('p1')), ['popover:#p1', 'show:#d1', 'click:5,300', 'click:5,300']);
add('click-inside-lower-any-dialog', page(dlg('d1', 'closedby=any'), dlg('d2', 'closedby=any', '<button>y</button>')), ['show:#d1', 'show:#d2', 'click:#d1 button', 'click:5,300']);
add('modal-any-and-nonmodal-closerequest', page(dlg('d1', 'closedby=any'), dlg('d2', 'closedby=closerequest')), ['modal:#d1', 'show:#d2', 'esc', 'esc']);
add('modal-any-with-nonmodal-any-backdrop', page(dlg('d1', 'closedby=any'), dlg('d2', 'closedby=any')), ['modal:#d1', 'show:#d2', 'click:5,300', 'click:5,300']);

// Hint popovers: a hint closes other hints, an auto popover closes hints, a hint leaves autos alone.
add('hint-then-hint', page(pop('p1', 'popover=hint'), pop('p2', 'popover=hint')), ['popover:#p1', 'popover:#p2', 'esc', 'esc']);
add('auto-then-hint', page(pop('p1'), pop('p2', 'popover=hint')), ['popover:#p1', 'popover:#p2', 'esc', 'esc']);
add('hint-then-auto', page(pop('p1'), pop('p2', 'popover=hint')), ['popover:#p2', 'popover:#p1', 'esc', 'esc']);
add('manual-then-auto', page(pop('p1'), pop('p2', 'popover=manual')), ['popover:#p2', 'popover:#p1', 'esc', 'esc']);
// More mixes: what a click in one layer does to the others, and what opening a dialog does to popovers.
add('lower-any-dialog-click', page(dlg('d1', 'closedby=any'), dlg('d2', 'closedby=any', '<button>y</button>', 'margin-top:200px')), ['show:#d1', 'show:#d2', 'click:#d1 button', 'click:#d2 button', 'click:5,300']);
add('click-popover-above-any-dialog', page(dlg('d1', 'closedby=any'), pop('p1')), ['show:#d1', 'popover:#p1', 'click:#p1', 'click:5,300']);
add('click-dialog-below-popover', page(dlg('d1', 'closedby=any'), pop('p1', 'popover', 'width:100px;height:50px;margin-top:200px')), ['show:#d1', 'popover:#p1', 'click:#d1 button', 'click:5,300']);
add('click-popover-in-modal-any', page(dlg('d1', 'closedby=any', pop('p1', 'popover', 'width:60px;height:30px'))), ['modal:#d1', 'popover:#p1', 'click:#p1', 'click:#d1', 'click:5,300']);
add('any-click-cancel-prevented', page(dlg('d1', 'closedby=any')), ['show:#d1', 'prevent:#d1', 'click:5,300', 'allow:#d1', 'click:5,300']);
add('manual-popover-then-dialog', page(pop('p1', 'popover=manual'), dlg('d1')), ['popover:#p1', 'show:#d1', 'esc']);
add('hint-popover-then-dialog', page(pop('p1', 'popover=hint'), dlg('d1')), ['popover:#p1', 'show:#d1', 'esc']);
add('popover-then-modal-none', page(pop('p1'), dlg('d1', 'closedby=none')), ['popover:#p1', 'modal:#d1', 'esc']);
add('dialog-inside-popover', page(`<div id=p1 popover style="width:300px;height:200px">${dlg('d1', 'closedby=any')}</div>`), ['popover:#p1', 'show:#d1', 'esc', 'esc']);
add('hidden-then-escape', page(pop('p1'), dlg('d1', 'closedby=any')), ['popover:#p1', 'hide:#p1', 'show:#d1', 'hide:#p1', 'esc', 'esc']);

const dir = mkdtempSync(join(tmpdir(), 'cr-'));
const proc = spawn(chrome, ['--headless=new', '--disable-gpu', '--no-first-run', '--hide-scrollbars', '--force-device-scale-factor=1', '--remote-debugging-port=0', `--user-data-dir=${dir}`, '--window-size=800,600', ...flags, 'about:blank'], { stdio: 'ignore', detached: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
try {
  const portFile = join(dir, 'DevToolsActivePort');
  for (let i = 0; i < 200 && !existsSync(portFile); i++) await sleep(100);
  const [port] = readFileSync(portFile, 'utf8').split('\n');
  const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
  const ws = new WebSocket(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((r) => (ws.onopen = r));
  let id = 0;
  const pending = new Map();
  ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { pending.get(d.id)(d); pending.delete(d.id); } };
  const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const ev = async (expr) => {
    const r = (await send('Runtime.evaluate', { expression: expr, returnByValue: true, userGesture: true })).result;
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.text + ' ' + JSON.stringify(r.exceptionDetails.exception?.description));
    return r.result.value;
  };
  await send('Page.enable');
  await send('Emulation.setDeviceMetricsOverride', { width: 800, height: 600, deviceScaleFactor: 1, mobile: false });

  const hook = `(()=>{window.log=[];window.prevent=new Set();
    for (const e of document.querySelectorAll('dialog,[popover]')) for (const t of ['cancel','close','beforetoggle','toggle'])
      e.addEventListener(t, ev => { window.log.push(t + '@' + e.id + (ev.newState ? ':' + ev.newState : '')); if (t === 'cancel' && window.prevent.has(e.id)) ev.preventDefault(); });
    return 0})()`;
  const open = `(()=>[...document.querySelectorAll('dialog,[popover]')].filter(e=>e.tagName==='DIALOG'?e.open:e.matches(':popover-open')).map(e=>e.id).join(' '))()`;
  const rect = (sel) => ev(`(()=>{const r=document.querySelector(${JSON.stringify(sel)}).getBoundingClientRect();return [r.left+r.width/2,r.top+r.height/2]})()`);
  const mouse = async (x, y) => {
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y });
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', buttons: 1, clickCount: 1 });
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', buttons: 0, clickCount: 1 });
  };

  for (const s of scenarios) {
    await send('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(s.html) });
    await sleep(150);
    await ev(hook);
    s.result = [];
    for (const step of s.steps) {
      const [verb, arg] = [step.split(':')[0], step.slice(step.indexOf(':') + 1)];
      await ev('window.log=[]');
      if (verb === 'show') await ev(`document.querySelector('${arg}').show()`);
      else if (verb === 'modal') await ev(`document.querySelector('${arg}').showModal()`);
      else if (verb === 'popover') await ev(`document.querySelector('${arg}').showPopover()`);
      else if (verb === 'hide') await ev(`document.querySelector('${arg}').hidePopover()`);
      else if (verb === 'prevent') await ev(`window.prevent.add('${arg.slice(1)}')`);
      else if (verb === 'allow') await ev(`window.prevent.delete('${arg.slice(1)}')`);
      else if (verb === 'esc') {
        await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
        await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
      } else if (verb === 'click') {
        const [x, y] = arg.startsWith('#') || /[a-z]/i.test(arg) ? await rect(arg) : arg.split(',').map(Number);
        await mouse(x, y);
      }
      await sleep(60);
      const log = await ev('window.log.join(" ")');
      s.result.push({ step, events: log, open: await ev(open) });
    }
    console.log(s.name, JSON.stringify(s.result.map((r) => `${r.step}=>${r.events}|${r.open}`)));
  }
  writeFileSync(out, JSON.stringify({ chrome: (await send('Browser.getVersion')).result.product, scenarios }, null, 1) + '\n');
  ws.close();
} finally {
  try { process.kill(-proc.pid, 'SIGKILL'); } catch { /* already gone */ }
  rmSync(dir, { recursive: true, force: true });
}
process.exit(0);
