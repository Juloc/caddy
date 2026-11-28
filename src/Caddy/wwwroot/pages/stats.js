/* Statistik (REDESIGN, "Statistik"): the filters on top (period tabs, a host picker with search, a chip "Nur host ×"), four number boxes with their change, one stacked area chart,
 * the lists in tabs (Hosts, Pfade, Langsamste, Clients; a click on a host filters the whole page), and the live feed beside (a fifth tab on a phone).
 * Live: /api/live/stats (the reader's numbers) and /api/stats/live (the requests) are open only while the page is visible. Colours come from the tokens only (COLOR-01). */
import { t, fmtNumber, fmtDate, locale } from '/base/i18n.js';
import { h, icon, api, dropdown, confirmDialog, toast, errorText, notice, emptyState, switchField, prefs } from '/base/base.js';
import { tabs, numberBox, numberStrip, chart, liveFeed, flash } from '/base/parts.js';
import { closeBar, flagOf, countryName } from './common.js';
import { liveStream, onPageEnd } from './live.js';

const PERIODS = ['24h', '7d', '30d', '90d', '365d'];
const series = () => [
  { key: 's2', label: t('stats.kind.ok'), color: 'color-mix(in oklab, var(--accent) 72%, var(--accent-ink))' },
  { key: 's3', label: t('stats.kind.redirect'), color: 'color-mix(in oklab, var(--accent) 26%, var(--surface))' },
  { key: 's4', label: t('stats.kind.client'), color: 'color-mix(in oklab, var(--warn) 72%, var(--surface))' },
  { key: 's5', label: t('stats.kind.server'), color: 'var(--danger)' },
];
const bytes = (n) => {
  if (n < 1024) return fmtNumber(n) + ' B';
  const units = ['KB', 'MB', 'GB', 'TB']; let v = n / 1024, i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return fmtNumber(v, v < 10 ? 1 : 0) + ' ' + units[i];
};
const compact = (n) => new Intl.NumberFormat(locale(), { notation: 'compact', maximumFractionDigits: n < 10000 ? 1 : 0 }).format(n);
const percent = (r) => fmtNumber(r * 100, r > 0 && r < 0.1 ? 1 : 0) + ' %';

/** The change against the period before for a number box: "+12 %" with an arrow. bad: more is worse (errors). */
function change(now, before, { bad = false, points = false } = {}) {
  if (before == null || (before === 0 && now === 0)) return undefined;
  const diff = points ? (now - before) * 100 : before === 0 ? null : ((now - before) / before) * 100;
  if (diff == null) return { text: t('stats.new'), dir: 'flat' };
  if (Math.abs(diff) < 0.5) return { text: '± 0', dir: 'flat' };
  return { text: (diff > 0 ? '+' : '−') + fmtNumber(Math.abs(diff), Math.abs(diff) < 10 ? 1 : 0) + (points ? ' ' + t('stats.pts') : ' %'), dir: diff > 0 ? 'up' : 'down', tone: bad ? (diff > 0 ? 'danger' : 'ok') : '' };
}
const kindOf = (s) => (s >= 500 ? 'danger' : s >= 400 ? 'warn' : s >= 300 ? 'muted' : 'ok');

