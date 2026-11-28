#!/usr/bin/env node
// Development only: the screenshots of docs/screenshots/ from the demo stack (dev/demo.sh), with headless Chromium and no packages (Node's own WebSocket,
// the Chrome DevTools protocol). Usage:   node dev/screenshots.mjs [name ...]      (no name = all; names are the keys of SHOTS below)
// Needs: the test stack with the demo data up, `dev/login.sh` (a throw-away owner session), /usr/bin/chromium (CHROMIUM=... to change), ImageMagick `magick`.
import http from 'node:http';
import { spawn, execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdtempSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const OUT = join(root, 'docs', 'screenshots');
const REAL = process.env.BASE_URL || 'http://localhost:8080';
const WIDE = { w: 1600, h: 1000, dark: false }, PHONE = { w: 390, h: 844, dark: true, mobile: true };
// name: [view, hash route, steps run after the page is drawn (a click on a tab by its text, a scroll), pause in ms]
const SHOTS = {
  'overview-wide-light': [WIDE, '#/'], 'routes-wide-light': [WIDE, '#/routes'],
  'domain-dns-wide-light': [WIDE, '#/domains', { domain: 'example.com', tab: /DNS/i }],
  'protection-wide-light': [WIDE, '#/protection'], 'protection-lists-wide-light': [WIDE, '#/protection', { tab: /lists|countries/i, scrollTo: 'Block lists' }],
  'stats-wide-light': [WIDE, '#/stats'], 'apps-wide-light': [WIDE, '#/apps', { text: 'Pages' }], 'settings-wide-light': [WIDE, '#/settings'],
  'overview-phone-dark': [PHONE, '#/'], 'routes-phone-dark': [PHONE, '#/routes'],
};

const cookie = readFileSync(process.env.JAR || '/tmp/caddy-dev-login/jar', 'utf8').split('\n').map((l) => l.replace(/^#HttpOnly_/, '').split('\t')).find((p) => p[5] === 'caddy_sid')?.[6];
if (!cookie) throw new Error('no session cookie: run dev/login.sh first');

const port = 9300 + Math.floor(Math.random() * 500);
const profile = mkdtempSync(join(tmpdir(), 'caddy-shots-'));
const chrome = spawn(process.env.CHROMIUM || '/usr/bin/chromium', ['--headless=new', '--no-sandbox', '--hide-scrollbars', '--disable-gpu', '--force-device-scale-factor=1',
  `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let ws, id = 0; const pending = new Map();
async function connect() {
  for (let i = 0; i < 50; i++) {
    try { const v = await (await fetch(`http://127.0.0.1:${port}/json/version`)).json(); ws = new WebSocket(v.webSocketDebuggerUrl); break; } catch { await sleep(200); }
  }
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = rej; });
  ws.onmessage = (m) => { const d = JSON.parse(m.data); if (d.id && pending.has(d.id)) { const { res, rej } = pending.get(d.id); pending.delete(d.id); d.error ? rej(new Error(d.error.message)) : res(d.result); } };
}
const send = (method, params = {}, sessionId) => new Promise((res, rej) => { const i = ++id; pending.set(i, { res, rej }); ws.send(JSON.stringify({ id: i, method, params, sessionId })); });
const evalIn = async (s, expr) => (await send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true }, s)).result.value;

