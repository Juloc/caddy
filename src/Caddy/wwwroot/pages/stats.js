/* Statistics: requests, page views, traffic and errors per host and period, the busiest paths and clients, and a live log that is open only while it is looked at. Phone first. */
import { t, fmtNumber, fmtDate } from '/base/i18n.js';
import { h, svg, api, field, segmented, notice, emptyState, badge, icon } from '/base/base.js';

const PERIODS = ['24h', '7d', '30d', '90d', '365d', 'all'];

const bytes = (n) => {
  if (n < 1024) return fmtNumber(n) + ' B';
  const units = ['KB', 'MB', 'GB', 'TB']; let v = n / 1024, i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return fmtNumber(v, v < 10 ? 1 : 0) + ' ' + units[i];
};
const percent = (r) => fmtNumber(r * 100, r > 0 && r < 0.1 ? 1 : 0) + ' %';

/** Bars of requests per hour or day. Only numbers go into the markup (SEC-05: nothing from a person or a log reaches it). */
function bars(points, granularity) {
  if (!points.length) return h('p', { class: 'muted', text: t('stats.noData') });
  const max = Math.max(1, ...points.map((p) => p.requests));
  const w = 300, hgt = 90, gap = points.length > 60 ? 0 : 1, bw = Math.max(1, w / points.length - gap);
  const rects = points.map((p, i) => {
    const bh = Math.max(p.requests > 0 ? 1 : 0, Math.round((p.requests / max) * (hgt - 4)));
    const eh = Math.min(bh, Math.round((p.errors / max) * (hgt - 4)));
    return `<rect x="${(i * (w / points.length)).toFixed(2)}" y="${hgt - bh}" width="${bw.toFixed(2)}" height="${bh - eh}" class="bar"/>` +
      (eh > 0 ? `<rect x="${(i * (w / points.length)).toFixed(2)}" y="${hgt - eh}" width="${bw.toFixed(2)}" height="${eh}" class="bar-err"/>` : '');
  }).join('');
  const first = new Date(points[0].at), last = new Date(points[points.length - 1].at);
  const label = (d) => fmtDate(d, granularity === 'hour' ? { dateStyle: 'short', timeStyle: 'short' } : { dateStyle: 'medium' });
  return h('figure', { class: 'chart' },
    svg(`<svg viewBox="0 0 ${w} ${hgt}" preserveAspectRatio="none" role="img" aria-label="${t('stats.chartLabel')}">${rects}</svg>`),
    h('figcaption', { class: 'muted chart-axis' }, h('span', { text: label(first) }), h('span', { text: t('stats.max', { n: fmtNumber(max) }) }), h('span', { text: label(last) })));
}

const tile = (value, label) => h('div', { class: 'card stack s' }, h('div', { class: 'big', text: value }), h('div', { class: 'muted', text: label }));

function list(title, rows, sub) {
  if (!rows.length) return null;
  return h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: title }),
    h('ul', { class: 'list' }, rows.map((r) => h('li', null, h('div', { class: 'row' },
      h('div', { class: 'row-main' }, h('span', { class: 'row-title mono', text: r.key ?? r.host }), h('span', { class: 'row-sub', text: sub(r) }))))))); 
}

