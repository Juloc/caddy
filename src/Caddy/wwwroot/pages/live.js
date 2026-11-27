/* The one live stream of the open, visible app (/api/live/overview): a snapshot once, then only the keys that changed (ARCHITECTURE.md, "Live streams").
 * Pages ask for what they show through onLive(); a page's listeners go when the page is left (clearPage). While the tab is hidden nothing is open (CPU budget).
 * The state is kept here, so a page that opens late gets what is known at once. */
import { navBadge } from '/base/base.js';

let state = {}, source = null, retry = 0, retryTimer = 0;
const always = new Set(), pageOnly = new Set();

export const liveState = () => state;

/** fn(state, changedKeys, snapshot) is called after every event. Returns a function that stops it. */
export function onLive(fn, { page = true } = {}) {
  const set = page ? pageOnly : always;
  set.add(fn);
  return () => set.delete(fn);
}
const enders = new Set();
/** Something to do when the page is left (a timer): fn runs once, at the next page. */
export function onPageEnd(fn) { enders.add(fn); }
export function clearPage() { pageOnly.clear(); for (const fn of [...enders]) { enders.delete(fn); try { fn(); } catch (e) { console.error(e); } } }

function deliver(keys, snapshot) {
  for (const fn of [...always, ...pageOnly]) { try { fn(state, keys, snapshot); } catch (e) { console.error(e); } }
}

function open() {
  if (source || document.hidden) return;
  source = new EventSource('/api/live/overview');
  source.addEventListener('snapshot', (e) => { retry = 0; state = JSON.parse(e.data); deliver(Object.keys(state), true); });
  source.addEventListener('change', (e) => { const d = JSON.parse(e.data); state = { ...state, ...d }; deliver(Object.keys(d), false); });
  // the end of a stream (10 minutes) or a lost connection: a visible page opens a new one
  source.addEventListener('end', () => { close(); open(); });
  source.onerror = () => { close(); clearTimeout(retryTimer); retryTimer = setTimeout(open, Math.min(30000, 1000 * 2 ** retry++)); };
}
function close() { if (source) { source.close(); source = null; } }

export function startLive() {
  document.addEventListener('visibilitychange', () => { if (document.hidden) { close(); clearTimeout(retryTimer); } else open(); });
  open();
}

/** The dots of the menu for events on other pages: a new block on Schutz, a certificate or DDNS in trouble on Domains. */
export function watchMenu() {
  let lastBlock;
  const clearHere = () => { if (location.hash.startsWith('#/protection')) navBadge('/protection', false); };
  addEventListener('hashchange', clearHere);
  onLive((s, keys, snapshot) => {
    const p = s.protection;
    if (p && keys.includes('protection')) {
      const id = p.lastBlocks && p.lastBlocks[0] ? p.lastBlocks[0].id : null;
      if (!snapshot && lastBlock !== undefined && id && id !== lastBlock && !location.hash.startsWith('#/protection')) navBadge('/protection', true);
      lastBlock = id;
    }
    const st = s.proxy && s.proxy.status;
    if (st && keys.includes('proxy')) {
      const c = st.certificates || {};
      const n = (c.critical || 0) + (c.warning || 0) + (st.ddnsTrouble ? 1 : 0);
      navBadge('/domains', c.critical || st.ddnsTrouble ? '!' : n);
    }
  }, { page: false });
}

/** Resolves with the state as soon as the first snapshot is there (at once when it already is), or with what is known after `ms`. */
export function whenLive(ms = 2000) {
  if (state.proxy) return Promise.resolve(state);
  return new Promise((resolve) => {
    const timer = setTimeout(() => { off(); resolve(state); }, ms);
    const off = onLive(() => { if (state.proxy) { clearTimeout(timer); off(); resolve(state); } }, { page: false });
  });
}

/**
 * A stream of its own for one page (/api/live/protection, /api/live/stats): the same events as the overview stream (a snapshot, then only the changed keys), open while the page
 * is visible and closed when it is hidden or left. fn(state, changedKeys, isSnapshot) runs after every event. Returns { ready, state() }: ready resolves with the first snapshot.
 */
export function liveStream(url, fn) {
  let source = null, state = {}, retry = 0, timer = 0, dead = false, first;
  const ready = new Promise((resolve) => { first = resolve; });
  const deliver = (keys, snap) => { try { fn(state, keys, snap); } catch (e) { console.error(e); } if (snap) first(state); };
  const close = () => { if (source) { source.close(); source = null; } };
  function open() {
    if (source || dead || document.hidden) return;
    source = new EventSource(url);
    source.addEventListener('snapshot', (e) => { retry = 0; state = JSON.parse(e.data); deliver(Object.keys(state), true); });
    source.addEventListener('change', (e) => { const d = JSON.parse(e.data); state = { ...state, ...d }; deliver(Object.keys(d), false); });
    source.addEventListener('end', () => { close(); open(); });
    source.onerror = () => { close(); clearTimeout(timer); if (!dead) timer = setTimeout(open, Math.min(30000, 1000 * 2 ** retry++)); };
  }
  const visible = () => { if (document.hidden) { close(); clearTimeout(timer); } else open(); };
  document.addEventListener('visibilitychange', visible);
  onPageEnd(() => { dead = true; close(); clearTimeout(timer); document.removeEventListener('visibilitychange', visible); });
  open();
  return { ready, state: () => state };
}
