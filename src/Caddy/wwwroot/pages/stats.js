/* Statistics: one toolbar, four figures with their change against the period before, one chart of requests by kind of answer, the share of answers, ranked lists with bars,
 * and a live log that is open only while it is looked at. Phone first; colours only from the kit (accent = answered, grey = redirect, warn = 4xx, danger = 5xx). */
import { t, fmtNumber, fmtDate, locale } from '/base/i18n.js';
import { h, svg, api, field, segmented, notice, emptyState, badge, icon } from '/base/base.js';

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

function kpi(label, value, sub, delta, tone) {
  return h('div', { class: 'kpi' + (tone ? ' ' + tone : '') }, h('div', { class: 'kpi-label', text: label }), h('div', { class: 'kpi-value', text: value }),
    h('div', { class: 'kpi-sub' }, delta, h('span', { text: sub })));
}

/** Stacked bars of the answers per hour or day. Only numbers and locale dates go into the markup (SEC-05). */
function chart(points, granularity) {
  if (!points.length) return h('p', { class: 'muted', text: t('stats.noData') });
  const max = Math.max(1, ...points.map((p) => p.requests));
  const w = 600, hgt = 160, n = points.length, step = w / n, bw = Math.max(1, step - (n > 80 ? 0 : 1.5));
  const fmt = (d) => fmtDate(d, granularity === 'hour' ? { dateStyle: 'short', timeStyle: 'short' } : { dateStyle: 'medium' });
  const bars = points.map((p, i) => {
    const parts = [['ok', Math.max(0, p.requests - p.s3 - p.s4 - p.s5)], ['redirect', p.s3], ['client', p.s4], ['server', p.s5]];
    let y = hgt; const x = (i * step).toFixed(2);
    const rects = parts.map(([k, v]) => { const bh = v / max * (hgt - 2); y -= bh; return bh > 0 ? `<rect x="${x}" y="${y.toFixed(2)}" width="${bw.toFixed(2)}" height="${Math.max(bh, 0.6).toFixed(2)}" class="b-${k}"/>` : ''; }).join('');
    return `<g><title>${fmt(new Date(p.at))}: ${fmtNumber(p.requests)} ${t('stats.requests')}, ${fmtNumber(p.s4 + p.s5)} ${t('stats.errorsShort')}</title><rect x="${x}" y="0" width="${step.toFixed(2)}" height="${hgt}" class="hit"/>${rects}</g>`;
  }).join('');
  const grid = [0.25, 0.5, 0.75, 1].map((f) => `<line x1="0" x2="${w}" y1="${(hgt - f * (hgt - 2)).toFixed(1)}" y2="${(hgt - f * (hgt - 2)).toFixed(1)}" class="grid"/>`).join('');
  const mid = new Date(points[Math.floor(n / 2)].at);
  return h('div', { class: 'chart' },
    h('div', { class: 'chart-y' }, h('span', { text: compact(max) }), h('span', { text: compact(Math.round(max / 2)) }), h('span', { text: '0' })),
    h('div', { class: 'chart-plot' }, svg(`<svg viewBox="0 0 ${w} ${hgt}" preserveAspectRatio="none" role="img" aria-label="${t('stats.chartLabel')}">${grid}${bars}</svg>`),
      h('div', { class: 'chart-x' }, h('span', { text: fmt(new Date(points[0].at)) }), n > 2 ? h('span', { text: fmt(mid) }) : null, h('span', { text: fmt(new Date(points[n - 1].at)) }))));
}

/** The answers as one bar of shares, with the number under each kind. */
function shares(tot) {
  const sum = tot.s2 + tot.s3 + tot.s4 + tot.s5; if (!sum) return null;
  return h('div', { class: 'shares' },
    h('div', { class: 'share-bar', role: 'img', 'aria-label': t('stats.shareLabel') }, KINDS.map(([k, name]) => tot[k] ? h('span', { class: 'b-' + name, style: `flex: ${tot[k]}` }) : null)),
    h('ul', { class: 'legend' }, KINDS.map(([k, name]) => h('li', null, h('i', { class: 'dot b-' + name }), h('span', { class: 'legend-name', text: t('stats.kind.' + name) }), h('span', { class: 'legend-n', text: `${fmtNumber(tot[k])} · ${fmtNumber(tot[k] / sum * 100, tot[k] / sum < 0.1 ? 1 : 0)} %` })))));
}

