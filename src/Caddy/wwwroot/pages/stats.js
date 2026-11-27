/* Statistics: one card with a big number, soft bars and chips for the kinds of answer; period and host in a glass pill at the bottom edge; ranked lists with bars;
 * a live log that is open only while it is looked at. Phone first; colours only from the kit (accent = answered, grey = redirect, warn = 4xx, danger = 5xx). */
import { t, fmtNumber, fmtDate, locale } from '/base/i18n.js';
import { h, api, segmented, notice, emptyState, icon } from '/base/base.js';

const PERIODS = ['24h', '7d', '30d', '90d', '365d', 'all'];
const KINDS = [['s2', 'ok'], ['s3', 'redirect'], ['s4', 'client'], ['s5', 'server']];

const bytes = (n) => {
  if (n < 1024) return fmtNumber(n) + ' B';
  const units = ['KB', 'MB', 'GB', 'TB']; let v = n / 1024, i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return fmtNumber(v, v < 10 ? 1 : 0) + ' ' + units[i];
};
const compact = (n) => new Intl.NumberFormat(locale(), { notation: 'compact', maximumFractionDigits: n < 10000 ? 1 : 0 }).format(n);
const percent = (r) => fmtNumber(r * 100, r > 0 && r < 0.1 ? 1 : 0) + ' %';

/** The change against the period before: "+12 %" with its direction. good: whether more is better (requests) or worse (errors). */
function change(now, before, { good = null, points = false } = {}) {   // good: null = volume, no judgement (grey); true/false = more is better/worse
  if (before == null || (before === 0 && now === 0)) return null;
  const diff = points ? (now - before) * 100 : before === 0 ? null : (now - before) / before * 100;
  if (diff == null) return h('span', { class: 'delta', text: t('stats.new') });
  if (Math.abs(diff) < 0.5) return h('span', { class: 'delta flat', text: '± 0' + (points ? ' ' + t('stats.pts') : ' %') });
  const cls = good === null ? 'flat' : (diff > 0) === good ? 'up' : 'down';
  return h('span', { class: 'delta ' + cls, text: (diff > 0 ? '+' : '−') + fmtNumber(Math.abs(diff), Math.abs(diff) < 10 ? 1 : 0) + (points ? ' ' + t('stats.pts') : ' %') });
}

/** A size set through the style object: the page's CSP does not allow a style attribute in the markup. */
const sized = (el, prop, value) => { el.style[prop] = value; return el; };
const TYPES = ['all', 'ok', 'redirect', 'client', 'server'];
const KEY = { ok: 's2', redirect: 's3', client: 's4', server: 's5' };
/** What one point counts for the chosen type of answer. */
const amount = (p, type) => type === 'all' ? p.requests : type === 'ok' ? Math.max(0, p.requests - p.s3 - p.s4 - p.s5) : p[KEY[type]];
const totalOf = (tot, type) => type === 'all' ? tot.requests : tot[KEY[type]];

/**
 * One card: a big number, the chips of the kinds of answer under it, soft bars. All kinds are drawn stacked at first; a chip shows one kind only and the number follows it.
 * Over a bar the number shows that bar. Only numbers and locale dates go into the page (SEC-05).
 */
