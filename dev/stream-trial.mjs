// Development only: does an open WebSocket through the test Caddy survive an apply?
// Opens /ticks of the stub upstream (one line per second after the upgrade) twice: over HTTP/1.1 (Upgrade) and over HTTP/2
// (extended CONNECT, RFC 8441, the way Chrome sends a WebSocket to a server that offers it). Apply in the app while it runs;
// at the end it says per stream whether ticks kept coming. Usage: node dev/stream-trial.mjs [host] [seconds]
import tls from 'node:tls';
import http2 from 'node:http2';

const host = process.argv[2] || 'app.example.com', seconds = Number(process.argv[3] || 40);
const port = 18443, t0 = Date.now(), at = () => ((Date.now() - t0) / 1000).toFixed(1) + 's';
const state = {};
const track = (name) => (state[name] = { ticks: 0, last: null, closed: null, note: '' });
const tick = (name, text) => { const s = state[name]; const n = (text.match(/tick \d+/g) || []).length; if (n) { s.ticks += n; s.last = Date.now(); } };

// HTTP/1.1 with Upgrade, as a browser does when the server offers no HTTP/2 WebSockets
track('h1');
const sock = tls.connect({ host: '127.0.0.1', port, servername: host, ALPNProtocols: ['http/1.1'], rejectUnauthorized: false }, () => {
  sock.write(`GET /ticks HTTP/1.1\r\nHost: ${host}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n`);
});
sock.on('data', (d) => { const s = d.toString(); if (s.startsWith('HTTP/')) state.h1.note = s.split('\r\n')[0]; tick('h1', s); });
sock.on('close', () => { state.h1.closed ??= at(); console.log(at(), 'h1 closed'); });
sock.on('error', (e) => console.log(at(), 'h1 error', e.message));

// HTTP/2 extended CONNECT, only if the server says it may (SETTINGS_ENABLE_CONNECT_PROTOCOL)
track('h2');
const session = http2.connect(`https://127.0.0.1:${port}`, { servername: host, rejectUnauthorized: false });
session.on('error', (e) => console.log(at(), 'h2 session error', e.message));
session.on('goaway', (code) => console.log(at(), 'h2 GOAWAY code', code));
session.on('close', () => { state.h2.closed ??= at(); console.log(at(), 'h2 session closed'); });
session.on('remoteSettings', (s) => {
  if (state.h2.note) return;
  state.h2.note = 'enableConnectProtocol=' + !!s.enableConnectProtocol;
  if (!s.enableConnectProtocol) { console.log(at(), 'server offers no HTTP/2 WebSockets: the browser would use HTTP/1.1'); return; }
  const req = session.request({ ':method': 'CONNECT', ':protocol': 'websocket', ':scheme': 'https', ':path': '/ticks', ':authority': host, 'sec-websocket-version': '13' });
  req.on('response', (h) => { state.h2.note += ' status=' + h[':status']; });
  req.on('data', (d) => tick('h2', d.toString()));
  req.on('close', () => { state.h2.closed ??= at(); console.log(at(), 'h2 stream closed, code', req.rstCode); });
  req.on('error', (e) => console.log(at(), 'h2 stream error', e.message));
});

const timer = setInterval(() => console.log(at(), Object.entries(state).map(([k, s]) => `${k}:${s.ticks}${s.closed ? ' CLOSED@' + s.closed : ''}`).join('  ')), 5000);
setTimeout(() => {
  clearInterval(timer);
  for (const [k, s] of Object.entries(state)) {
    const alive = !s.closed && s.last && Date.now() - s.last < 3000;
    console.log(`RESULT ${k}: ${alive ? 'ALIVE' : 'DEAD'} ticks=${s.ticks} closed=${s.closed || '-'} ${s.note}`);
  }
  process.exit(0);
}, seconds * 1000);
