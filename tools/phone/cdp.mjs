// Reads a page in the emulator's Chrome through its DevTools socket: a screen shot of the page and a JSON of every control's box and
// computed style, so the phone theme can be compared number by number. Usage: node cdp.mjs <url> <out-prefix> [focus-selector]
import { writeFileSync } from 'node:fs';
const [url, prefix, focusSel] = process.argv.slice(2);
const port = process.env.DEVTOOLS_PORT;
const sleep = ms => new Promise(r => setTimeout(r, ms));
let targets = [];
for (let i = 0; i < 20 && !targets.length; i++) {
  try { targets = (await (await fetch(`http://127.0.0.1:${port}/json`)).json()).filter(t => t.type === 'page'); } catch { }
  if (!targets.length) await sleep(1000);
}
if (!targets.length) { console.error('no page target'); process.exit(1); }
const ws = new WebSocket(targets[0].webSocketDebuggerUrl);
await new Promise(r => ws.addEventListener('open', r));
let id = 0; const pending = new Map();
ws.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } });
const send = (method, params = {}) => new Promise((r, j) => { const i = ++id; pending.set(i, r); setTimeout(() => { if (pending.delete(i)) j(new Error('timeout ' + method)); }, 40000); ws.send(JSON.stringify({ id: i, method, params })); });
await send('Page.enable');
await send('Page.navigate', { url });
await sleep(4000);
if (focusSel) { await send('Runtime.evaluate', { expression: `document.querySelector(${JSON.stringify(focusSel)}).focus()` }); await sleep(800); }
const props = ['display','boxSizing','width','height','marginTop','marginRight','marginBottom','marginLeft','paddingTop','paddingRight','paddingBottom','paddingLeft','borderTopWidth','borderTopStyle','borderTopColor','borderRightWidth','borderBottomWidth','borderLeftWidth','borderTopLeftRadius','backgroundColor','color','fontFamily','fontSize','fontWeight','appearance','accentColor','colorScheme','outlineStyle','outlineWidth','outlineColor','outlineOffset','boxShadow','cursor','lineHeight','textAlign','minHeight','minWidth','verticalAlign'];
const expr = `(() => { const out = []; const P = ${JSON.stringify(props)};
 for (const el of document.querySelectorAll('input,select,button,textarea,progress,meter')) { const cs = getComputedStyle(el), r = el.getBoundingClientRect();
  const o = { tag: el.tagName.toLowerCase(), type: el.type || '', id: el.id || '', disabled: el.disabled, checked: !!el.checked, rect: [r.x, r.y, r.width, r.height].map(v => Math.round(v * 100) / 100), style: {} };
  for (const p of P) o.style[p] = cs[p]; out.push(o); }
 return JSON.stringify({ dpr: devicePixelRatio, w: innerWidth, h: innerHeight, vv: [visualViewport.width, visualViewport.height], docH: document.documentElement.scrollHeight, ua: navigator.userAgent, controls: out }); })()`;
const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true });
writeFileSync(prefix + '.json', r.result.result.value);
const dim = JSON.parse(r.result.result.value);
// Screen shots of the page one viewport at a time (the viewport override paints tiles twice on the emulator), scrolled by 700 px.
let n = 0;
for (let y = 0; y < dim.docH; y += 700, n++) {
  await send('Runtime.evaluate', { expression: `scrollTo(0, ${y})` });
  await sleep(1200);
  const shot = await send('Page.captureScreenshot', { format: 'png' });
  const sy = await send('Runtime.evaluate', { expression: 'scrollY', returnByValue: true });
  writeFileSync(`${prefix}-${n}.y`, String(sy.result.result.value));
  writeFileSync(`${prefix}-${n}.png`, Buffer.from(shot.result.data, 'base64'));
}
console.log('dpr', dim.dpr, 'viewport', dim.w, 'x', dim.h, 'doc height', dim.docH);
ws.close();
