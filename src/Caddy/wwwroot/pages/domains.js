/* Domains (REDESIGN, "Domains" and "DNS und DDNS im Detail"): one card per domain. The head has the ring with the days to the next certificate expiry, the name, quiet chips and the buttons;
 * closed, the card shows three short parts (Zertifikate, DNS-Einträge, DDNS); open (in place) it shows the full DNS table on the left and certificates and DDNS on the right.
 * Dialogs: the domain, a DNS record ("Was passiert"), deleting a record (a check box when a route or DDNS hangs on it), the DDNS job, the DNS history, and "Klären" for unclear records. */
import { t, tp, fmtAgo, fmtDay, hasKey } from '/base/i18n.js';
import { h, icon, api, field, switchField, choiceTiles, segmented, formValues, showErrors, clearErrors, openDialog, confirmDialog, openMenu, toast, emptyState, errorText, ApiError, notice } from '/base/base.js';
import { table, ring, timeline } from '/base/parts.js';
import { loadAll, mainBar, getStatus, hostOf, targetText, dayLabel, fmtTime } from './common.js';
import { providerDialog } from './providers.js';

const TYPES = ['A', 'AAAA', 'CNAME', 'TXT'];
const DAY = 86400000;
const openIds = new Set();                       // which cards are open survives a redraw of the page
const dnsCache = new Map();                      // domain id -> { at, data, changes, error }: the records are read from the provider, never more than once a minute
let chain = Promise.resolve();                   // one read after the other: a provider answers one login at a time
const enqueue = (fn) => (chain = chain.then(fn, fn));
const dnsText = (code) => (hasKey('field.' + code) ? t('field.' + code) : hasKey('err.' + code) ? t('err.' + code) : code);
const forgotten = () => { try { return new Set(JSON.parse(localStorage.getItem('caddy.dns.forgotten') || '[]')); } catch { return new Set(); } };
const forget = (id) => { try { localStorage.setItem('caddy.dns.forgotten', JSON.stringify([...forgotten().add(id)].slice(-200))); } catch { /* the choice is only a convenience */ } };
const full = (d, name) => (!name || name === '@' ? d.name : name + '.' + d.name);
const matchHost = (pattern, host) => pattern === host || (pattern.startsWith('*.') && host.endsWith(pattern.slice(1)) && host.length >= pattern.length);
/** Why a DDNS job is not fine, in words: its state detail is a code and a value ("ddns.found 192.0.2.7"). */
const detailOf = (j) => { if (!j.stateDetail || j.state === 'ok') return ''; const [code, ...rest] = j.stateDetail.split(' '); return hasKey('ddns.detail.' + code) ? t('ddns.detail.' + code, { value: rest.join(' ') }) : ''; };
/** The labels of the extra-wildcard field: separated by commas or spaces, lower case, without empty parts (the server decides what is valid). */
const splitLabels = (text) => (text || '').toLowerCase().split(/[\s,;]+/).filter(Boolean);
const quiet = (text) => h('span', { class: 'dm-quiet', text });
const chip = (text, tone = '') => h('span', { class: ('dm-chip ' + tone).trim(), text });

/* ---------- the page ---------- */

export async function domainsPage(pages, { open = null, edit = null } = {}) {
  const refresh = () => pages.refresh();
  const [domains, providers, routes, status, certs, jobsResult] = await Promise.all([loadAll('/api/domains'), loadAll('/api/dns-providers'), loadAll('/api/routes'), getStatus(),
    api('GET', '/api/certificates').catch(() => ({ items: [] })), api('GET', '/api/ddns-jobs').catch(() => ({ items: [] }))]);
  const jobs = jobsResult.items;
  const ctx = { domains, providers, routes, jobs, certs: certs.items, refresh };
  mainBar({ pending: status.pendingChanges, addLabel: t('domains.new'), onRoute: () => domainDialog({ ctx, onDone: refresh }), onDone: refresh });
  if (open) openIds.add(open);
  if (edit) { const d = domains.find((x) => x.id === edit); if (d) setTimeout(() => { history.replaceState(null, '', '#/domains'); domainDialog({ ctx, domain: d, onDone: refresh }); }); }
  if (!domains.length) {
    return { title: '', body: h('div', { class: 'page wide' }, emptyState({ icon: 'globe', title: t('domains.empty.title'), text: t('domains.empty.text'), action: { label: t('domains.new'), icon: 'plus', run: () => domainDialog({ ctx, onDone: refresh }) } })) };
  }
  const cards = domains.map((d) => domainCard(d, ctx));
  if (open) setTimeout(() => { const el = cards.find((c) => c.id === open); if (el) el.el.scrollIntoView({ block: 'start', behavior: 'smooth' }); }, 60);
  return { title: '', body: h('div', { class: 'page wide stack' }, cards.map((c) => c.el)) };
}

const certsOf = (d, certs) => certs.filter((c) => { const s = c.subject.toLowerCase(); return s === d.name || s === '*.' + d.name || s.endsWith('.' + d.name); });

/** What hangs on a record name: routes that answer on it and DDNS jobs that keep it. */
function hangOf(d, ctx, fullName, type) {
  const name = fullName.toLowerCase(), byId = new Map(ctx.domains.map((x) => [x.id, x]));
  const rs = ctx.routes.filter((r) => r.enabled && byId.has(r.domainId)).map((r) => ({ r, host: hostOf(byId.get(r.domainId).name, r.label).toLowerCase() }))
    .filter((x) => (!type || ['A', 'AAAA', 'CNAME'].includes(type)) && (matchHost(x.host, name) || matchHost(name, x.host))).map((x) => ({ host: x.host, target: targetText(x.r) }));
  const js = ctx.jobs.filter((j) => j.domainId === d.id && j.fullName.toLowerCase() === name && (!type || j.recordType === type));
  return { routes: rs, jobs: js, any: rs.length > 0 || js.length > 0 };
}
const hangText = (hang) => [...hang.routes.map((x) => t('dn.hang.route', { host: x.host, target: x.target })), ...hang.jobs.map((j) => t('dn.hang.ddns', { name: j.fullName }))].join(' ');

