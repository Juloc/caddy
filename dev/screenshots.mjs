#!/usr/bin/env node
// Development only: the pictures of docs/screenshots/ from the demo stack, with headless Chromium and no packages (Node's own WebSocket and fetch, the
// Chrome DevTools protocol). Start it through dev/screenshots.sh, which signs in and sets English.
//   node dev/screenshots.mjs [name ...]      (no name = all; the names are the keys of SHOTS below)
// Environment: BASE_URL (the app), JAR (cookie jar of dev/login.sh), CHROMIUM (browser), OUT (target folder).
import { spawn, execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdtempSync, mkdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const OUT = process.env.OUT || join(root, 'docs', 'screenshots');
const BASE = process.env.BASE_URL || 'http://localhost:8080';
const WIDE = { w: 1440, h: 900, dark: false }, PHONE = { w: 390, h: 844, dark: true };
const cookie = readFileSync(process.env.JAR || '/tmp/caddy-dev-login/jar', 'utf8').split('\n').map((l) => l.replace(/^#HttpOnly_/, '').split('\t')).find((p) => p[5] === 'caddy_sid')?.[6];
if (!cookie) throw new Error('no session cookie: run dev/login.sh first');

// the ids of the made-up rows are read from the pages' own links
const page = async (path) => (await fetch(BASE + path, { headers: { cookie: 'caddy_sid=' + cookie, 'accept-language': 'en' } })).text();
const idAfter = async (path, prefix) => (await page(path)).match(new RegExp(prefix + '([0-9a-f]{8}-[0-9a-f-]{27})'))?.[1];
const domain = await idAfter('/domains', '/domains/');
const grant = await idAfter('/apps', '/apps/');
// name: [view, path]
const SHOTS = {
  'overview-wide-light': [WIDE, '/overview'],
  'routes-wide-light': [WIDE, '/routes'],
  'domain-dns-wide-light': [WIDE, `/domains/${domain}/dns`],
  'protection-wide-light': [WIDE, '/protection'],
  'protection-countries-wide-light': [WIDE, '/protection/countries'],
  'stats-wide-light': [WIDE, '/statistics'],
  'apps-wide-light': [WIDE, `/apps/${grant}`],
  'overview-phone-dark': [PHONE, '/overview'],
  'routes-phone-dark': [PHONE, '/routes'],
};
// the routes list at 375, 1280 and 1440 (light and dark), whole page; and one viewport-only picture scrolled to the bottom (the sidebar stays: it is sticky)
for (const [w, h] of [[375, 812], [1280, 900], [1440, 900]]) for (const dark of [false, true]) SHOTS[`routes-w${w}-${dark ? 'dark' : 'light'}`] = [{ w, h, dark, full: true }, '/routes'];
SHOTS['routes-w1280-scrolled-light'] = [{ w: 1280, h: 900, dark: false, scroll: true }, '/routes'];

// the edit dialog of a route at a small laptop window (1024x768, the footer must stay reachable) and on a phone, viewport only and scrolled to the end
const route = await idAfter('/routes', '/routes/');
SHOTS['route-edit-1024x768-light'] = [{ w: 1024, h: 768, dark: false }, `/routes/${route}`];
SHOTS['route-edit-1024x768-end-light'] = [{ w: 1024, h: 768, dark: false, scroll: true }, `/routes/${route}`];
SHOTS['route-edit-375-end-light'] = [{ w: 375, h: 812, dark: false, scroll: true }, `/routes/${route}`];
// the widget "Proxy status" at the three tile sizes (172 px a cell on a desk; 360 px high for 2x2) and the notifications with a Caddy warning
for (const dark of [false, true]) for (const [size, w, h] of [['1x1', 172, 172], ['2x1', 356, 172], ['2x2', 356, 360]]) SHOTS[`widget-status-${size}-${dark ? 'dark' : 'light'}`] = [{ w, h, dark }, `/widgets/status?size=${size}`];
for (const dark of [false, true]) SHOTS[`notifications-w375-${dark ? 'dark' : 'light'}`] = [{ w: 375, h: 812, dark }, '/notifications'];
SHOTS['notifications-wide-light'] = [{ w: 1440, h: 900, dark: false }, '/notifications'];

const port = 9300 + Math.floor(Math.random() * 500);
const profile = mkdtempSync(join(tmpdir(), 'caddy-shots-'));
const chrome = spawn(process.env.CHROMIUM || 'chromium', ['--headless=new', '--no-sandbox', '--hide-scrollbars', '--disable-gpu', '--force-device-scale-factor=1',
  `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let ws, id = 0; const pending = new Map();
async function connect() {
  for (let i = 0; i < 50 && !ws; i++) {
    try { const v = await (await fetch(`http://127.0.0.1:${port}/json/version`)).json(); ws = new WebSocket(v.webSocketDebuggerUrl); } catch { await sleep(200); }
  }
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = rej; });
  ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { const { res, rej } = pending.get(d.id); pending.delete(d.id); d.error ? rej(new Error(d.error.message)) : res(d.result); } };
}
const send = (method, params = {}, sessionId) => new Promise((res, rej) => { const i = ++id; pending.set(i, { res, rej }); ws.send(JSON.stringify({ id: i, method, params, sessionId })); });
const evalIn = async (s, expr) => (await send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true }, s)).result.value;