function overview(view, state) {
  const tot = view.totals, prev = view.previous, pts = view.series, n = pts.length;
  const fmt = (d) => fmtDate(d, view.granularity === 'hour' ? { dateStyle: 'short', timeStyle: 'short' } : { dateStyle: 'medium' });
  const num = h('div', { class: 'hero-n' }), label = h('div', { class: 'hero-label muted' }), delta = h('span', { class: 'hero-delta' });
  const bars = h('div', { class: 'bars', role: 'img', 'aria-label': t('stats.chartLabel') });
  const chips = h('div', { class: 'chips' });
  const facts = h('div', { class: 'chips' },
    h('span', { class: 'badge', text: bytes(tot.bytes) }),
    h('span', { class: 'badge', text: `${fmtNumber(tot.pageViews)} ${t('stats.pageViews')}` }),
    h('span', { class: 'badge' + (tot.errorRate >= 0.01 ? ' warn' : ''), text: `${percent(tot.errorRate)} ${t('stats.errorsShort')}` }),
    h('span', { class: 'badge', text: tot.p95Ms == null ? t('stats.p95Slow') : t('stats.p95', { ms: tot.p95Ms }) }));
  const kids = [];
  const rest = () => {
    const type = state.type;
    num.textContent = compact(totalOf(tot, type));
    label.textContent = `${t(type === 'all' ? 'stats.requests' : 'stats.kind.' + type)} · ${t('stats.p.' + state.period)}`;
    delta.replaceChildren(...[prev ? change(totalOf(tot, type), totalOf(prev, type), { good: type === 'client' || type === 'server' ? false : null }) : null].filter(Boolean));
    kids.forEach((k) => k.classList.remove('hot'));
  };
  const show = (i) => {
    num.textContent = fmtNumber(amount(pts[i], state.type)); label.textContent = fmt(new Date(pts[i].at)); delta.replaceChildren();
    kids.forEach((k, j) => k.classList.toggle('hot', j === i));
  };
  const draw = () => {
    const type = state.type, max = Math.max(1, ...pts.map((p) => amount(p, type)));
    kids.length = 0;
    pts.forEach((p) => {
      const parts = type === 'all' ? [['ok', amount(p, 'ok')], ['redirect', p.s3], ['client', p.s4], ['server', p.s5]] : [[type, amount(p, type)]];
      const bar = sized(h('div', { class: 'col' }, parts.map(([k, v]) => v > 0 ? sized(h('i', { class: 'b-' + k }), 'flex', `${v} 1 0`) : null)), 'height', `${(amount(p, type) / max * 100).toFixed(2)}%`);
      kids.push(bar);
    });
    bars.className = 'bars' + (n > 150 ? ' dense' : n > 60 ? ' tight' : '');
    bars.replaceChildren(...kids);
    chips.replaceChildren(...TYPES.map((k) => h('button', { class: 'chip', type: 'button', 'aria-pressed': String(state.type === k),
      text: k === 'all' ? t('stats.kind.all') : `${t('stats.kind.' + k)} ${compact(totalOf(tot, k))}`, onclick: () => { state.type = k; draw(); } })));
    rest();
  };
  const at = (e) => { const r = bars.getBoundingClientRect(); return Math.min(n - 1, Math.max(0, Math.floor((e.clientX - r.left) / r.width * n))); };
  bars.addEventListener('pointermove', (e) => show(at(e)));
  bars.addEventListener('pointerdown', (e) => show(at(e)));
  bars.addEventListener('pointerleave', rest);
  draw();
  return h('section', { class: 'card stack m hero' },
    h('div', null, label, h('div', { class: 'hero-line' }, num, delta)), facts,
    n ? bars : h('p', { class: 'muted', text: t('stats.noData') }),
    n ? h('div', { class: 'chart-x' }, h('span', { text: fmt(new Date(pts[0].at)) }), n > 2 ? h('span', { text: fmt(new Date(pts[Math.floor(n / 2)].at)) }) : null, h('span', { text: fmt(new Date(pts[n - 1].at)) })) : null,
    chips);
}

/** A ranked list: the key, the figure and a bar of its share of the largest. */
function ranked(title, rows, figure, { mono = true } = {}) {
  if (!rows.length) return null;
  const top = Math.max(1, ...rows.map((r) => r.weight));
  return h('section', { class: 'card flush rank-card' }, h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: title })),
    h('ol', { class: 'rank' }, rows.map((r) => h('li', null, sized(h('span', { class: 'rank-bar' }), 'width', `${(r.weight / top * 100).toFixed(1)}%`),
      h('span', { class: 'rank-key' + (mono ? ' mono' : ''), text: r.key }), h('span', { class: 'rank-val', text: figure(r) })))));
}