/** A ranked list: the key, the figure and a bar of its share of the largest. */
function ranked(title, rows, figure, { mono = true } = {}) {
  if (!rows.length) return null;
  const top = Math.max(1, ...rows.map((r) => r.weight));
  return h('section', { class: 'card flush rank-card' }, h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: title })),
    h('ol', { class: 'rank' }, rows.map((r) => h('li', null, h('span', { class: 'rank-bar', style: `width: ${(r.weight / top * 100).toFixed(1)}%` }),
      h('span', { class: 'rank-key' + (mono ? ' mono' : ''), text: r.key }), h('span', { class: 'rank-val', text: figure(r) })))));
}

export async function statsPage(me) {
  const admin = me.roles.includes('admin');
  const state = { period: '24h', host: '' };
  const root = h('div', { class: 'page stats stack l' });
  const { items: hosts } = await api('GET', '/api/stats/hosts');
  let live = null;
  const stopLive = () => { if (live) { live.close(); live = null; } };
  addEventListener('hashchange', stopLive, { once: true });

  const load = async () => {
    const view = await api('GET', `/api/stats?period=${state.period}${state.host ? '&host=' + encodeURIComponent(state.host) : ''}`);
    const reader = admin ? await api('GET', '/api/stats/reader') : null;
    const tot = view.totals, prev = view.previous;
    const noData = tot.requests === 0;
    const errTone = tot.errorRate >= 0.05 ? 'danger' : tot.errorRate >= 0.01 ? 'warn' : '';
    const sub = prev ? t('stats.vsPrev') : '';
    const toolbar = h('div', { class: 'stats-bar' },
      h('div', { class: 'seg-scroll' }, segmented({ name: 'period', label: t('stats.period'), value: state.period, options: PERIODS.map((p) => [p, t('stats.p.' + p)]), onchange: (v) => { state.period = v; load(); } })),
      hosts.length > 1 ? field({ label: t('stats.host'), name: 'host', type: 'select', value: state.host, options: [['', t('stats.allHosts')], ...hosts.map((x) => [x, x])] }) : null);
    root.replaceChildren(...[
      toolbar,
      reader && !reader.enabled ? notice(t('stats.off'), 'warn') : null,
      view.condensedEarly ? notice(t('stats.early'), 'warn') : null,
      view.gapAt ? notice(t('stats.gap', { when: fmtDate(view.gapAt) }), 'info') : null,
      noData ? emptyState({ icon: 'activity', title: t('stats.empty.title'), text: t('stats.empty.text') }) : h('div', { class: 'stack l' },
        h('div', { class: 'kpis' },
          kpi(t('stats.requests'), compact(tot.requests), sub, prev && change(tot.requests, prev.requests)),
          kpi(t('stats.pageViews'), compact(tot.pageViews), sub, prev && change(tot.pageViews, prev.pageViews)),
          kpi(t('stats.traffic'), bytes(tot.bytes), sub, prev && change(tot.bytes, prev.bytes)),
          kpi(t('stats.errorRate'), percent(tot.errorRate), tot.p95Ms == null ? t('stats.p95Slow') : t('stats.p95', { ms: tot.p95Ms }), prev && change(tot.errorRate, prev.errorRate, { good: false, points: true }), errTone)),
        h('section', { class: 'card stack s' }, h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: t('stats.requestsOver') }), h('span', { class: 'muted small', text: view.granularity === 'hour' ? t('stats.perHour') : t('stats.perDay') })),
          chart(view.series, view.granularity), shares(tot)),
        h('div', { class: 'rank-grid' },
          state.host ? null : ranked(t('stats.hosts'), view.hosts.map((r) => ({ key: r.host, weight: r.requests, ...r })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`, { mono: false }),
          ranked(t('stats.paths'), view.paths.map((r) => ({ ...r, weight: r.requests })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`),
          ranked(t('stats.slowest'), view.slowest.map((r) => ({ ...r, weight: r.millis })), (r) => `${fmtNumber(r.millis)} ms`),
          ranked(t('stats.clients'), view.clients.map((r) => ({ ...r, weight: r.requests })), (r) => `${compact(r.requests)} · ${bytes(r.bytes)}`)),
        view.topSource === 'daily' ? h('p', { class: 'muted small', text: t('stats.dailyNote') }) : null),
      liveCard(),
      reader ? h('p', { class: 'muted small reader-line', text: t('stats.readerLine', { lines: fmtNumber(reader.meters.lines), size: bytes(reader.sizes.total), ceiling: bytes(reader.ceilingMegabytes * 1048576), days: reader.sizes.level1Days, skipped: fmtNumber(reader.meters.skipped + reader.meters.unparsed) }) }) : null,
    ].filter(Boolean));
    const sel = root.querySelector('select[name=host]');
    if (sel) sel.addEventListener('change', () => { state.host = sel.value; load(); });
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
