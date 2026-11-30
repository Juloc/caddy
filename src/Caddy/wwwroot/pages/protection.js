/* Schutz (REDESIGN, "Schutz"): the span on top (today, 7, 30 or 90 days, like Statistik), four number boxes, one explained chart (refused requests: today per hour, a span per day), five tabs (Sperren, Vorschläge, Ereignisse, Regeln, Ausnahmen).
 * Every rule is a sentence whose numbers change in place; a click on the row opens the big dialog. Live through /api/live/protection: the stream changes only the numbers and rows
 * that changed, nothing is rebuilt under the pointer. */
import { t, fmtAgo, fmtDate, fmtNumber, hasKey, locale } from '/base/i18n.js';
import { h, icon, api, field, segmented, choiceTiles, dropdown, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, errorText, ApiError, notice, emptyState } from '/base/base.js';
import { table, tabs, numberBox, numberStrip, chart, flash, meter } from '/base/parts.js';
import { mainBar, closeBar, fmtTime, countryTag, dayLabel } from './common.js';
import { shieldPane } from './shield.js';
import { liveStream, onPageEnd } from './live.js';

/** The rules: key (the setting names use it), icon, and the numbers of its sentence: [name, setting key, default, min, max]. */
const RULES = [
  { key: 'limiter', icon: 'bolt', on: 'guard.enabled', fields: [['requests', 'guard.requests', 300, 120, 100000], ['window', 'guard.window', '1m'], ['burst', 'guard.burst', 60, 30, 100000]] },
  { key: 'rate', icon: 'activity', on: 'protection.rate.enabled', fields: [['perMinute', 'protection.rate.perMinute', 400, 60, 100000], ['minutes', 'protection.rate.minutes', 3, 2, 10]] },
  { key: 'errors', icon: 'alert', on: 'protection.errors.enabled', fields: [['minRequests', 'protection.errors.minRequests', 40, 20, 10000], ['percent', 'protection.errors.percent', 80, 50, 100]] },
  { key: 'scanner', icon: 'search', on: 'protection.scanner.enabled', fields: [['hits', 'protection.scanner.hits', 5, 3, 1000]] },
  { key: 'agent', icon: 'eye-off', on: 'protection.agent.enabled', fields: [['minRequests', 'protection.agent.minRequests', 20, 10, 10000]] },
];
const DURATIONS = [15, 60, 360, 1440, 10080, 43200, 0];   // a block by hand: 15 min to 30 days, or 0: for ever (until it is released; the owner, 2026-11-29)
/** A block for ever ends on 9999-12-31 on the server (BlockService.Forever). */
export const isForever = (until) => new Date(until).getUTCFullYear() >= 9999;
/** The spans of the head: today comes live with the stream, the others are read from /api/protection/span (the events are kept 90 days, so no span is longer). */
const SPANS = ['today', '7d', '30d', '90d'];
const AUTO = [15, 60, 360, 1440];                          // a rule's block: at most a day (the server's cap)
const hoursOf = (arr) => Array.from({ length: 24 }, (_, i) => Number(arr && arr[i]) || 0);
const put = (key, value) => (value === null || value === undefined || value === '' ? api('DELETE', '/api/instance-settings/' + key) : api('PUT', '/api/instance-settings/' + key, { value }));
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const ruleOf = (key) => RULES.find((r) => r.key === key);
const ruleName = (key) => t('pr.name.' + key);

/** "12 Min.", "3 Std.", "2 Tage". */
export function span(ms) {
  const m = Math.max(1, Math.round(ms / 60000));
  if (m < 60) return t('pr.u.min', { n: m });
  const hh = Math.round(m / 60);
  return hh < 48 ? t('pr.u.hour', { n: hh }) : t('pr.u.day', { n: Math.round(hh / 24) });
}
const minutesLabel = (m) => (m < 60 ? t('pr.u.min', { n: m }) : m < 2880 ? t('pr.u.hour', { n: Math.round(m / 60) }) : t('pr.u.day', { n: Math.round(m / 1440) }));
const hitText = (hit) => t('prot.rule.' + hit.rule, { a: fmtNumber(hit.a), b: fmtNumber(hit.b) });
const setNum = (box, v) => { const n = box.querySelector('.number-value'); if (n && n.firstChild && n.firstChild.textContent !== fmtNumber(v)) { n.firstChild.textContent = fmtNumber(v); flash(box); } };