/* ---------- one card ---------- */

function domainCard(d, ctx) {
  const mineCerts = certsOf(d, ctx.certs), mineJobs = ctx.jobs.filter((j) => j.domainId === d.id), nRoutes = ctx.routes.filter((r) => r.domainId === d.id).length;
  const provider = ctx.providers.find((p) => p.id === d.dnsProviderId);
  const days = mineCerts.filter((c) => typeof c.daysLeft === 'number' && c.state !== 'missing').map((c) => c.daysLeft);
  const next = days.length ? Math.min(...days) : null;
  const lead = next === null ? ring(0, 1, '', { text: '–', label: t('dm.ring.none') })
    : ring(Math.max(0, next), 90, next < 0 ? 'danger' : next < 14 ? 'warn' : '', { text: next < 0 ? '!' : String(next), label: next < 0 ? t('cert.state.expired') : tp('cert.daysLeft', next) });
  const body = h('div', { class: 'dm-body' });
  const head = h('div', { class: 'dm-head' });
  const el = h('section', { class: 'panel dm-card' + (d.enabled ? '' : ' off'), id: 'dm-' + d.id });
  const isOpen = () => openIds.has(d.id);
  const toggle = () => { if (isOpen()) openIds.delete(d.id); else openIds.add(d.id); paint(); };

  const menu = (btn) => openMenu(btn, [
    { label: t('dm.stats'), icon: 'activity', href: '#/stats/' + encodeURIComponent(d.name) },
    { label: t('dm.edit'), icon: 'edit', run: () => domainDialog({ ctx, domain: d, onDone: ctx.refresh }) },
    { label: d.enabled ? t('dm.disable') : t('dm.enable'), icon: 'power', run: () => setEnabled(d, !d.enabled, ctx.refresh) },
    '-', { label: t('common.delete'), icon: 'trash', danger: true, run: () => deleteDomain(d, ctx.refresh) },
  ]);
  const partChip = (label, kind) => h('button', { class: 'dm-partchip', type: 'button', onclick: () => partDialog(kind) }, label);
  const partDialog = (kind) => {
    const node = h('div', { class: 'dm-sheet' });
    if (kind === 'certs') node.append(certsPart(d, ctx, mineCerts, 99, () => {}));
    else if (kind === 'ddns') node.append(ddnsPart(d, ctx, mineJobs, 99, () => {}));
    else node.append(dnsPart(d, ctx, { full: true, onOpen: () => {} }));
    openDialog({ title: `${d.name} · ${t('dm.part.' + kind)}`, body: node, size: 'l', actions: [{ label: t('common.close'), kind: 'ghost' }] });
  };

  head.append(
    h('button', { class: 'dm-toggle', type: 'button', 'aria-expanded': 'false', onclick: toggle },
      lead, h('span', { class: 'dm-name' }, h('b', { text: d.name }), h('span', { class: 'dm-chips' },
        chip(t('domain.plan.' + d.certPlan + '.short')), chip(d.challenge === 'dns' ? 'DNS' + (provider ? ' · ' + provider.label : '') : 'HTTP'), chip(tp('dm.routes', nRoutes)), d.enabled ? null : chip(t('route.filter.off'), 'off')), null),
      icon('down')),
    h('div', { class: 'dm-actions' },
      h('a', { class: 'btn mini quiet icon-only', href: '#/stats/' + encodeURIComponent(d.name), title: t('dm.stats'), 'aria-label': t('dm.stats') }, icon('activity')),
      h('button', { class: 'btn mini quiet icon-only', type: 'button', title: t('dm.edit'), 'aria-label': t('dm.edit'), onclick: () => domainDialog({ ctx, domain: d, onDone: ctx.refresh }) }, icon('edit')),
      h('button', { class: 'btn mini quiet icon-only', type: 'button', 'aria-label': t('table.more'), 'aria-haspopup': 'menu', onclick: (e) => menu(e.currentTarget) }, icon('more'))),
    h('div', { class: 'dm-partchips' }, partChip(t('dm.part.certs'), 'certs'), partChip(t('dm.part.dns'), 'dns'), partChip(t('dm.part.ddns'), 'ddns')));
  el.append(head, body);

  function paint() {
    const on = isOpen();
    head.querySelector('.dm-toggle').setAttribute('aria-expanded', String(on));
    el.classList.toggle('open', on);
    if (on) body.replaceChildren(h('div', { class: 'dm-cols open' },
      h('div', { class: 'dm-col dm-dnsbig' }, dnsPart(d, ctx, { full: true, onOpen: toggle })),
      h('div', { class: 'dm-col' }, certsPart(d, ctx, mineCerts, 99, ctx.refresh), ddnsPart(d, ctx, mineJobs, 99, ctx.refresh))));
    else body.replaceChildren(h('div', { class: 'dm-cols' },
      h('div', { class: 'dm-col' }, certsPart(d, ctx, mineCerts, 5, toggle)),
      h('div', { class: 'dm-col dm-dnsbig' }, dnsPart(d, ctx, { full: false, onOpen: toggle })),
      h('div', { class: 'dm-col' }, ddnsPart(d, ctx, mineJobs, 5, toggle))));
  }
  paint();
  return { id: d.id, el };
}