// The demo's certificates come from Caddy's own test authority and live 12 hours, so the app (rightly) calls them "running out". For the pictures they are
// shown as what an ACME certificate is for most of its life: the answers of the API are rewritten on their way to the page, nothing is stored.
function healthy(v, i = 0) {
  if (Array.isArray(v)) return v.map((x, k) => healthy(x, k));
  if (v && typeof v === 'object') {
    if ('notAfter' in v && ['critical', 'warning', 'expired'].includes(v.state)) {
      const days = 58 - (i % 3) * 9, nb = Date.now() - (90 - days) * 864e5;
      v.state = 'ok'; v.daysLeft = days; v.notAfter = new Date(Date.now() + days * 864e5).toISOString(); if (v.notBefore) v.notBefore = new Date(nb).toISOString();
    }
    if ('critical' in v && 'warning' in v && 'missing' in v && typeof v.critical === 'number') { v.critical = 0; v.warning = 0; }
    for (const k of Object.keys(v)) v[k] = healthy(v[k], i);
  }
  return v;
}
let BASE = REAL;
// A small proxy in front of the app does the rewriting (also for the event streams of the live pages); the browser talks to it instead of the app.
function serve() {
  const up = new URL(REAL);
  const server = http.createServer((req, res) => {
    const p = http.request({ host: up.hostname, port: up.port, path: req.url, method: req.method, headers: { ...req.headers, host: up.host, 'accept-encoding': 'identity' } }, (r) => {
      const type = r.headers['content-type'] || '', headers = { ...r.headers }; delete headers['content-length'];
      if (type.includes('text/event-stream')) {
        res.writeHead(r.statusCode, headers); let buf = '';
        r.on('data', (c) => { buf += c; const parts = buf.split('\n'); buf = parts.pop(); for (const l of parts) res.write((l.startsWith('data: ') ? 'data: ' + fix(l.slice(6)) : l) + '\n'); });
        r.on('end', () => res.end());
      } else if (type.includes('json')) {
        const chunks = []; r.on('data', (c) => chunks.push(c)); r.on('end', () => { res.writeHead(r.statusCode, headers); res.end(fix(Buffer.concat(chunks).toString())); });
      } else { res.writeHead(r.statusCode, r.headers); r.pipe(res); }
    });
    req.pipe(p); p.on('error', () => res.destroy());
  });
  return new Promise((ok) => server.listen(0, '127.0.0.1', () => ok(server)));
}
const fix = (text) => { try { return JSON.stringify(healthy(JSON.parse(text))); } catch { return text; } };
async function shoot(name, [view, hash, step]) {
  const { targetId } = await send('Target.createTarget', { url: 'about:blank' });
  const { sessionId: s } = await send('Target.attachToTarget', { targetId, flatten: true });
  await send('Page.enable', {}, s); await send('Runtime.enable', {}, s);
  await send('Emulation.setDeviceMetricsOverride', { width: view.w, height: view.h, deviceScaleFactor: 1, mobile: !!view.mobile }, s);
  await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: view.dark ? 'dark' : 'light' }] }, s);
  await send('Emulation.setLocaleOverride', { locale: 'en-GB' }, s).catch(() => {});
  await send('Network.setCookie', { name: 'caddy_sid', value: cookie, url: BASE, httpOnly: true }, s);
  await send('Page.addScriptToEvaluateOnNewDocument', { source: `try{localStorage.setItem('base.lang','en');localStorage.setItem('base.scheme','${view.dark ? 'dark' : 'light'}');}catch(e){}` }, s);
  await send('Page.navigate', { url: BASE + '/' }, s); await sleep(1500);
  await send('Page.navigate', { url: BASE + '/' + hash }, s); await sleep(1200);
  await evalIn(s, `location.hash=${JSON.stringify(hash)}; 0`); await sleep(2500);
  if (step?.domain) {   // the page of a domain: click its row
    await evalIn(s, `(()=>{const r=[...document.querySelectorAll('tr,a,li')].find(e=>e.textContent.includes(${JSON.stringify(step.domain)})&&e.textContent.length<200); r&&r.click(); return 0})()`); await sleep(2500);
  }
  if (step?.text) {   // click the smallest element with this text (a row that opens)
    await evalIn(s, `(()=>{const e=[...document.querySelectorAll('*')].filter(e=>e.children.length===0&&e.textContent.trim()===${JSON.stringify(step.text)})[0]; e&&e.click(); return 0})()`); await sleep(1500);
  }
  if (step?.tab) {
    await evalIn(s, `(()=>{const re=new RegExp(${JSON.stringify(step.tab.source)},'i'); const b=[...document.querySelectorAll('[role=tab],button,a')].filter(e=>re.test(e.textContent.trim())&&e.textContent.length<40)[0]; b&&b.click(); return 0})()`); await sleep(2500);
  }
  if (step?.scrollTo) {   // a heading, put at the top of the page
    await evalIn(s, `(()=>{const e=[...document.querySelectorAll('h1,h2,h3,h4,strong,div,span')].find(e=>e.children.length===0&&e.textContent.trim()===${JSON.stringify(step.scrollTo)}); e&&(e.style.scrollMarginTop='100px',e.scrollIntoView({block:'start'})); return 0})()`); await sleep(800);
  }
  const { data } = await send('Page.captureScreenshot', { format: 'png' }, s);
  const raw = join(profile, name + '.png'); writeFileSync(raw, Buffer.from(data, 'base64'));
  mkdirSync(OUT, { recursive: true });
  execFileSync('magick', [raw, '-strip', '-colors', '128', '-define', 'png:compression-level=9', join(OUT, name + '.png')]);   // quantized: a few colours in a flat design, a fraction of the size
  await send('Target.closeTarget', { targetId });
  console.log('wrote', name + '.png');
}

try {
  const proxy = process.env.NOFIX ? null : await serve(); if (proxy) BASE = `http://localhost:${proxy.address().port}`;
  await connect();
  const want = process.argv.slice(2);
  for (const [name, def] of Object.entries(SHOTS)) if (!want.length || want.includes(name)) await shoot(name, def);
} finally { chrome.kill(); process.exit(0); }
