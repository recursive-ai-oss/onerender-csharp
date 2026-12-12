// Records the order of composition and input events Chrome fires for an IME composition, driven over the DevTools protocol
// (Input.imeSetComposition, Input.insertText), on a contenteditable host and on a text input. Black-box capture of a released browser.
// Usage: node composition-order.mjs <chrome-executable> <out.json> [--no-sandbox]
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [chrome, out, ...flags] = process.argv.slice(2);
const profile = mkdtempSync(join(process.env.TMPDIR || tmpdir(), 'comp-profile-'));
const child = spawn(chrome, ['--headless=new', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0', `--user-data-dir=${profile}`, ...flags, 'about:blank'],
  { detached: true, stdio: 'ignore' });
const sleep = ms => new Promise(r => setTimeout(r, ms));
let ws;
try {
  let port;
  for (let i = 0; i < 100 && !port; i++) {
    await sleep(100);
    try { port = readFileSync(join(profile, 'DevToolsActivePort'), 'utf8').split('\n')[0]; } catch {}
  }
  const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
  const page = targets.find(t => t.type === 'page');
  ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise(r => ws.addEventListener('open', r));
  let id = 0;
  const pending = new Map();
  const errors = [];
  ws.addEventListener('message', m => {
    const d = JSON.parse(m.data);
    if (d.id && pending.has(d.id)) { pending.get(d.id)(d); pending.delete(d.id); }
    if (d.method === 'Runtime.exceptionThrown') errors.push(JSON.stringify(d.params.exceptionDetails.text));
  });
  const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const ev = async expr => (await send('Runtime.evaluate', { expression: expr, returnByValue: true })).result.result.value;
  await send('Runtime.enable');
  await send('Page.enable');
  const html = `<!DOCTYPE html><body style="margin:0"><div id=ed contenteditable style="width:200px;height:30px">abc</div><input id=inp value="abc" style="width:200px">
<script>
window.log = [];
for (const id of ['ed', 'inp']) {
  const el = document.getElementById(id);
  for (const t of ['compositionstart', 'compositionupdate', 'compositionend', 'beforeinput', 'input', 'keydown', 'keyup', 'keypress'])
    el.addEventListener(t, e => log.push(id + ' ' + t + (e.inputType !== undefined ? ' ' + e.inputType + ' composing=' + e.isComposing + ' cancelable=' + e.cancelable : '') +
      (e.data !== undefined && e.data !== null && !(e instanceof KeyboardEvent) ? ' data=' + JSON.stringify(e.data) : '') + (e.type === 'input' || e.type === 'beforeinput' ? ' value=' + JSON.stringify(id === 'ed' ? el.textContent : el.value) : '')));
}
</script>`;
  await send('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(html) });
  await sleep(500);
  const result = { browser: (await send('Browser.getVersion')).result.product, scenarios: {} };
  async function scenario(name, target, steps) {
    await ev(`log.length = 0; var el = document.getElementById('${target}'); el.focus(); if ('${target}' === 'ed') getSelection().collapse(el.firstChild, 1); else el.setSelectionRange(1, 1); 0`);
    for (const [kind, text] of steps) {
      if (kind === 'set') await send('Input.imeSetComposition', { text, selectionStart: text.length, selectionEnd: text.length });
      else await send('Input.insertText', { text });
      await sleep(80);
    }
    result.scenarios[name] = await ev('log.slice()');
  }
  for (const target of ['ed', 'inp']) {
    await scenario(`${target}-commit`, target, [['set', 'n'], ['set', 'ni'], ['insert', '\u4f60']]);
    await scenario(`${target}-cancel`, target, [['set', 'x'], ['set', '']]);
  }
  result.errors = errors;
  writeFileSync(out, JSON.stringify(result, null, 1) + '\n');
  console.log(JSON.stringify(result, null, 1));
} finally {
  try { ws?.close(); } catch {}
  try { process.kill(-child.pid, 'SIGKILL'); } catch {}
  rmSync(profile, { recursive: true, force: true });
}