export async function statsPage(me, { host = '' } = {}) {
  const admin = me.roles.includes('admin');
  const state = { period: '24h', host, type: 'all' };
  const root = h('div', { class: 'page stats' });
  const content = h('div', { class: 'stack l' });
  const { items: hosts } = await api('GET', '/api/stats/hosts');
  let live = null;
  const stopLive = () => { if (live) { live.close(); live = null; } };
  addEventListener('hashchange', stopLive, { once: true });

  // period and host: a glass pill at the bottom edge, always within reach (like the floating bar of the kit)
  const pill = h('div', { class: 'stats-pill', role: 'group', 'aria-label': t('stats.period') },
    h('div', { class: 'seg-scroll' }, segmented({ name: 'period', label: t('stats.period'), value: state.period, options: PERIODS.map((p) => [p, t('stats.p.' + p)]), onchange: (v) => { state.period = v; state.type = 'all'; load(); } })),
    hosts.length > 1 ? h('select', { class: 'select pill-select', 'aria-label': t('stats.host'), onchange: (e) => { state.host = e.target.value; state.type = 'all'; load(); } },
      h('option', { value: '', text: t('stats.allHosts') }), hosts.map((x) => h('option', { value: x, text: x }))) : null);
  const hostSelect = pill.querySelector('select'); if (hostSelect) hostSelect.value = state.host;
  root.append(content, pill);

  const load = async () => {
    const view = await api('GET', `/api/stats?period=${state.period}${state.host ? '&host=' + encodeURIComponent(state.host) : ''}`);
    const reader = admin ? await api('GET', '/api/stats/reader') : null;
    const tot = view.totals;
    const noData = tot.requests === 0;
    content.replaceChildren(...[
      reader && !reader.enabled ? notice(t('stats.off'), 'warn') : null,
      view.condensedEarly ? notice(t('stats.early'), 'warn') : null,
      view.gapAt ? notice(t('stats.gap', { when: fmtDate(view.gapAt) }), 'info') : null,
      noData ? emptyState({ icon: 'activity', title: t('stats.empty.title'), text: t('stats.empty.text') }) : h('div', { class: 'stack l' },
        overview(view, state),
        h('div', { class: 'rank-grid' },
          state.host ? null : ranked(t('stats.hosts'), view.hosts.map((r) => ({ key: r.host, weight: r.requests, ...r })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`, { mono: false }),
          ranked(t('stats.paths'), view.paths.map((r) => ({ ...r, weight: r.requests })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`),
          ranked(t('stats.slowest'), view.slowest.map((r) => ({ ...r, weight: r.millis })), (r) => `${fmtNumber(r.millis)} ms`),
          ranked(t('stats.clients'), view.clients.map((r) => ({ ...r, weight: r.requests })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`)),
        view.topSource === 'daily' ? h('p', { class: 'muted small', text: t('stats.dailyNote') }) : null),
      liveCard(),
      reader ? h('p', { class: 'muted small reader-line', text: t('stats.readerLine', { lines: fmtNumber(reader.meters.lines), size: bytes(reader.sizes.total), ceiling: bytes(reader.ceilingMegabytes * 1048576), days: reader.sizes.level1Days, skipped: fmtNumber(reader.meters.skipped + reader.meters.unparsed) }) }) : null,
    ].filter(Boolean));
  };

  function liveCard() {
    const out = h('ul', { class: 'live' });
    const btn = h('button', { class: 'btn outline', type: 'button' });
    const set = (on) => btn.replaceChildren(icon(on ? 'x' : 'eye'), on ? t('stats.liveClose') : t('stats.liveOpen'));
    set(false);
    const card = h('section', { class: 'card stack s' }, h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: t('stats.live') }), btn), h('p', { class: 'muted small', text: t('stats.liveHint') }), out);
    const close = () => { stopLive(); set(false); };
    btn.addEventListener('click', () => {
      if (live) { close(); return; }
      live = new EventSource('/api/stats/live'); set(true);
      live.onmessage = (m) => {
        const l = JSON.parse(m.data);
        const kind = l.status >= 500 ? 'server' : l.status >= 400 ? 'client' : l.status >= 300 ? 'redirect' : 'ok';
        out.prepend(h('li', { class: 'live-row' }, h('span', { class: 'live-status b-' + kind, text: String(l.status) }), h('span', { class: 'live-req mono', text: `${l.method} ${l.host}${l.path}` }),
          h('span', { class: 'live-meta', text: `${l.ms} ms · ${l.client} · ${new Date(l.at).toLocaleTimeString()}` })));
        while (out.children.length > 200) out.lastChild.remove();
      };
      live.onerror = close;
    });
    document.addEventListener('visibilitychange', () => { if (document.hidden && live) close(); });   // a hidden page costs nothing
    return card;
  }

  await load();
  return { title: t('nav.stats'), body: root };
}