export async function statsPage(me, { host = '' } = {}) {
  closeBar();
  const state = { period: '24h', host, hideOwn: prefs.get('stats.hideOwn', true) !== false && prefs.get('stats.hideOwn', true) !== 'false' };   // "hide my requests": on unless the person turned it off
  const { items: hostNames } = await api('GET', '/api/stats/hosts');
  let counts = new Map(), view = null, listTab = 'hosts';
  const root = h('div', { class: 'page wide stack st-page' });
  const body = h('div', { class: 'st-main stack' });
  const aside = h('aside', { class: 'st-aside' });
  const phone = matchMedia('(max-width: 1099px)');
  const columns = matchMedia('(min-width: 1500px)');   // wide: the four lists stand side by side, each with its title; narrower: tabs

  /* ----- the live feed (the same element sits beside the page, or in the fifth tab on a phone) ----- */
  const feed = liveFeed({ title: t('stats.live'), label: t('stats.live'), max: 60 });
  let source = null;
  const feedRow = (l) => {
    if (state.host && l.host.toLowerCase() !== state.host.toLowerCase()) return;
    if (state.hideOwn && l.own) return;
    feed.add({ tone: kindOf(l.status), dotLabel: String(l.status), time: new Date(l.at).toLocaleTimeString(locale(), { hour: '2-digit', minute: '2-digit', second: '2-digit' }),
      title: h('span', { class: 'st-req' }, h('span', { class: 'st-method', text: l.method }), h('b', { text: l.host }), h('span', { class: 'mono', text: l.path })),
      meta: `${l.status} · ${l.client}${l.country ? ' ' + flagOf(l.country) + ' ' + l.country : ''} · ${l.ms} ms` });
  };
  const openFeed = () => { if (source || document.hidden) return; source = new EventSource('/api/stats/live'); source.onmessage = (m) => feedRow(JSON.parse(m.data)); source.onerror = () => { closeFeed(); setTimeout(openFeed, 5000); }; };
  const closeFeed = () => { if (source) { source.close(); source = null; } };
  const vis = () => (document.hidden ? closeFeed() : openFeed());
  document.addEventListener('visibilitychange', vis);
  onPageEnd(() => { closeFeed(); document.removeEventListener('visibilitychange', vis); });
  openFeed();

  /* ----- filters ----- */
  const periodTabs = tabs({ label: t('stats.period'), size: 's', value: state.period, items: PERIODS.map((p) => ({ value: p, label: t('stats.p.' + p) })), onchange: (v) => { state.period = v; load(); } });
  const hostSlot = h('span', { class: 'st-host' });
  const chipSlot = h('span', { class: 'st-chip-slot' });
  const hostOptions = () => [['', t('stats.allHosts')], ...[...new Set([...hostNames, ...(state.host ? [state.host] : [])])].map((n) => [n, counts.has(n) ? `${n}  ·  ${compact(counts.get(n))}` : n])];
  function drawHost() {
    const dd = dropdown({ name: 'host', value: state.host, options: hostOptions(), label: t('stats.host'), search: true, onchange: (v) => setHost(v) });
    dd.classList.add('st-dd');
    hostSlot.replaceChildren(dd);
    chipSlot.replaceChildren(...(state.host ? [h('button', { class: 'st-hostchip', type: 'button', onclick: () => setHost(''), 'aria-label': t('stats.clearHost') }, t('stats.onlyHost', { host: state.host }), icon('x'))] : []));
  }
  function setHost(v) {
    if (v === state.host) return;
    state.host = v; try { history.replaceState(null, '', '#/stats' + (v ? '/' + encodeURIComponent(v) : '')); } catch { /* the address bar is a convenience */ }
    feed.clear(); drawHost(); load();
  }
  const ownSwitch = switchField({ label: t('stats.hideOwn'), name: 'hideOwn', checked: state.hideOwn, onchange: async (e) => {
    const on = e.currentTarget.checked; state.hideOwn = on;
    prefs.set('stats.hideOwn', on).catch((err) => toast(errorText(err), { kind: 'danger' }));
    closeFeed(); feed.clear(); openFeed(); load();
  } });
  ownSwitch.classList.add('st-own');
  const filters = h('div', { class: 'rt-bar st-filters' }, chipSlot, periodTabs, hostSlot, ownSwitch);

  /* ----- numbers, chart ----- */
  let boxes = h('div');
  const area = chart({ title: t('stats.perHour'), series: series(), data: [], height: 200 });
  const chartData = (v) => v.series.map((p) => {
    const d = new Date(p.at), hour = v.granularity === 'hour';
    return { label: hour ? (v.period === '24h' ? d.toLocaleTimeString(locale(), { hour: '2-digit', minute: '2-digit' }) : d.toLocaleDateString(locale(), { day: 'numeric', month: 'short' })) : d.toLocaleDateString(locale(), { day: 'numeric', month: 'short' }),
      title: fmtDate(d, hour ? { dateStyle: 'medium', timeStyle: 'short' } : { dateStyle: 'medium' }), s2: Math.max(0, p.requests - p.s3 - p.s4 - p.s5), s3: p.s3, s4: p.s4, s5: p.s5 };
  });

  /* ----- lists ----- */
  const listPane = h('div', { class: 'st-list' });
  const bar = (share) => { const i = h('i'); i.style.width = Math.max(2, share * 100).toFixed(1) + '%'; return h('span', { class: 'st-share' }, i); };
  const rank = (rows) => (rows.length ? h('ol', { class: 'st-rank' }, rows.map((r, i) => {
    // a path comes with its host in front of it: notes.example.com/api/x (a list made before the host was kept has the path only)
    const label = r.host ? h('span', { class: 'mono st-hostpath' }, h('span', { class: 'st-pathhost', text: r.host }), r.name) : h('span', { class: r.mono ? 'mono' : 'st-hostname', text: r.name });
    const main = h(r.onClick ? 'button' : 'div', { class: 'st-rank-main' + (r.onClick ? ' click' : ''), type: r.onClick ? 'button' : null, onclick: r.onClick }, h('span', { class: 'st-n', text: String(i + 1) }),
      h('span', { class: 'st-name' }, label, r.sub ? h('span', { class: 'st-sub', text: r.sub }) : null, bar(r.share)));
    return h('li', { class: 'st-row' + (r.active ? ' on' : '') }, main, h('span', { class: 'st-num', text: r.num }), r.second || null);
  })) : h('p', { class: 'st-none', text: t('stats.noData') }));
  const clientBlock = (addr) => h('button', { class: 'btn mini quiet', type: 'button', onclick: async () => {
    if (!await confirmDialog({ title: t('prot.new'), text: t('stats.blockText', { address: addr }), confirmLabel: t('prot.block') })) return;
    try { await api('POST', '/api/blocks', { address: addr, reason: t('stats.blockReason'), minutes: 60 }); toast(t('prot.blocked'), { kind: 'ok' }); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  } }, t('prot.block'));
  const listFor = (key, v) => {
    const top = (rows, f) => Math.max(1, ...rows.map(f));
    if (key === 'hosts') { const m = top(v.hosts, (r) => r.requests); return rank(v.hosts.map((r) => ({ name: r.host, num: compact(r.requests), share: r.requests / m, active: state.host === r.host, onClick: () => setHost(state.host === r.host ? '' : r.host), second: h('span', { class: 'st-two', text: bytes(r.bytes) }) }))); }
    const ofHost = (r) => (r.host ? { host: r.host, active: state.host === r.host, onClick: () => setHost(state.host === r.host ? '' : r.host) } : {});   // a click on the host of a path filters the page to it
    if (key === 'paths') { const m = top(v.paths, (r) => r.requests); return rank(v.paths.map((r) => ({ name: r.key, mono: true, num: compact(r.requests), share: r.requests / m, ...ofHost(r), second: h('span', { class: 'st-two', text: bytes(r.bytes) }) }))); }
    if (key === 'slowest') { const m = top(v.slowest, (r) => r.millis); return rank(v.slowest.map((r) => ({ name: r.key, mono: true, num: fmtNumber(r.millis) + ' ms', share: r.millis / m, ...ofHost(r), second: h('span', { class: 'st-two', text: bytes(r.bytes) }) }))); }
    const m = top(v.clients, (r) => r.requests);
    return rank(v.clients.map((r) => ({ name: r.key, mono: true, sub: r.country ? `${flagOf(r.country)} ${countryName(r.country)}` : null, num: compact(r.requests), share: r.requests / m, second: clientBlock(r.key) })));
  };
  const tabItems = () => [{ value: 'hosts', label: t('stats.hosts') }, { value: 'paths', label: t('stats.paths') }, { value: 'slowest', label: t('stats.slowest') }, { value: 'clients', label: t('stats.clients') }, ...(phone.matches ? [{ value: 'live', label: t('stats.live') }] : [])];
  const tabSlot = h('div', { class: 'st-tabs' });
  function drawLists() {
    if (columns.matches && !phone.matches) {
      tabSlot.replaceChildren();
      listPane.replaceChildren(h('div', { class: 'st-cols' }, ['hosts', 'paths', 'slowest', 'clients'].map((k) => h('section', { class: 'st-colbox' }, h('h3', { class: 'st-coltitle', text: t('stats.' + k) }), view ? listFor(k, view) : ''))), topNote());
      aside.replaceChildren(feed.el);
      return;
    }
    if (listTab === 'live' && !phone.matches) listTab = 'hosts';
    tabSlot.replaceChildren(tabs({ label: t('stats.lists'), value: listTab, items: tabItems(), onchange: (v) => { listTab = v; drawLists(); } }));
    if (listTab === 'live') { listPane.replaceChildren(feed.el); aside.replaceChildren(); return; }
    listPane.replaceChildren(view ? listFor(listTab, view) : '', ...(listTab === 'paths' || listTab === 'slowest' ? [topNote()] : []));
    aside.replaceChildren(feed.el);
  }
  // over more than a week each finished day keeps only its 20 busiest paths: say so under the lists
  const topNote = () => (view && view.topSource === 'daily' ? h('p', { class: 'st-note', text: t('stats.topDaily') }) : '');
  phone.addEventListener('change', drawLists); columns.addEventListener('change', drawLists);
  onPageEnd(() => { phone.removeEventListener('change', drawLists); columns.removeEventListener('change', drawLists); });

  const readerLine = h('p', { class: 'st-reader' });
  const notices = h('div', { class: 'stack s' });

  /* ----- loading ----- */
  let token = 0;
  async function load() {
    const mine = ++token, q = (host) => `/api/stats?period=${state.period}&hideOwn=${state.hideOwn}${host ? '&host=' + encodeURIComponent(host) : ''}`;
    const [v, all, reader] = await Promise.all([api('GET', q(state.host)), state.host ? api('GET', q('')) : null, api('GET', '/api/stats/reader').catch(() => null)]);
    if (mine !== token) return;
    view = v;
    counts = new Map((all || v).hosts.map((r) => [r.host, r.requests]));
    const tot = v.totals, prev = v.previous;
    boxes.replaceWith(boxes = numberStrip([
      numberBox({ icon: 'activity', value: tot.requests, label: t('stats.requests'), change: prev ? change(tot.requests, prev.requests) : undefined }),
      numberBox({ icon: 'file', value: tot.pageViews, label: t('stats.pageViews'), change: prev ? change(tot.pageViews, prev.pageViews) : undefined }),
      numberBox({ icon: 'download', value: bytes(tot.bytes), label: t('stats.traffic'), change: prev ? change(tot.bytes, prev.bytes) : undefined }),
      numberBox({ icon: 'alert', value: percent(tot.errorRate), label: tot.p95Ms == null ? t('stats.errorsShort') : `${t('stats.errorsShort')} · ${t('stats.p95', { ms: tot.p95Ms })}`, change: prev ? change(tot.errorRate, prev.errorRate, { bad: true, points: true }) : undefined }),
    ], t('stats.title')));
    area.el.querySelector('.ch-head b').textContent = t(v.granularity === 'day' ? 'stats.perDay' : 'stats.perHour');
    area.update(chartData(v));
    notices.replaceChildren(...[reader && !reader.enabled ? notice(t('stats.off'), 'warn') : null, v.condensedEarly ? notice(t('stats.early'), 'warn') : null, v.gapAt ? notice(t('stats.gap', { when: fmtDate(v.gapAt) }), 'info') : null,
      state.hideOwn && v.ownSince && v.series.length && new Date(v.series[0].at) < new Date(v.ownSince) ? notice(t('stats.ownSince', { when: fmtDate(v.ownSince) }), 'info') : null].filter(Boolean));
    drawHost(); drawLists();
    readerLine.textContent = reader ? t('stats.readerLine', { lines: fmtNumber(reader.meters.lines), size: bytes(reader.sizes.total), ceiling: bytes(reader.ceilingMegabytes * 1048576), days: reader.sizes.level1Days, skipped: fmtNumber(reader.meters.skipped + reader.meters.unparsed) }) : '';
  }
  // the numbers of today change with the traffic: while the day is shown, the view is read again at most every 15 s after a change
  let lastRequests, refreshTimer = 0;
  liveStream('/api/live/stats' + (state.host ? '?host=' + encodeURIComponent(state.host) : ''), (s, keys, snap) => {
    const n = s.today && s.today.requests;
    if (!snap && keys.includes('today') && n !== lastRequests && state.period === '24h' && !refreshTimer) refreshTimer = setTimeout(() => { refreshTimer = 0; load().catch(() => {}); }, 15000);
    lastRequests = n;
  });
  onPageEnd(() => clearTimeout(refreshTimer));

  await load();
  const empty = view.totals.requests === 0 && !state.host && state.period === '24h' && !view.hosts.length;
  body.append(notices, boxes, area.el, h('div', { class: 'st-lists' }, tabSlot, listPane), readerLine);
  root.append(filters, empty ? emptyState({ icon: 'activity', title: t('stats.empty.title'), text: t(state.hideOwn ? 'stats.empty.own' : 'stats.empty.text') }) : h('div', { class: 'st-grid' }, body, aside));
  return { title: '', body: root };
}