async function setEnabled(d, enabled, done) {
  try { await api('PUT', '/api/domains/' + d.id, { name: d.name, certPlan: d.certPlan, coverApex: d.coverApex, challenge: d.challenge, dnsProviderId: d.dnsProviderId || null, enabled, extraWildcards: d.extraWildcards || [] }); done(); }
  catch (e) { toast(errorText(e), { kind: 'danger' }); }
}
async function deleteDomain(d, done) {
  if (!await confirmDialog({ title: t('domain.deleteTitle'), text: t('domain.deleteText', { name: d.name }), confirmLabel: t('common.delete'), danger: true })) return;
  try { await api('DELETE', '/api/domains/' + d.id); toast(t('domain.deleted'), { kind: 'ok' }); openIds.delete(d.id); done(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
}

/* ---------- the three parts ---------- */

const partHead = (title, ...actions) => h('div', { class: 'dm-parthead' }, h('b', { text: title }), h('span', { class: 'grow' }), ...actions);
const more = (n, shown, onOpen) => (n > shown ? h('button', { class: 'dm-more', type: 'button', onclick: onOpen, text: t('dm.showAll', { n }) }) : null);

function certChip(c) {
  if (c.state === 'missing') return chip(t('cert.state.missing'), 'idle');
  const n = c.daysLeft;
  return chip(n < 0 ? t('cert.state.expired') : n < 1 ? t('cert.lastDay') : t('dm.cert.days', { n }), n < 0 ? 'bad' : n < 14 ? 'warn' : 'ok');
}

function certsPart(d, ctx, list, limit, onOpen) {
  const check = async (btn) => {
    btn.disabled = true;
    try { await api('POST', '/api/certificates/check'); toast(t('cert.checked'), { kind: 'ok' }); ctx.refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); } finally { btn.disabled = false; }
  };
  return h('div', { class: 'dm-part' }, partHead(t('dm.part.certs')),
    list.length ? h('ul', { class: 'dm-list' }, list.slice(0, limit).map((c) => h('li', { class: 'dm-li cert' },
      h('span', { class: 'dm-li-main' }, h('span', { class: 'mono', text: c.subject }), quiet(c.notAfter ? t('cert.expires', { date: fmtDay(c.notAfter) }) : t('cert.notChecked'))), certChip(c),
      h('button', { class: 'btn mini quiet icon-only dm-hover', type: 'button', title: t('cert.check'), 'aria-label': t('cert.check'), onclick: (e) => check(e.currentTarget) }, icon('refresh')))))
      : h('p', { class: 'dm-empty', text: t('dm.cert.none') }),
    d.extraWildcards && d.extraWildcards.length ? h('div', { class: 'dm-extra' }, quiet(t('domain.extra')), h('span', { class: 'dm-chips' }, d.extraWildcards.map((x) => chip('*.' + x)))) : null,
    more(list.length, limit, onOpen));
}

function ddnsPart(d, ctx, list, limit, onOpen) {
  const addBtn = d.dnsProviderId && d.enabled ? h('button', { class: 'btn mini quiet icon-only', type: 'button', title: t('ddns.new'), 'aria-label': t('ddns.new'), onclick: () => ddnsDialog({ ctx, domain: d, onDone: ctx.refresh }) }, icon('plus')) : null;
  const tone = (j) => (j.state === 'ok' ? 'ok' : j.state === 'new' ? 'idle' : j.state === 'uncertain' || j.state === 'error' ? 'warn' : 'bad');
  return h('div', { class: 'dm-part' }, partHead(t('dm.part.ddns'), addBtn),
    list.length ? h('ul', { class: 'dm-list' }, list.slice(0, limit).map((j) => h('li', { class: 'dm-li' },
      h('button', { class: 'dm-li-main dm-btn', type: 'button', onclick: () => ddnsDialog({ ctx, domain: d, job: j, onDone: ctx.refresh }) },
        h('span', { class: 'mono', text: `${j.fullName} (${j.recordType})` }), quiet([j.lastValue || t('ddns.noValue'), j.lastRunAt ? t('ddns.ran', { ago: fmtAgo(j.lastRunAt) }) : t('ddns.notRun'), detailOf(j)].filter(Boolean).join(' · '))),
      chip(j.enabled ? t('ddns.state.' + j.state) : t('dd.paused'), j.enabled ? tone(j) : 'idle'))))
      : h('p', { class: 'dm-empty' }, d.dnsProviderId ? h('button', { class: 'dm-link', type: 'button', onclick: () => ddnsDialog({ ctx, domain: d, onDone: ctx.refresh }), text: t('dm.ddns.none') }) : quiet(t('dm.ddns.noProvider'))),
    more(list.length, limit, onOpen));
}

/* ---------- DNS ---------- */

function loadDns(d, force) {
  const c = dnsCache.get(d.id);
  if (!force && c && Date.now() - c.at < 60000) return Promise.resolve(c);
  return enqueue(async () => {
    const entry = { at: Date.now() };
    try {
      const [data, hist] = await Promise.all([api('GET', `/api/dns/${d.id}/records`), api('GET', `/api/dns/changes?domain=${d.id}&limit=50`).catch(() => ({ items: [] }))]);
      entry.data = data; entry.changes = hist.items;
    } catch (e) { entry.error = e; }
    dnsCache.set(d.id, entry);
    return entry;
  });
}

/** The rows of the DNS table: the records, the ones deleted in the last 24 hours (struck through), and the unclear ones. */
function rowsOf(d, ctx, entry) {
  const now = Date.now(), skip = forgotten(), seen = new Set(), out = [];
  for (const r of entry.data.records) out.push({ key: r.id || `${r.name}|${r.type}|${r.destination}`, kind: 'rec', rec: r, name: r.name, full: r.fullName, type: r.type, value: (r.priority ? r.priority + ' ' : '') + r.destination, hang: hangOf(d, ctx, r.fullName, r.type), flag: null });
  const find = (name, type) => out.find((x) => x.kind === 'rec' && x.name.toLowerCase() === name.toLowerCase() && x.type === type);
  for (const c of entry.changes || []) {
    if (c.kind === 'test' || c.kind === 'ddns') continue;
    const age = now - new Date(c.at).getTime();
    for (const op of c.changes) {
      const k = op.name.toLowerCase() + '|' + op.type;
      if (seen.has(k)) continue;
      seen.add(k);                                              // only the newest change of a record counts
      if (c.undoneBy) continue;
      const row = find(op.name, op.type);
      if (op.code === 'dns.deleted' && !row && age < DAY && ['applied', 'partial', 'unknown'].includes(c.result))
        out.push({ key: 'gone:' + c.id + k, kind: 'gone', name: op.name, full: full(d, op.name), type: op.type, value: op.before, change: c });
      else if (c.result === 'unknown' && !skip.has(c.id) && age < 7 * DAY && op.code !== 'dns.deleted') {
        if (row && row.rec.destination === op.after) continue;   // it is there after all
        const flag = { kind: 'unconfirmed', change: c, op };
        if (row) row.flag = flag; else out.push({ key: 'ghost:' + c.id + k, kind: 'ghost', name: op.name, full: full(d, op.name), type: op.type, value: op.after, flag });
      }
    }
  }
  for (const j of ctx.jobs.filter((x) => x.domainId === d.id && x.state === 'changed_elsewhere')) {
    const row = find(j.name, j.recordType), flag = { kind: 'elsewhere', job: j };
    if (row) row.flag = flag; else out.push({ key: 'ghost:job:' + j.id, kind: 'ghost', name: j.name, full: j.fullName, type: j.recordType, value: j.lastValue || '', flag });
  }
  return out;
}

function dnsPart(d, ctx, { full: fullTable, onOpen }) {
  const holder = h('div', { class: 'dm-dnsbody' });
  const addBtn = d.dnsProviderId ? h('button', { class: 'btn mini quiet icon-only', type: 'button', title: t('dn.new'), 'aria-label': t('dn.new'), onclick: () => recordDialog({ d, ctx }) }, icon('plus')) : null;
  const histBtn = d.dnsProviderId ? h('button', { class: 'btn mini quiet', type: 'button', onclick: () => historyDialog({ d, ctx }) }, icon('clock'), t('dn.history')) : null;
  const root = h('div', { class: 'dm-part' }, partHead(t('dm.part.dns'), histBtn, addBtn), holder);
  if (!d.dnsProviderId) { holder.append(h('p', { class: 'dm-empty' }, h('button', { class: 'dm-link', type: 'button', onclick: () => domainDialog({ ctx, domain: d, onDone: ctx.refresh }), text: t('dm.dns.none') }))); return root; }
  holder.append(h('p', { class: 'dm-empty', text: t('dm.dns.loading') }));
  loadDns(d).then((entry) => {
    if (!root.isConnected && !holder.isConnected) { /* a card that was redrawn meanwhile: nothing to paint, the cache stays */ }
    if (entry.error) { holder.replaceChildren(h('div', { class: 'dm-empty' }, quiet(errorText(entry.error)), h('button', { class: 'dm-link', type: 'button', text: t('common.retry'), onclick: () => { dnsCache.delete(d.id); ctx.refresh(); } }))); return; }
    const rows = rowsOf(d, ctx, entry);
    if (!rows.length) { holder.replaceChildren(h('p', { class: 'dm-empty', text: t('dn.empty') })); return; }
    if (!fullTable) {
      holder.replaceChildren(...[h('ul', { class: 'dm-list' }, rows.slice(0, 5).map((r) => h('li', { class: 'dm-li' + (r.flag ? ' flag' : '') },
        h('span', { class: 'dm-type', text: r.type }), h('span', { class: 'dm-li-main' }, h('span', { class: 'mono', text: r.full }), quiet(r.value)), owner(r)))), more(rows.length, 5, onOpen)].filter(Boolean));
      return;
    }
    const act = (r) => {
      if (r.kind === 'gone') return [{ label: t('dn.undo'), kind: 'main', run: () => undoDialog({ d, ctx, change: r.change }) }];
      if (r.flag) return [{ label: t('dn.clear'), kind: 'main', run: () => clearDialog({ d, ctx, row: r }) }];
      if (r.kind !== 'rec' || !r.rec.editable) return [];
      return [{ label: t('rt.edit'), icon: 'edit', run: () => recordDialog({ d, ctx, entry, row: r }) }, { label: t('common.delete'), icon: 'trash', kind: 'danger', run: () => deleteRecordDialog({ d, ctx, row: r }) }];
    };
    const tbl = table({
      label: t('dm.part.dns'), rows, rowKey: (r) => r.key, actions: act,
      columns: [
        { key: 'name', label: t('dn.col.name'), render: (r) => h('span', { class: 'dm-namecell' + (r.kind === 'gone' ? ' del' : '') }, h('span', { class: 'mono', text: r.full }), flagText(r)) },
        { key: 'type', label: t('dn.col.type'), phone: 'sub', render: (r) => h('span', { class: 'dm-type' + (r.kind === 'gone' ? ' del' : ''), text: r.type }) },
        { key: 'value', label: t('dn.col.value'), phone: 'sub', render: (r) => h('span', { class: 'mono dm-value' + (r.kind === 'gone' ? ' del' : ''), text: r.value }) },
        { key: 'owner', label: t('dn.col.owner'), phone: 'sub', render: (r) => owner(r, true) || '' },
      ],
    });
    holder.replaceChildren(tbl.el);
  });
  return root;
}

const flagText = (r) => (r.kind === 'gone' ? quiet(t('dn.goneAgo', { ago: fmtAgo(r.change.at) })) : r.flag ? h('span', { class: 'dm-flag', text: t(r.flag.kind === 'elsewhere' ? 'dn.flag.elsewhere' : 'dn.flag.unconfirmed') }) : null);
function owner(r, words = false) {
  if (!r.hang || !r.hang.any) return r.rec && r.rec.ownedByJob ? h('span', { class: 'dm-own', title: t('dn.owner.ddns') }, icon('refresh'), words ? t('dn.owner.ddns') : null) : null;
  const ddns = r.hang.jobs.length > 0 || (r.rec && r.rec.ownedByJob);
  return h('span', { class: 'dm-own', title: hangText(r.hang) }, icon(ddns ? 'refresh' : 'bolt'), words ? t(ddns ? 'dn.owner.ddns' : 'dn.owner.route') : null);
}

/* ---------- writing records ---------- */

const toRec = (r) => ({ id: r.id, name: r.name, type: r.type, priority: r.priority ?? null, destination: r.destination });

/** Preview, then apply with the digest of the preview. needAck() tells the dialog that the check box must be ticked (and returns whether it is). Resolves { out } or { stop: true }. */
async function writeOps(d, ops, { form, acked, needAck }) {
  let pv;
  try { pv = await api('POST', `/api/dns/${d.id}/preview`, { ops }); }
  catch (e) {
    if (e instanceof ApiError && e.fields && form) { showErrors(form, e); for (const c of Object.values(e.fields)) toast(dnsText(c), { kind: 'danger' }); return { stop: true }; }
    toast(errorText(e), { kind: 'danger' }); return { stop: true };
  }
  if (pv.confirmNames.length && !acked()) { needAck(pv); return { stop: true }; }
  try { return { out: await api('POST', `/api/dns/${d.id}/apply`, { ops, expect: pv.digest, confirm: pv.confirmNames }), pv }; }
  catch (e) { toast(errorText(e), { kind: 'danger' }); if (e instanceof ApiError && e.code === 'dns.changed_since_preview') dnsCache.delete(d.id); return { stop: true }; }
}
const resultNotice = (out) => h('div', { class: 'stack s' }, notice(t('records.result.' + out.result), out.result === 'applied' ? 'ok' : 'danger'),
  out.differing.length ? h('ul', { class: 'changes' }, out.differing.map((x) => h('li', { text: x }))) : null);

function recordDialog({ d, ctx, entry, row = null }) {
  const rec = row ? row.rec : null;
  const initial = rec || { name: '', type: 'A', destination: '' };
  const ttl = entry && entry.data ? entry.data.ttl : (dnsCache.get(d.id) || {}).data && dnsCache.get(d.id).data.ttl;
  const types = TYPES.map((x) => [x, x]);
  const typeField = field({ label: t('dn.col.type'), name: 'type', type: 'select', value: initial.type, options: types, search: false });
  const nameField = field({ label: t('dn.name'), name: 'name', value: initial.name === '@' ? '' : initial.name, placeholder: t('dn.name.ph', { domain: d.name }), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const valueField = field({ label: t('dn.col.value'), name: 'destination', value: initial.destination, placeholder: t('dn.value.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const ttlField = field({ label: 'TTL', name: 'ttl', value: ttl ? String(ttl) : '', placeholder: t('dn.ttl.ph'), disabled: true });
  const what = h('div', { class: 'stack s dn-what' });
  const ackBox = h('input', { type: 'checkbox' });
  const ack = h('label', { class: 'check dn-ack', hidden: true }, ackBox, h('span'));
  const result = h('div', { class: 'stack s' });
  let changed = false, hang = { any: false, routes: [], jobs: [] };
  const values = () => { const v = formValues(form); return { name: (v.name || '').trim().toLowerCase() || '@', type: v.type || initial.type, destination: (v.destination || '').trim() }; };
  const sync = () => {
    const v = values(), fullName = full(d, v.name);
    hang = hangOf(d, ctx, fullName, v.type);
    const keepsKey = rec && v.name.toLowerCase() === rec.name.toLowerCase() && v.type === rec.type;
    const after = v.destination || '…';
    const first = !rec ? t('dn.what.create', { type: v.type, name: fullName, after })
      : keepsKey ? t('dn.what.change', { type: v.type, name: fullName, before: rec.destination, after })
      : t('dn.what.move', { name: full(d, rec.name), type: rec.type, newName: fullName, newType: v.type, after });
    const lines = [h('p', { text: first })];
    lines.push(h('p', { text: t('dn.what.propagation', { minutes: Math.max(1, Math.ceil((ttl || 300) / 60)) }) }), h('p', { text: t('dn.what.readback') }), h('p', { text: t('dn.what.undo') }));
    const warn = rec && hang.any ? [notice(t('dn.warn.change', { what: hangText(hang) }), 'danger')] : [];
    what.replaceChildren(...warn, ...lines);
    const need = rec && hang.any;
    ack.hidden = !need && ack.hidden; if (need) ack.hidden = false;
    ack.lastChild.textContent = t('dn.ack.change');
  };
  const form = h('form', { class: 'form' }, h('div', { class: 'dialog-cols' },
    h('div', { class: 'dialog-col' }, typeField, nameField, valueField, ttlField),
    h('div', { class: 'dialog-col' }, h('h3', { class: 'section-title', text: t('dn.what') }), what, ack, result)));
  form.addEventListener('input', sync); form.addEventListener('change', sync);
  sync();
  const go = async () => {
    clearErrors(form);
    const v = values();
    if (!v.destination) { const f = valueField; f.classList.add('invalid'); const p = f.querySelector('.field-error'); p.replaceChildren(icon('alert'), h('span', { text: t('field.required') })); p.hidden = false; return false; }
    const after = { id: rec ? rec.id : undefined, name: v.name, type: v.type, priority: null, destination: v.destination };
    const moved = rec && (v.name.toLowerCase() !== rec.name.toLowerCase() || v.type !== rec.type);
    const ops = !rec ? [{ kind: 'create', after }] : moved ? [{ kind: 'delete', before: toRec(rec) }, { kind: 'create', after: { ...after, id: undefined } }] : [{ kind: 'update', before: toRec(rec), after }];
    const r = await writeOps(d, ops, { form, acked: () => ackBox.checked, needAck: (pv) => { ack.hidden = false; ack.lastChild.textContent = hang.any ? t('dn.ack.change') : t('dn.ack.names', { names: pv.confirmNames.join(', ') }); toast(t('dn.ack.missing'), { kind: 'danger' }); } });
    if (r.stop) return false;
    dnsCache.delete(d.id); changed = true;
    if (r.out.result === 'applied') { toast(t('records.result.applied'), { kind: 'ok' }); return true; }
    result.replaceChildren(resultNotice(r.out)); return false;
  };
  const dlg = openDialog({ title: rec ? t('records.edit') : t('dn.new'), body: form, size: 'l', onClose: () => { if (changed) ctx.refresh(); },
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('dn.write'), kind: 'primary', run: go }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

function deleteRecordDialog({ d, ctx, row }) {
  const rec = row.rec, hang = row.hang || hangOf(d, ctx, rec.fullName, rec.type);
  const ttl = (dnsCache.get(d.id) || {}).data && dnsCache.get(d.id).data.ttl;
  const box = h('input', { type: 'checkbox' });
  const result = h('div', { class: 'stack s' });
  let changed = false;
  const body = h('div', { class: 'stack' },
    h('p', { text: t('dn.delete.text', { type: rec.type, name: rec.fullName, value: rec.destination }) }),
    h('p', { class: 'muted', text: t('dn.delete.gone', { minutes: Math.max(1, Math.ceil((ttl || 300) / 60)) }) }),
    h('p', { class: 'muted', text: t('dn.what.undo') }),
    hang.any ? notice(t('dn.warn.delete', { what: hangText(hang) }), 'danger') : null,
    hang.any ? h('label', { class: 'check dn-ack' }, box, h('span', { text: t('dn.ack.delete') })) : null, result);
  const go = async () => {
    const r = await writeOps(d, [{ kind: 'delete', before: toRec(rec) }], { acked: () => box.checked || !hang.any, needAck: () => toast(t('dn.ack.missing'), { kind: 'danger' }) });
    if (r.stop) return false;
    dnsCache.delete(d.id); changed = true;
    if (r.out.result === 'applied') { toast(t('dn.deleted'), { kind: 'ok' }); return true; }
    result.replaceChildren(resultNotice(r.out)); return false;
  };
  const dlg = openDialog({ title: t('records.deleteTitle'), body, size: 'm', onClose: () => { if (changed) ctx.refresh(); }, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.delete'), kind: 'danger', run: go }] });
  const btn = dlg.el.querySelector('.dialog-foot-end .btn.danger');
  if (hang.any && btn) { btn.disabled = true; box.addEventListener('change', () => { btn.disabled = !box.checked; }); }
}

/** Undo of one change (the one in the history and the one in a deleted row): what would change, then apply. */
async function undoDialog({ d, ctx, change }) {
  let pv;
  try { pv = await api('POST', `/api/dns/changes/${change.id}/undo-preview`); } catch (e) { toast(errorText(e), { kind: 'danger' }); return; }
  const box = h('input', { type: 'checkbox' });
  const result = h('div', { class: 'stack s' });
  let changed = false;
  const body = h('div', { class: 'stack' }, h('ul', { class: 'changes' }, pv.changes.map((c) => h('li', { text: t(c.code, { name: c.name, type: c.type, before: c.before || '', after: c.after || '' }) }))),
    pv.warnings.length ? notice(pv.warnings.map((w) => t('warning.' + w.code, { subject: w.subject })).join(' '), 'danger') : null,
    pv.confirmNames.length ? h('label', { class: 'check dn-ack' }, box, h('span', { text: t('dn.ack.names', { names: pv.confirmNames.join(', ') }) })) : null, result);
  openDialog({ title: t('records.undoTitle'), body, size: 'm', onClose: () => { if (changed) ctx.refresh(); }, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('dn.undo'), kind: 'primary', run: async () => {
    if (pv.confirmNames.length && !box.checked) { toast(t('dn.ack.missing'), { kind: 'danger' }); return false; }
    try {
      const out = await api('POST', `/api/dns/changes/${change.id}/undo`, { expect: pv.digest, confirm: pv.confirmNames });
      dnsCache.delete(d.id); changed = true;
      if (out.result === 'applied') { toast(t('records.result.applied'), { kind: 'ok' }); return true; }
      result.replaceChildren(resultNotice(out)); return false;
    } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  } }] });
}

/** "Klären" for an unclear record: not confirmed (the answer could not be read back) or changed elsewhere (a DDNS name the provider holds another value for). */
function clearDialog({ d, ctx, row }) {
  const f = row.flag;
  const choice = (label, line, run, main) => h('button', { class: 'dn-choice' + (main ? ' main' : ''), type: 'button', onclick: async (e) => { e.currentTarget.disabled = true; try { await run(); } finally { e.currentTarget.disabled = false; } } },
    h('b', { text: label }), h('span', { text: line }));
  let dlg;
  const finish = (changed) => { dlg.close(); if (changed) ctx.refresh(); };
  let body;
  if (f.kind === 'unconfirmed') {
    const what = f.op.code === 'dns.created' ? t('dns.created', { type: row.type, name: row.full, after: f.op.after }) : t('dns.changed', { type: row.type, name: row.full, before: f.op.before, after: f.op.after });
    body = h('div', { class: 'stack' }, notice(t('dn.clear.unconfirmed', { what }), 'warn'),
      choice(t('dn.clear.look'), t('dn.clear.lookLine'), async () => { dnsCache.delete(d.id); finish(true); }, true),
      choice(t('dn.clear.resend'), t('dn.clear.resendLine'), async () => {
        const op = f.op.code === 'dns.created' ? { kind: 'create', after: { name: f.op.name, type: f.op.type, priority: null, destination: f.op.after } }
          : { kind: 'update', before: row.rec ? toRec(row.rec) : undefined, after: { id: row.rec ? row.rec.id : undefined, name: f.op.name, type: f.op.type, priority: null, destination: f.op.after } };
        const r = await writeOps(d, [op], { acked: () => true, needAck: () => {} });
        if (r.stop) return;
        dnsCache.delete(d.id); toast(t('records.result.' + r.out.result), { kind: r.out.result === 'applied' ? 'ok' : 'danger' }); finish(true);
      }),
      choice(t('dn.clear.forget'), t('dn.clear.forgetLine'), async () => { forget(f.change.id); finish(true); }));
  } else {
    const j = f.job, theirs = (j.stateDetail || '').startsWith('ddns.found ') ? j.stateDetail.slice(11) : null;
    const side = (label, value) => h('div', { class: 'dn-side' }, h('span', { class: 'dm-quiet', text: label }), h('b', { class: 'mono', text: value || '—' }));
    body = h('div', { class: 'stack' }, notice(t('dn.clear.elsewhere', { name: j.fullName }), 'warn'),
      h('div', { class: 'dn-sides' }, side(t('dn.clear.provider'), theirs || t('dn.clear.gone')), side(t('dn.clear.mine'), j.lastValue)),
      choice(t('dn.clear.takeTheirs'), t('dn.clear.takeTheirsLine'), async () => {
        try { await api('PUT', '/api/ddns-jobs/' + j.id, { intervalSeconds: j.intervalSeconds, keepOnMyAddress: j.keepOnMyAddress, enabled: false, confirm: true }); finish(true); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
      }, true),
      choice(t('dn.clear.writeMine'), t('dn.clear.writeMineLine'), async () => {
        try { await api('PUT', '/api/ddns-jobs/' + j.id, { intervalSeconds: j.intervalSeconds, keepOnMyAddress: true, enabled: j.enabled, confirm: true }); await api('POST', `/api/ddns-jobs/${j.id}/resume`); toast(t('ddns.resumed'), { kind: 'ok' }); finish(true); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
      }));
  }
  dlg = openDialog({ title: t('dn.clear.title', { name: row.full }), body, size: 'm', actions: [{ label: t('common.close'), kind: 'ghost' }] });
}

/** The timeline of the DNS changes of one domain: written, deleted (with undo), not confirmed, DDNS writes. */
async function historyDialog({ d, ctx }) {
  const holder = h('div', { class: 'stack' }, h('p', { class: 'muted', text: t('common.loading') }));
  const dlg = openDialog({ title: t('dn.history.title', { name: d.name }), body: holder, size: 'l', actions: [{ label: t('common.close'), kind: 'ghost' }] });
  try {
    const page = await api('GET', `/api/dns/changes?domain=${d.id}&limit=40`);
    if (!page.items.length) { holder.replaceChildren(emptyState({ icon: 'clock', title: t('records.history.empty') })); return; }
    const days = [], tone = { applied: 'ok', partial: 'warn', unknown: 'warn' };
    for (const c of page.items) {
      const label = dayLabel(c.at); let day = days[days.length - 1];
      if (!day || day.label !== label) { day = { label, items: [] }; days.push(day); }
      const undoable = c.result !== 'failed' && c.result !== 'sending' && !c.undoneBy && c.kind !== 'test' && c.kind !== 'ddns' && Date.now() - new Date(c.at).getTime() < DAY;
      day.items.push({ state: tone[c.result] || 'danger', title: c.changes.map((x) => t(x.code, { name: x.name, type: x.type, before: x.before || '', after: x.after || '' })).join(' · ') || '—', time: fmtTime(c.at),
        meta: [c.actorName, t('records.kind.' + c.kind), c.result === 'applied' ? '' : t('dn.result.' + c.result)].filter(Boolean).join(' · '),
        body: c.undoneBy ? chip(t('records.undone'), 'idle') : undoable ? h('button', { class: 'btn mini', type: 'button', onclick: () => { dlg.close(); undoDialog({ d, ctx, change: c }); } }, t('dn.undo')) : null });
    }
    holder.replaceChildren(timeline({ days, label: t('dn.history') }));
  } catch (e) { holder.replaceChildren(notice(errorText(e), 'danger')); }
}

/* ---------- the domain dialog ---------- */

export function domainDialog({ ctx, domain = null, onDone }) {
  const initial = domain || { name: '', certPlan: 'single', coverApex: true, challenge: 'http', enabled: true, dnsProviderId: null };
  let plan = initial.certPlan, challenge = initial.challenge, saved = false;
  const providers = ctx.providers;
  const opts = () => [['', t('domain.provider.none')], ...providers.map((p) => [p.id, p.label]), ['__new', '+ ' + t('domain.provider.new')]];
  const nameField = field({ label: t('domain.name'), name: 'name', value: initial.name, placeholder: t('domain.name.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const planTiles = choiceTiles({ name: 'certPlan', label: t('domain.plan'), value: plan, onchange: (v) => { plan = v; sync(); },
    options: [['wildcard', t('domain.plan.wildcard.short'), t('domain.plan.wildcard.line')], ['single', t('domain.plan.single.short'), t('domain.plan.single.line')]] });
  const apex = switchField({ label: t('domain.coverApex'), name: 'coverApex', checked: initial.coverApex });
  const chalTiles = choiceTiles({ name: 'challenge', label: t('domain.challenge'), value: challenge, onchange: (v) => { challenge = v; sync(); },
    options: [['dns', 'DNS', t('domain.challenge.dns.line')], ['http', 'HTTP', t('domain.challenge.http.line')]] });
  const providerField = field({ label: t('domain.provider'), name: 'dnsProviderId', type: 'select', value: initial.dnsProviderId || '', options: opts(), search: false,
    onchange: (v) => {
      if (v !== '__new') return;
      const dd = providerField.querySelector('.dd'); dd.value = '';
      providerDialog({ providers, domains: ctx.domains, onDone: async () => { const fresh = await loadAll('/api/dns-providers'); const added = fresh.find((p) => !providers.some((q) => q.id === p.id)); providers.splice(0, providers.length, ...fresh); dd.setOptions(opts()); if (added) dd.value = added.id; } });
    } });
  const extraField = field({ label: t('domain.extra'), name: 'extraWildcards', value: (initial.extraWildcards || []).join(', '), hint: '', placeholder: t('domain.extra.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const extraHint = extraField.querySelector('.field-hint');
  const hintNow = () => { const first = splitLabels(extraField.querySelector('input').value)[0] || t('domain.extra.example'); extraHint.textContent = t('domain.extra.hint', { label: first, domain: nameField.querySelector('input').value.trim().toLowerCase() || t('domain.name.ph') }); };
  extraField.querySelector('input').addEventListener('input', hintNow); nameField.querySelector('input').addEventListener('input', hintNow); hintNow();
  const sync = () => {
    const wild = plan === 'wildcard';
    if (wild) { challenge = 'dns'; const r = chalTiles.querySelector('input[value=dns]'); if (r) r.checked = true; }
    const http = chalTiles.querySelector('input[value=http]'); if (http) { http.disabled = wild; http.closest('.choice').classList.toggle('later', wild); }
    apex.hidden = !wild; providerField.hidden = challenge !== 'dns'; extraField.hidden = !wild;
  };
  const form = h('form', { class: 'form' }, nameField, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('domain.plan') }), planTiles), apex,
    h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('domain.challenge') }), chalTiles), providerField, extraField);
  sync();
  const save = async () => {
    clearErrors(form);
    const v = formValues(form);
    const body = { name: v.name, certPlan: plan, coverApex: plan === 'wildcard' ? !!v.coverApex : initial.coverApex, challenge, dnsProviderId: challenge === 'dns' && v.dnsProviderId && v.dnsProviderId !== '__new' ? v.dnsProviderId : null, enabled: initial.enabled,
      extraWildcards: plan === 'wildcard' && challenge === 'dns' ? splitLabels(v.extraWildcards) : [] };
    try { if (domain) await api('PUT', '/api/domains/' + domain.id, body); else await api('POST', '/api/domains', body); }
    catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
    saved = true; toast(t('domain.saved'), { kind: 'ok' });
  };
  const toggle = async () => { try { await api('PUT', '/api/domains/' + domain.id, { name: domain.name, certPlan: domain.certPlan, coverApex: domain.coverApex, challenge: domain.challenge, dnsProviderId: domain.dnsProviderId || null, enabled: !domain.enabled, extraWildcards: domain.extraWildcards || [] }); saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; } };
  const remove = async () => {
    if (!await confirmDialog({ title: t('domain.deleteTitle'), text: t('domain.deleteText', { name: domain.name }), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/domains/' + domain.id); toast(t('domain.deleted'), { kind: 'ok' }); openIds.delete(domain.id); saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const dlg = openDialog({ title: domain ? t('domain.edit') : t('domains.new'), body: form, size: 'm', onClose: () => { if (saved && onDone) onDone(); },
    actions: [...(domain ? [{ label: domain.enabled ? t('dm.disable') : t('dm.enable'), kind: 'ghost', side: 'start', run: toggle }, { label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/* ---------- the DDNS dialog ---------- */

function ddnsDialog({ ctx, domain, job = null, onDone }) {
  let kind = job ? job.recordType : 'A', every = job ? String(job.intervalSeconds) : '300', saved = false, timer = 0, token = 0;
  const first = h('div', { class: 'stack s dd-first', role: 'status' }, h('p', { class: 'muted', text: t('dd.first.wait') }));
  const typeTiles = choiceTiles({ name: 'recordType', label: t('dn.col.type'), value: kind, onchange: (v) => { kind = v; later(); }, options: [['A', 'A', t('dd.ipv4')], ['AAAA', 'AAAA', t('dd.ipv6')]] });
  if (job) for (const i of typeTiles.querySelectorAll('input')) i.disabled = true;
  const nameField = field({ label: t('dn.name'), name: 'name', value: job ? job.name : '', placeholder: t('dd.name.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false', disabled: !!job });
  const everySeg = segmented({ name: 'every', label: t('dd.every'), value: every, onchange: (v) => { every = v; }, options: [['60', t('dd.every.1')], ['300', t('dd.every.5')], ['900', t('dd.every.15')], ['3600', t('dd.every.60')]] });
  const keep = switchField({ label: t('dd.keep'), name: 'keepOnMyAddress', checked: !!(job && job.keepOnMyAddress), onchange: () => later() });
  const form = h('form', { class: 'form' }, h('div', { class: 'dialog-cols' },
    h('div', { class: 'dialog-col' }, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('dn.col.type') }), typeTiles), nameField, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('dd.every') }), everySeg), keep),
    h('div', { class: 'dialog-col' }, h('h3', { class: 'section-title', text: t('dd.first') }), first, h('p', { class: 'muted', text: t('ddns.hint') }))));
  const body = () => { const v = formValues(form); return { domainId: domain.id, name: job ? job.name : (v.name || '').toLowerCase(), recordType: kind, intervalSeconds: Number(every), keepOnMyAddress: !!v.keepOnMyAddress, enabled: job ? job.enabled : true }; };
  const preview = async () => {
    clearErrors(form);
    const mine = ++token;
    try {
      const p = await api('POST', '/api/ddns-jobs/preview', body());
      if (mine === token) first.replaceChildren(notice(t('ddns.first.' + p.action, { address: p.address || '', existing: p.existing || '' }), ['create', 'keep', 'change'].includes(p.action) ? 'info' : 'warn'), h('p', { class: 'muted', text: t('dd.twice') }));
      return p.action;
    } catch (e) { if (!(e instanceof ApiError)) throw e; if (mine === token) { first.replaceChildren(h('p', { class: 'muted', text: t('dd.first.wait') })); showErrors(form, e); } return null; }
  };
  const later = () => { clearTimeout(timer); if (!job && !(formValues(form).name || '').trim()) return; timer = setTimeout(preview, 700); };
  nameField.querySelector('input').addEventListener('input', later);
  if (job) preview();
  const save = async () => {
    const action = await preview();
    if (!action) return false;
    try { if (job) await api('PUT', '/api/ddns-jobs/' + job.id, { ...body(), confirm: true }); else await api('POST', '/api/ddns-jobs', { ...body(), confirm: true }); }
    catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
    saved = true; toast(t('ddns.saved'), { kind: 'ok' });
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('ddns.deleteTitle'), text: t('ddns.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/ddns-jobs/' + job.id); saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const pause = async () => {
    try { await api('PUT', '/api/ddns-jobs/' + job.id, { intervalSeconds: job.intervalSeconds, keepOnMyAddress: job.keepOnMyAddress, enabled: !job.enabled, confirm: true }); saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const dlg = openDialog({ title: job ? t('ddns.edit') : t('ddns.new'), body: form, size: 'l', onClose: () => { clearTimeout(timer); if (saved && onDone) onDone(); },
    actions: [...(job ? [{ label: job.enabled ? t('dd.pause') : t('dd.resume'), kind: 'ghost', side: 'start', run: pause }, { label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: job ? t('common.save') : t('ddns.create'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}