async function shoot(name, [view, path]) {
  const { targetId } = await send('Target.createTarget', { url: 'about:blank' });
  const { sessionId: s } = await send('Target.attachToTarget', { targetId, flatten: true });
  await send('Page.enable', {}, s); await send('Runtime.enable', {}, s);
  // a narrow window, not the browser's phone mode (base/LESSONS.md: that mode hid layout shifts)
  await send('Emulation.setDeviceMetricsOverride', { width: view.w, height: view.h, deviceScaleFactor: 1, mobile: false }, s);
  await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: view.dark ? 'dark' : 'light' }] }, s);
  await send('Network.setCookie', { name: 'caddy_sid', value: cookie, url: BASE, httpOnly: true }, s);
  await send('Page.navigate', { url: BASE + path }, s); await sleep(4000);   // the live parts fill in
  const wide = await evalIn(s, 'document.documentElement.scrollWidth - innerWidth');
  if (wide > 0) console.log(`WARNING ${name}: the page is ${wide}px wider than the window`);
  if (view.full) await send('Emulation.setDeviceMetricsOverride', { width: view.w, height: await evalIn(s, 'document.documentElement.scrollHeight'), deviceScaleFactor: 1, mobile: false }, s);
  if (view.open) { await evalIn(s, `document.querySelector(${JSON.stringify(view.open)})?.click()`); await sleep(2500); }   // a dialog opened over the page by its link (the base's DialogHost), as a person opens it
  if (view.probe) console.log(JSON.stringify(await evalIn(s, view.probe)));
  if (view.scroll) { await evalIn(s, '(document.querySelector("main")?.scrollTo?.(0, 1e6), window.scrollTo(0, 1e6), [...document.querySelectorAll("*")].filter((e) => e.scrollHeight > e.clientHeight + 50 && /(auto|scroll)/.test(getComputedStyle(e).overflowY)).forEach((e) => e.scrollTo(0, 1e6)))'); await sleep(500); }
  const { data } = await send('Page.captureScreenshot', { format: 'png' }, s);
  const raw = join(profile, name + '.png'); writeFileSync(raw, Buffer.from(data, 'base64'));
  mkdirSync(OUT, { recursive: true });
  execFileSync('magick', [raw, '-strip', '-define', 'png:compression-level=9', join(OUT, name + '.png')]);   // stripped; a quantized palette showed a stipple in the soft glass areas
  await send('Target.closeTarget', { targetId });
  console.log('wrote', name + '.png');
}

try {
  await connect();
  const want = process.argv.slice(2);
  for (const [name, def] of Object.entries(SHOTS)) if (!want.length || want.includes(name)) await shoot(name, def);
} finally { chrome.kill(); await sleep(500); rmSync(profile, { recursive: true, force: true }); process.exit(0); }