export async function protectionPage(me) {
  const admin = me.roles.includes('admin');
  if (!admin) return { title: '', body: h('div', { class: 'page wide' }, emptyState({ icon: 'lock', title: t('pr.admin.title'), text: t('pr.admin.text') })) };
  const refreshAll = async () => { const [b, tr, st] = await Promise.all([api('GET', '/api/blocks'), api('GET', '/api/protection/trusted'), api('GET', '/api/instance-settings')]); blocks = b; trusted = tr.items; stored = st.settings; drawAll(); };
  let blocks, trusted, stored, tab = 'blocks';
  [blocks, trusted, stored] = await Promise.all([api('GET', '/api/blocks'), api('GET', '/api/protection/trusted').then((r) => r.items), api('GET', '/api/instance-settings').then((r) => r.settings)]);
  const first = await api('GET', '/api/protection');
  let S = { counts: { activeBlocks: first.activeBlocks, limitedToday: first.limitedToday, limiterBlocksToday: first.limiterBlocksToday, clientsLimitedToday: first.clientsLimitedToday, blockedToday: first.blockedToday || 0, fileError: first.fileError },
    ruleActions: first.ruleActions, events: first.events, suggestions: first.suggestions, limiterBlocks: first.limiterBlocks, lastBlocks: [] };
  const ignored = (() => { try { return new Set(JSON.parse(localStorage.getItem('caddy.prot.ignored') || '[]')); } catch { return new Set(); } })();
  const saveIgnored = () => { try { localStorage.setItem('caddy.prot.ignored', JSON.stringify([...ignored].slice(-300))); } catch { /* only a convenience */ } };

  /* ----- the head ----- */
  const boxes = {
    active: numberBox({ icon: 'lock', value: 0, label: t('pr.n.active') }), blocked: numberBox({ icon: 'x-circle', value: 0, label: t('pr.n.blocked') }),
    limited: numberBox({ icon: 'bolt', value: 0, label: t('pr.n.limited') }), suggest: numberBox({ icon: 'alert', value: 0, label: t('pr.n.suggest') }),
  };
  const refused = chart({ title: t('pr.chart'), height: 170, data: [],
    series: [{ key: 'blocked', label: t('pr.legend.blocked'), color: 'var(--danger)' }, { key: 'rate', label: t('pr.legend.rate'), color: 'color-mix(in oklab, var(--danger) 38%, var(--surface))' }] });
  const chartData = (c) => {
    const rate = hoursOf(c.rateHours), blk = hoursOf(c.blockedHours), now = new Date().getUTCHours();
    return Array.from({ length: now + 1 }, (_, i) => ({ label: String(i).padStart(2, '0'), title: t('pr.hourSpan', { a: String(i).padStart(2, '0'), b: String((i + 1) % 24).padStart(2, '0') }), blocked: blk[i], rate: rate[i] }));
  };

  /* ----- the span: today (live) or the last days; it changes the two boxes of refused requests and the chart, the lists always show now ----- */
  let period = 'today', spanData = null, spanToken = 0, spanTimer = 0;
  const setTitle = (text) => { const b = refused.el.querySelector('.ch-head b'), p = refused.el.querySelector('.ch-plot'); if (b) b.textContent = text; if (p) p.setAttribute('aria-label', text); };   // chart() takes its title once
  const spanChart = (v) => v.days.map((d) => { const at = new Date(d.day + 'T12:00:00Z'); return { label: at.toLocaleDateString(locale(), { day: 'numeric', month: 'short' }), title: dayLabel(at), blocked: d.blocked, rate: d.rate }; });
  async function loadSpan() {
    const mine = ++spanToken;
    try { const v = await api('GET', '/api/protection/span?period=' + period); if (mine !== spanToken || period === 'today') return; spanData = v; shown.chart = null; drawCounts(); }
    catch (e) { if (mine === spanToken) toast(errorText(e), { kind: 'danger' }); }
  }
  const setSpan = (v) => { period = v; spanData = null; clearTimeout(spanTimer); setTitle(t(v === 'today' ? 'pr.chart' : 'pr.chart.days')); shown.chart = null; if (v === 'today') drawCounts(); else loadSpan(); };
  const spanTabs = tabs({ label: t('stats.period'), size: 's', value: period, items: SPANS.map((p) => ({ value: p, label: t(p === 'today' ? 'pr.p.today' : 'stats.p.' + p) })), onchange: setSpan });

  const notes = h('div', { class: 'stack s' });
  const drawNotes = () => notes.replaceChildren(...[S.counts.fileError ? notice(t('prot.fileError'), 'warn') : null, first.guardLive === false ? notice(t('prot.noGuard'), 'danger') : null].filter(Boolean));

  /* ----- Sperren ----- */
  const blockRows = () => [
    ...blocks.active.map((b) => ({ id: b.id, kind: 'block', b, address: b.address, country: b.country, until: new Date(b.expiresAt).getTime(), since: b.createdAt, total: new Date(b.expiresAt) - new Date(b.createdAt) })),
    ...(S.limiterBlocks || []).map((l) => ({ id: 'l:' + l.address, kind: 'limiter', address: l.address, country: l.country, until: new Date(l.until).getTime(), since: null, total: 0 })),
  ];
  const whyOf = (b) => (b.source === 'auto' && b.rule ? t('prot.rule.' + b.rule, { a: fmtNumber(b.ruleNumbers[0] ?? 0), b: fmtNumber(b.ruleNumbers[1] ?? 0) }) : b.reason);
  const fromCell = (r) => {
    if (r.kind === 'limiter') return h('span', { class: 'pr-from' }, icon('bolt'), t('pr.from.limiter'));
    const b = r.b;
    if (b.source === 'auto') return h('span', { class: 'pr-from' }, icon('shield'), b.rule && hasKey('pr.name.' + b.rule) ? ruleName(b.rule) : t('pr.from.rule'));
    return h('span', { class: 'pr-from' }, icon(b.source === 'manual' ? 'user' : 'download'), t(b.source === 'manual' ? 'pr.from.manual' : 'prot.source.import'));
  };
  const endsCell = (r) => {
    if (r.kind === 'block' && isForever(r.until)) return h('span', { class: 'pr-ends' }, h('span', { text: t('pr.noEnd') }));
    const left = r.until - Date.now(), words = left > 0 ? span(left) : t('pr.ending');
    // the time still left of the block's whole time (a limiter block has no known whole: a fixed part)
    const track = meter({ value: r.total > 0 ? Math.max(0, left) : 0.4, max: r.total > 0 ? r.total : 1, bare: true, tone: 'danger', min: 3, label: t('pr.col.ends') + ': ' + words, text: words });
    return h('span', { class: 'pr-ends' }, h('span', { text: words }), track.el);
  };
  const release = async (r) => {
    try {
      if (r.kind === 'limiter') {
        if (!await confirmDialog({ title: t('prot.reloadTitle'), text: t('prot.reloadText'), confirmLabel: t('prot.reload'), danger: true })) return;
        await api('POST', '/api/protection/reload-limiter');
      } else await api('DELETE', '/api/blocks/' + r.b.id);
      toast(t(r.kind === 'limiter' ? 'prot.reloaded' : 'prot.released'), { kind: 'ok' }); await refreshAll();
    } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  const never = async (r) => {
    if (!await confirmDialog({ title: t('prot.neverTitle'), text: t('prot.neverText', { address: r.address }), confirmLabel: t('prot.never') })) return;
    try { await api('POST', `/api/blocks/${r.b.id}/trust`); toast(t('prot.neverDone'), { kind: 'ok' }); await refreshAll(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  const blocksTable = table({
    label: t('pr.tab.blocks'), rows: blockRows(), rowKey: (r) => r.id,
    columns: [
      { key: 'address', label: t('prot.address'), render: (r) => h('span', { class: 'pr-addr-cell' }, h('span', { class: 'mono pr-addr', text: r.address }), countryTag(r.country)) },
      { key: 'why', label: t('prot.reason'), phone: 'sub', render: (r) => (r.kind === 'limiter' ? t('pr.why.limiter') : whyOf(r.b)) },
      { key: 'from', label: t('pr.col.from'), phone: 'hide', render: fromCell },
      { key: 'since', label: t('pr.col.since'), phone: 'hide', render: (r) => (r.since ? fmtAgo(r.since) : '') },
      { key: 'ends', label: t('pr.col.ends'), phone: 'sub', render: endsCell },
    ],
    actions: (r) => [{ label: t('prot.release'), kind: 'main', run: () => release(r) }, ...(r.kind === 'block' && r.b.source === 'auto' ? [{ label: t('prot.never'), icon: 'check-circle', run: () => never(r) }] : [])],
    empty: { icon: 'shield', title: t('prot.noBlocks'), text: t('prot.noBlocksText') },
  });

  /* ----- Vorschläge ----- */
  const sugRows = () => (S.suggestions || []).filter((x) => !ignored.has(x.address + '|' + x.hits.map((q) => q.rule).join(','))).map((x) => ({ id: x.address, address: x.address, country: x.country, hits: x.hits }));
  const sugTable = table({
    label: t('pr.tab.suggest'), rows: sugRows(), rowKey: (r) => r.id,
    columns: [
      { key: 'address', label: t('prot.address'), render: (r) => h('span', { class: 'pr-addr-cell' }, h('span', { class: 'mono pr-addr', text: r.address }), countryTag(r.country)) },
      { key: 'rule', label: t('pr.col.rule'), phone: 'hide', render: (r) => r.hits.map((q) => ruleName(q.rule)).join(', ') },
      { key: 'what', label: t('pr.col.what'), phone: 'sub', render: (r) => r.hits.map(hitText).join(' · ') },
    ],
    actions: (r) => [{ label: t('prot.block'), kind: 'main', run: () => blockDialog({ address: r.address, reason: r.hits.map(hitText).join('; '), minutes: ruleMinutes(r.hits[0].rule), done: refreshAll }) },
      { label: t('pr.ignore'), icon: 'x', run: () => { ignored.add(r.address + '|' + r.hits.map((q) => q.rule).join(',')); saveIgnored(); drawSuggest(); } }],
    empty: { icon: 'check-circle', title: t('pr.sug.none'), text: t('pr.sug.noneText') },
  });
  const ruleMinutes = (rule) => ((S.ruleActions || []).find((a) => a.rule === rule) || {}).blockMinutes || 60;

  /* ----- Ereignisse ----- */
  const evKey = (e) => `${e.at}|${e.address}|${e.kind}`;
  const evRows = () => (S.events || []).map((e) => ({ id: evKey(e), ...e }));
  const evTable = table({
    label: t('pr.tab.events'), rows: evRows(), rowKey: (r) => r.id,
    columns: [
      { key: 'at', label: t('pr.col.time'), render: (r) => h('span', { class: 'pr-time', title: fmtDate(r.at), text: fmtTime(r.at) }) },
      { key: 'address', label: t('prot.address'), phone: 'sub', render: (r) => h('span', { class: 'pr-addr-cell' }, h('span', { class: 'mono pr-addr', text: r.address || '' }), countryTag(r.country)) },
      { key: 'kind', label: t('pr.col.what'), phone: 'sub', render: (r) => (r.kind === 'rate_limit' ? t('pr.ev.rate') : r.kind === 'blocked' || r.kind === 'list_block' ? t('pr.ev.blocked') : t('prot.event.other')) },
      { key: 'host', label: t('pr.col.request'), phone: 'hide', render: (r) => h('span', { class: 'mono', text: r.host || '' }) },
    ],
    empty: { icon: 'activity', title: t('pr.ev.none'), text: t('pr.ev.noneText') },
  });

  /* ----- Regeln ----- */
  const val = (f) => (stored[f[1]] === undefined ? f[2] : stored[f[1]]);
  const actionOf = (key) => (S.ruleActions || []).find((a) => a.rule === key);
  const sentence = (rule, { onSaved } = {}) => {
    const parts = t('pr.when.' + rule.key, Object.fromEntries(rule.fields.map((f) => [f[0], '{' + f[0] + '}']))).split(/(\{\w+\})/).filter((x) => x !== '');
    return h('span', { class: 'pr-sentence' }, parts.map((p) => {
      const m = /^\{(\w+)\}$/.exec(p);
      if (!m) return p;
      const f = rule.fields.find((x) => x[0] === m[1]);
      if (!f) return p;
      if (f[0] === 'window') {
        const dd = dropdown({ name: f[1], value: String(val(f)), options: [['30s', t('pr.win.30s')], ['1m', t('pr.win.1m')], ['5m', t('pr.win.5m')]], label: t('pr.f.window'), search: false,
          onchange: async (v) => { try { await put(f[1], v === f[2] ? null : v); stored[f[1]] = v; toast(t('pr.limiterSaved'), { kind: 'ok' }); } catch (e) { toast(errorText(e), { kind: 'danger' }); } } });
        dd.classList.add('pr-dd'); return dd;
      }
      const input = h('input', { class: 'input pr-num', type: 'number', inputmode: 'numeric', min: f[3], max: f[4], value: String(val(f)), 'aria-label': t('pr.f.' + rule.key + '.' + f[0]) });
      input.style.width = Math.max(4, String(f[4]).length + 1.5) + 'ch';
      const commit = async () => {
        const n = Number(input.value);
        if (!Number.isInteger(n) || n < f[3] || n > f[4]) { input.classList.add('invalid'); toast(t('field.out_of_range') + ` (${fmtNumber(f[3])} – ${fmtNumber(f[4])})`, { kind: 'danger' }); return; }
        input.classList.remove('invalid');
        if (n === Number(val(f))) return;
        try { await put(f[1], n === f[2] ? null : n); stored[f[1]] = n; flash(input); if (rule.key === 'limiter') toast(t('pr.limiterSaved'), { kind: 'ok' }); if (onSaved) onSaved(); } catch (e) { toast(errorText(e), { kind: 'danger' }); input.value = String(val(f)); }
      };
      input.addEventListener('change', commit);
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); input.blur(); } });
      return input;
    }));
  };
  const thenChip = (rule) => {
    if (rule.key === 'limiter') return h('span', { class: 'dm-chip' }, t('pr.then.limiter'));
    const a = actionOf(rule.key);
    return a && a.action === 'block' ? h('span', { class: 'dm-chip bad', text: t('pr.then.block', { time: minutesLabel(a.blockMinutes) }) }) : h('span', { class: 'dm-chip idle', text: t('pr.then.suggest') });
  };
  const todayOf = (rule) => {
    if (rule.key === 'limiter') return S.counts.limitedToday || 0;
    const start = new Date(); start.setUTCHours(0, 0, 0, 0);
    const bl = [...blocks.active, ...blocks.history.items].filter((b) => b.rule === rule.key && new Date(b.createdAt) >= start).map((b) => b.address);
    return new Set([...bl, ...(S.suggestions || []).filter((s) => s.hits.some((q) => q.rule === rule.key)).map((s) => s.address)]).size;
  };
  const rulesTable = table({
    label: t('pr.tab.rules'), rows: RULES.map((r) => ({ id: r.key, rule: r })), rowKey: (r) => r.id,
    columns: [
      { key: 'name', label: t('pr.col.rule'), render: (r) => h('span', { class: 'rt-host' }, h('span', { class: 'rt-icon' }, icon(r.rule.icon)), h('b', { text: ruleName(r.rule.key) })) },
      { key: 'when', label: t('pr.col.when'), phone: 'sub', render: (r) => sentence(r.rule) },
      { key: 'then', label: t('pr.col.then'), phone: 'sub', render: (r) => thenChip(r.rule) },
      { key: 'today', label: t('pr.col.today'), align: 'end', phone: 'hide', render: (r) => fmtNumber(todayOf(r.rule)) },
    ],
    active: { label: t('rt.active'), get: (r) => stored[r.rule.on] !== false, set: async (r, on) => { await put(r.rule.on, on ? null : false); stored[r.rule.on] = on ? undefined : false; if (r.rule.key === 'limiter') toast(t('pr.limiterSaved'), { kind: 'ok' }); } },
    onRowClick: (r) => ruleDialog(r.rule),
  });

  /* ----- Ausnahmen ----- */
  const allow = () => stored['protection.allowlist'] || [];
  const exRows = () => [
    ...trusted.map((x) => ({ id: 't:' + x.address, address: x.address, note: x.note, origin: 'manual', own: true, remove: async () => { await api('DELETE', '/api/protection/trusted/' + encodeURIComponent(x.address)); } })),
    ...allow().map((a) => ({ id: 'a:' + a, address: a, note: t('pr.ex.list'), origin: 'manual', own: true, remove: async () => { const rest = allow().filter((y) => y !== a); await put('protection.allowlist', rest.length ? rest : null); } })),
    { id: 'auto:server', address: t('pr.ex.server'), note: t('pr.ex.serverNote'), origin: 'auto' }, { id: 'auto:ddns', address: t('pr.ex.ddns'), note: t('pr.ex.ddnsNote'), origin: 'auto' }, { id: 'auto:devices', address: t('pr.ex.devices'), note: t('pr.ex.devicesNote'), origin: 'auto' },
  ];
  const exTable = table({
    label: t('pr.tab.exceptions'), rows: exRows(), rowKey: (r) => r.id,
    columns: [
      { key: 'address', label: t('prot.address'), render: (r) => h('span', { class: r.origin === 'auto' ? '' : 'mono pr-addr', text: r.address }) },
      { key: 'note', label: t('pr.col.what'), phone: 'sub', render: (r) => r.note },
      { key: 'origin', label: t('pr.col.origin'), phone: 'hide', render: (r) => t(r.origin === 'auto' ? 'pr.ex.auto' : 'pr.from.manual') },
    ],
    actions: (r) => (r.own ? [{ label: t('pr.ex.remove'), kind: 'main', run: async () => { try { await r.remove(); await refreshAll(); } catch (e) { toast(errorText(e), { kind: 'danger' }); } } }] : []),
  });

  /* ----- Listen und Länder (section 12) ----- */
  const shield = shieldPane();
  shield.reload().catch(() => {});

  /* ----- the page: tabs, panels, bar ----- */
  const panes = { blocks: blocksTable.el, suggest: h('div', { class: 'stack s' }, h('p', { class: 'pr-note', text: t('pr.sug.note') }), sugTable.el), events: evTable.el, rules: rulesTable.el, lists: shield.el, exceptions: exTable.el };
  const pane = h('div', { class: 'pr-pane' }, panes[tab]);
  const tabItems = () => [{ value: 'blocks', label: t('pr.tab.blocks'), count: blocks.activeTotal }, { value: 'suggest', label: t('pr.tab.suggest'), count: sugRows().length }, { value: 'events', label: t('pr.tab.events') },
    { value: 'rules', label: t('pr.tab.rules') }, { value: 'lists', label: t('pr.tab.lists') }, { value: 'exceptions', label: t('pr.tab.exceptions'), count: trusted.length + allow().length }];
  const tabBar = tabs({ label: t('nav.protection'), value: tab, items: tabItems(), onchange: (v) => { tab = v; pane.replaceChildren(panes[v]); if (v === 'lists') shield.reload().catch(() => {}); bar(); } });
  const setCount = (value, n) => { const b = tabBar.querySelector(`[data-value="${value}"] .tabbar-count`); if (b && b.textContent !== String(n)) b.textContent = String(n); };
  const bar = () => {
    if (tab === 'blocks') mainBar({ addLabel: t('prot.new'), onRoute: () => blockDialog({ done: refreshAll }) });
    else if (tab === 'exceptions') mainBar({ addLabel: t('pr.ex.add'), onRoute: () => exceptionDialog(refreshAll) });
    else closeBar();
  };
  bar();

  /* what is drawn again, and when: only when the data of a part really changed */
  let shown = {};
  const draw = (key, data, fn) => { if (!same(shown[key], data)) { shown[key] = data; fn(); } };
  const drawBlocks = () => draw('blocks', blockRows().map((r) => [r.id, r.until]), () => { blocksTable.set({ rows: blockRows() }); setCount('blocks', blocks.activeTotal); });
  function drawSuggest() { shown.suggest = null; draw('suggest', sugRows(), () => { sugTable.set({ rows: sugRows() }); setCount('suggest', sugRows().length); setNum(boxes.suggest, sugRows().length); }); }
  function drawAll() { shown = {}; drawBlocks(); drawSuggest(); drawEvents(); drawRules(); draw('ex', [trusted, allow()], () => { exTable.set({ rows: exRows() }); setCount('exceptions', trusted.length + allow().length); }); drawCounts(); }
  const drawEvents = () => draw('events', evRows().map((r) => r.id), () => {
    const before = new Set(((evTable._seen) || []));
    evTable.set({ rows: evRows() }); evTable._seen = evRows().map((r) => r.id);
    if (before.size) for (const r of evRows()) if (!before.has(r.id)) evTable.flash(r.id);
  });
  const drawRules = () => draw('rules', [S.ruleActions, S.counts.limitedToday, blocks.active.length, (S.suggestions || []).length], () => { if (!rulesTable.el.matches(':focus-within')) rulesTable.set({ rows: RULES.map((r) => ({ id: r.key, rule: r })) }); });
  const drawCounts = () => {
    const c = S.counts;
    setNum(boxes.active, c.activeBlocks || 0); setNum(boxes.suggest, sugRows().length);
    if (period === 'today') { setNum(boxes.blocked, c.blockedToday || 0); setNum(boxes.limited, c.limitedToday || 0); draw('chart', chartData(c), () => refused.update(chartData(c))); }
    else if (spanData) { setNum(boxes.blocked, spanData.blocked); setNum(boxes.limited, spanData.limited); draw('chart', spanChart(spanData), () => refused.update(spanChart(spanData))); }
    drawNotes();
  };
  setNum(boxes.suggest, 0);

  let reloadTimer = 0;
  const stream = liveStream('/api/live/protection', (state, keys) => {
    S = { ...S, ...state };
    if (keys.includes('counts') || keys.includes('limiterBlocks')) { drawCounts(); }
    if (keys.includes('counts') && period !== 'today' && !spanTimer) spanTimer = setTimeout(() => { spanTimer = 0; if (period !== 'today') loadSpan(); }, 20000);   // today moved, so the span did: read again, at most every 20 s
    if (keys.includes('limiterBlocks')) drawBlocks();
    if (keys.includes('suggestions')) drawSuggest();
    if (keys.includes('events')) drawEvents();
    if (keys.includes('ruleActions')) drawRules();
    // a block that appeared or ended: the list is read again (once, a moment after the last change)
    if (keys.includes('lastBlocks') || (keys.includes('counts') && state.counts && state.counts.activeBlocks !== blocks.activeTotal)) {
      clearTimeout(reloadTimer);
      reloadTimer = setTimeout(async () => { try { blocks = await api('GET', '/api/blocks'); drawBlocks(); drawRules(); } catch { /* the next change tries again */ } }, 400);
    }
  });
  const tick = setInterval(() => { if (!document.hidden && !blocksTable.el.matches(':hover')) { shown.blocks = null; drawBlocks(); } }, 60000);
  onPageEnd(() => { clearInterval(tick); clearTimeout(reloadTimer); clearTimeout(spanTimer); });
  await Promise.race([stream.ready, new Promise((r) => setTimeout(r, 1500))]);
  drawAll();

  /* ----- dialogs ----- */
  function ruleDialog(rule) {
    const a = actionOf(rule.key) || { action: 'suggest', blockMinutes: 60 };
    let act = a.action, minutes = AUTO.includes(a.blockMinutes) ? a.blockMinutes : 60;
    const numbers = rule.fields.filter((f) => f[0] !== 'window').map((f) => field({ label: t('pr.f.' + rule.key + '.' + f[0]), name: f[1], type: 'number', value: String(val(f)), min: f[3], max: f[4], inputmode: 'numeric' }));
    const win = rule.key === 'limiter' ? field({ label: t('pr.f.window'), name: 'guard.window', type: 'select', value: String(val(rule.fields[1])), search: false, options: [['30s', t('pr.win.30s')], ['1m', t('pr.win.1m')], ['5m', t('pr.win.5m')]] }) : null;
    const extra = rule.key === 'scanner' ? field({ label: t('prot.extraPaths'), name: 'protection.scanner.extraPaths', type: 'textarea', rows: 4, value: (stored['protection.scanner.extraPaths'] || []).join('\n'), placeholder: t('pr.extraPaths.ph'), autocapitalize: 'none', spellcheck: 'false' }) : null;
    const tools = rule.key === 'agent' ? h('p', { class: 'pr-note', text: t('pr.agent.tools') }) : null;
    const dur = h('div', { class: 'chips', role: 'group', 'aria-label': t('pr.duration') }, AUTO.map((m) => h('button', { class: 'chip', type: 'button', 'aria-pressed': String(m === minutes), dataset: { m }, text: minutesLabel(m),
      onclick: () => { minutes = m; paintDur(); } })));
    const paintDur = () => { for (const b of dur.children) b.setAttribute('aria-pressed', String(Number(b.dataset.m) === minutes)); };
    const thenBox = rule.key === 'limiter' ? h('p', { class: 'pr-note', text: t('pr.limiter.then') }) : h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('pr.col.then') }),
      choiceTiles({ name: 'action', label: t('pr.col.then'), value: act, onchange: (v) => { act = v; dur.hidden = v !== 'block'; }, options: [['suggest', t('pr.then.only'), t('pr.then.onlyLine')], ['block', t('pr.then.blockTile'), t('pr.then.blockLine')]] }), dur);
    dur.hidden = act !== 'block';
    const hit = h('div', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('pr.hit.title') }));
    const start = new Date(); start.setUTCHours(0, 0, 0, 0);
    const hits = [...blocks.active, ...blocks.history.items].filter((b) => b.rule === rule.key && new Date(b.createdAt) >= start).map((b) => ({ address: b.address, text: t('pr.hit.blocked'), at: b.createdAt }));
    for (const s of S.suggestions || []) if (s.hits.some((q) => q.rule === rule.key)) hits.push({ address: s.address, text: t('pr.hit.suggested'), at: null });
    if (rule.key === 'limiter') for (const l of S.limiterBlocks || []) hits.push({ address: l.address, text: t('pr.hit.limited'), at: null });
    hit.append(hits.length ? h('ul', { class: 'dm-list' }, hits.map((x) => h('li', { class: 'dm-li' }, h('span', { class: 'dm-li-main' }, h('span', { class: 'mono', text: x.address }), h('span', { class: 'dm-quiet', text: x.text + (x.at ? ' · ' + fmtAgo(x.at) : '') }))))) : h('p', { class: 'pr-note', text: t('pr.hit.none') }));
    const form = h('form', { class: 'form' }, h('div', { class: 'dialog-cols' }, h('div', { class: 'dialog-col' }, ...numbers, win, extra, tools, thenBox), h('div', { class: 'dialog-col' }, hit)));
    form.setAttribute('novalidate', '');
    let saved = false;
    const save = async () => {
      clearErrors(form);
      const v = formValues(form);
      try {
        for (const f of rule.fields) {
          if (f[0] === 'window') { const w = v['guard.window'] || f[2]; await put(f[1], w === f[2] ? null : w); stored[f[1]] = w; continue; }
          const n = Number(v[f[1]]);
          if (!Number.isInteger(n) || n < f[3] || n > f[4]) { const e = new ApiError(400, { error: 'validation', fields: { [f[1]]: 'out_of_range' } }); showErrors(form, e); return false; }
          await put(f[1], n === f[2] ? null : n); stored[f[1]] = n;
        }
        if (rule.key === 'scanner') { const lines = (v['protection.scanner.extraPaths'] || '').split('\n').map((x) => x.trim()).filter(Boolean); await put('protection.scanner.extraPaths', lines.length ? lines : null); stored['protection.scanner.extraPaths'] = lines; }
        if (rule.key !== 'limiter') { await put(`protection.${rule.key}.action`, act === 'block' ? 'block' : null); await put(`protection.${rule.key}.blockMinutes`, act === 'block' && minutes !== 15 ? minutes : null); }
      } catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
      saved = true; toast(rule.key === 'limiter' ? t('pr.limiterSaved') : t('common.saved'), { kind: 'ok' });
    };
    const toggle = async () => { const on = stored[rule.on] !== false; try { await put(rule.on, on ? false : null); stored[rule.on] = on ? false : undefined; saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; } };
    openDialog({ title: ruleName(rule.key), body: form, size: 'l', onClose: () => { if (saved) setTimeout(async () => { try { S = { ...S, ruleActions: (await api('GET', '/api/protection')).ruleActions }; } catch { /* the stream brings it */ } shown.rules = null; rulesTable.set({ rows: RULES.map((r) => ({ id: r.key, rule: r })) }); }, 150); },
      actions: [{ label: stored[rule.on] !== false ? t('dm.disable') : t('dm.enable'), kind: 'ghost', side: 'start', run: toggle }, { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  }

  return { title: '', body: h('div', { class: 'page wide stack' }, h('div', { class: 'rt-bar pr-span' }, spanTabs), notes, numberStrip(Object.values(boxes), t('pr.numbers')), refused.el, h('div', { class: 'rt-bar' }, tabBar), pane) };
}

/* ---------- Adresse sperren, Ausnahme ---------- */

function blockDialog({ address = '', reason = '', minutes = 60, done }) {
  let chosen = DURATIONS.includes(minutes) ? minutes : 60, saved = false;
  const addr = field({ label: t('prot.address'), name: 'address', value: address, placeholder: t('pr.address.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const why = field({ label: t('prot.reason'), name: 'reason', value: reason, autocomplete: 'off' });
  const what = h('p', { class: 'pr-note' });
  const chips = h('div', { class: 'chips', role: 'group', 'aria-label': t('prot.minutes') }, DURATIONS.map((m) => h('button', { class: 'chip', type: 'button', 'aria-pressed': String(m === chosen), dataset: { m }, text: m ? minutesLabel(m) : t('pr.forever'), onclick: () => { chosen = m; paint(); } })));
  const paint = () => { for (const b of chips.children) b.setAttribute('aria-pressed', String(Number(b.dataset.m) === chosen)); what.textContent = chosen ? t('pr.block.what', { until: fmtDate(new Date(Date.now() + chosen * 60000)) }) : t('pr.block.whatForever'); };
  paint();
  const form = h('form', { class: 'form' }, h('div', { class: 'dialog-cols' }, h('div', { class: 'dialog-col' }, addr, why, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('prot.minutes') }), chips)),
    h('div', { class: 'dialog-col' }, h('h3', { class: 'section-title', text: t('dn.what') }), what, h('p', { class: 'pr-note', text: t('pr.block.safe') }), h('p', { class: 'pr-note', text: t('pr.block.release') }))));
  form.setAttribute('novalidate', '');
  const save = async () => {
    clearErrors(form); const v = formValues(form);
    try { await api('POST', '/api/blocks', { address: v.address, reason: v.reason, ...(chosen ? { minutes: chosen } : { forever: true }) }); }
    catch (e) { if (e instanceof ApiError) { if (e.fields && Object.keys(e.fields).length) showErrors(form, e); else toast(errorText(e), { kind: 'danger' }); return false; } throw e; }
    saved = true; toast(t('prot.blocked'), { kind: 'ok' });
  };
  const dlg = openDialog({ title: t('prot.new'), body: form, size: 'l', onClose: () => { if (saved && done) done(); }, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('prot.block'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

function exceptionDialog(done) {
  let saved = false;
  const form = h('form', { class: 'form' }, field({ label: t('prot.address'), name: 'address', placeholder: t('pr.address.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }), field({ label: t('prot.note'), name: 'note', autocomplete: 'off' }),
    h('p', { class: 'pr-note', text: t('prot.trustedHint') }));
  form.setAttribute('novalidate', '');
  const dlg = openDialog({ title: t('prot.trustedAdd'), body: form, size: 'm', onClose: () => { if (saved) done(); }, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: async () => {
    clearErrors(form); const v = formValues(form);
    try { await api('POST', '/api/protection/trusted', { address: v.address, note: v.note }); } catch (e) { if (e instanceof ApiError) { if (e.fields && Object.keys(e.fields).length) showErrors(form, e); else toast(errorText(e), { kind: 'danger' }); return false; } throw e; }
    saved = true;
  } }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}