export async function statsPage(me) {
  const admin = me.roles.includes('admin');
  const state = { period: '24h', host: '' };
  const root = h('div', { class: 'page stack l' });
  const { items: hosts } = await api('GET', '/api/stats/hosts');
  let live = null;
  const stopLive = () => { if (live) { live.close(); live = null; } };
  addEventListener('hashchange', stopLive, { once: true });

  const load = async () => {
    const view = await api('GET', `/api/stats?period=${state.period}${state.host ? '&host=' + encodeURIComponent(state.host) : ''}`);
    const reader = admin ? await api('GET', '/api/stats/reader') : null;
    const noData = view.totals.requests === 0;
    root.replaceChildren(...[
      h('div', { class: 'cluster between' },
        h('div', { class: 'seg-scroll' }, segmented({ name: 'period', label: t('stats.period'), value: state.period, options: PERIODS.map((p) => [p, t('stats.p.' + p)]), onchange: (v) => { state.period = v; load(); } })),
        hosts.length > 1 ? field({ label: t('stats.host'), name: 'host', type: 'select', value: state.host, options: [['', t('stats.allHosts')], ...hosts.map((x) => [x, x])] }) : null),
      reader && !reader.enabled ? notice(t('stats.off'), 'warn') : null,
      view.condensedEarly ? notice(t('stats.early'), 'warn') : null,
      view.gapAt ? notice(t('stats.gap', { when: fmtDate(view.gapAt) }), 'info') : null,
      noData ? emptyState({ icon: 'activity', title: t('stats.empty.title'), text: t('stats.empty.text') }) : h('div', { class: 'stack l' },
        h('div', { class: 'grid3 grid-wide' },
          tile(fmtNumber(view.totals.requests), t('stats.requests')), tile(fmtNumber(view.totals.pageViews), t('stats.pageViews')),
          tile(bytes(view.totals.bytes), t('stats.traffic')), tile(percent(view.totals.errorRate), t('stats.errorRate')),
          tile(view.totals.p95Ms == null ? t('stats.slow') : view.totals.p95Ms + ' ms', t('stats.p95'))),
        bars(view.series, view.granularity),
        h('p', { class: 'muted', text: t('stats.status', { s2: fmtNumber(view.totals.s2), s3: fmtNumber(view.totals.s3), s4: fmtNumber(view.totals.s4), s5: fmtNumber(view.totals.s5) }) }),
        list(t('stats.hosts'), state.host ? [] : view.hosts, (r) => `${fmtNumber(r.requests)} · ${bytes(r.bytes)}`),
        list(t('stats.paths'), view.paths, (r) => `${fmtNumber(r.requests)} · ${bytes(r.bytes)}`),
        list(t('stats.slowest'), view.slowest, (r) => `${r.millis} ms`),
        list(t('stats.clients'), view.clients, (r) => `${fmtNumber(r.requests)} · ${bytes(r.bytes)}`),
        view.topSource === 'daily' ? h('p', { class: 'muted', text: t('stats.dailyNote') }) : null),
      liveCard(),
      reader ? readerCard(reader) : null,
    ].filter(Boolean));
    const sel = root.querySelector('select[name=host]');
    if (sel) sel.addEventListener('change', () => { state.host = sel.value; load(); });
  };

  function liveCard() {
    const out = h('ul', { class: 'list live' });
    const btn = h('button', { class: 'btn outline', type: 'button' }, icon('eye'), t('stats.liveOpen'));
    const card = h('section', { class: 'stack s' }, h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('stats.live') }), btn), h('p', { class: 'muted', text: t('stats.liveHint') }), out);
    const open = () => {
      stopLive();
      live = new EventSource('/api/stats/live');
      btn.replaceChildren(icon('x'), t('stats.liveClose'));
      live.onmessage = (m) => {
        const l = JSON.parse(m.data);
        out.prepend(h('li', null, h('div', { class: 'row' }, h('div', { class: 'row-main' },
          h('span', { class: 'row-title mono', text: `${l.method} ${l.host}${l.path}` }),
          h('span', { class: 'row-sub', text: `${l.status} · ${l.ms} ms · ${l.client} · ${new Date(l.at).toLocaleTimeString()}` })), h('span', { class: 'row-end' }, badge(String(l.status), l.status >= 500 ? 'danger' : l.status >= 400 ? 'warn' : '')))));
        while (out.children.length > 200) out.lastChild.remove();
      };
      live.onerror = () => { stopLive(); btn.replaceChildren(icon('eye'), t('stats.liveOpen')); };
    };
    btn.addEventListener('click', () => { if (live) { stopLive(); btn.replaceChildren(icon('eye'), t('stats.liveOpen')); } else open(); });
    document.addEventListener('visibilitychange', () => { if (document.hidden && live) { stopLive(); btn.replaceChildren(icon('eye'), t('stats.liveOpen')); } });   // a hidden page costs nothing
    return card;
  }

  function readerCard(r) {
    const m = r.meters, s = r.sizes;
    return h('section', { class: 'card stack s' }, h('h2', { class: 'card-title', text: t('stats.reader') }),
      h('dl', { class: 'facts' },
        h('dt', { text: t('stats.rLines') }), h('dd', { text: fmtNumber(m.lines) }),
        h('dt', { text: t('stats.rBusy') }), h('dd', { text: fmtNumber(m.busyMs) + ' ms' }),
        h('dt', { text: t('stats.rSize') }), h('dd', { text: `${bytes(s.total)} / ${bytes(r.ceilingMegabytes * 1048576)}` }),
        h('dt', { text: t('stats.rDays') }), h('dd', { text: fmtNumber(s.level1Days) }),
        h('dt', { text: t('stats.rSkipped') }), h('dd', { text: fmtNumber(m.skipped + m.unparsed) })));
  }

  await load();
  return { title: t('nav.stats'), body: root };
}
