/* DNS records of one domain (the tab "DNS-Einträge" of the page of a domain): the records as the provider holds them, a change is first collected as pending (a row marked "neu", "wird geändert",
 * "wird gelöscht"), then previewed and applied together with the digest of the preview (the safety of the old flow stays: the names to confirm, the warnings, "the zone changed after the preview").
 * Undo of a deleted record, "Klären" for an unclear one and the history are unchanged. A domain inside another domain's zone shows a text and a link instead of a table. */
import { t, tp, fmtAgo, hasKey } from '/base/i18n.js';
import { h, icon, api, field, formValues, showErrors, clearErrors, openDialog, toast, emptyState, errorText, ApiError, notice } from '/base/base.js';
import { table, timeline } from '/base/parts.js';
import { hostOf, targetText, dayLabel, fmtTime } from './common.js';
import { chip, quiet, domainDialog } from './domains.js';

const TYPES = ['A', 'AAAA', 'CNAME', 'TXT'];
const DAY = 86400000;
const dnsCache = new Map();                      // domain id -> { at, data, changes, error }: the records are read from the provider, never more than once a minute
const pendingBy = new Map();                     // domain id -> [{ id, kind, recId, ops, after, text }]: changes that wait for "Vorschau und anwenden" (kept while the page is open)
let chain = Promise.resolve();                   // one read after the other: a provider answers one login at a time
let seq = 0;
const enqueue = (fn) => (chain = chain.then(fn, fn));
const dnsText = (code) => (hasKey('field.' + code) ? t('field.' + code) : hasKey('err.' + code) ? t('err.' + code) : code);
const forgotten = () => { try { return new Set(JSON.parse(localStorage.getItem('caddy.dns.forgotten') || '[]')); } catch { return new Set(); } };
const forget = (id) => { try { localStorage.setItem('caddy.dns.forgotten', JSON.stringify([...forgotten().add(id)].slice(-200))); } catch { /* the choice is only a convenience */ } };
const full = (d, name) => (!name || name === '@' ? d.name : name + '.' + d.name);
const matchHost = (pattern, host) => pattern === host || (pattern.startsWith('*.') && host.endsWith(pattern.slice(1)) && host.length >= pattern.length);
export const forgetDns = (id) => dnsCache.delete(id);
export const pendingCount = (d) => (pendingBy.get(d.id) || []).length;

/** What hangs on a record name: routes that answer on it and DDNS jobs that keep it. */
function hangOf(d, ctx, fullName, type) {
  const name = fullName.toLowerCase(), byId = new Map(ctx.domains.map((x) => [x.id, x]));
  const rs = ctx.routes.filter((r) => r.enabled && byId.has(r.domainId)).map((r) => ({ r, host: hostOf(byId.get(r.domainId).name, r.label).toLowerCase() }))
    .filter((x) => (!type || ['A', 'AAAA', 'CNAME'].includes(type)) && (matchHost(x.host, name) || matchHost(name, x.host))).map((x) => ({ host: x.host, target: targetText(x.r) }));
  const js = ctx.jobs.filter((j) => j.domainId === d.id && j.fullName.toLowerCase() === name && (!type || j.recordType === type));
  return { routes: rs, jobs: js, any: rs.length > 0 || js.length > 0 };
}
const hangText = (hang) => [...hang.routes.map((x) => t('dn.hang.route', { host: x.host, target: x.target })), ...hang.jobs.map((j) => t('dn.hang.ddns', { name: j.fullName }))].join(' ');

/* ---------- reading ---------- */

function loadDns(d, { stale = false } = {}) {
  const c = dnsCache.get(d.id);
  if (c && (stale || Date.now() - c.at < 60000)) return Promise.resolve(c);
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

const flagText = (r) => (r.pend ? h('span', { class: 'dm-flag pend', text: t('dp.pend.' + r.pend.kind) })
  : r.kind === 'gone' ? quiet(t('dn.goneAgo', { ago: fmtAgo(r.change.at) })) : r.flag ? h('span', { class: 'dm-flag', text: t(r.flag.kind === 'elsewhere' ? 'dn.flag.elsewhere' : 'dn.flag.unconfirmed') }) : null);
function owner(r, words = false) {
  const own = [];
  if (r.kind === 'rec' && !r.rec.editable) own.push(h('span', { class: 'dm-own ro', title: t('dp.readonly.title') }, icon('eye'), words ? t('dp.readonly') : null));
  if (!r.hang || !r.hang.any) { if (r.rec && r.rec.ownedByJob) own.push(h('span', { class: 'dm-own', title: t('dn.owner.ddns') }, icon('refresh'), words ? t('dn.owner.ddns') : null)); return own.length ? h('span', { class: 'dm-owns' }, own) : null; }
  const ddns = r.hang.jobs.length > 0 || (r.rec && r.rec.ownedByJob);
  own.push(h('span', { class: 'dm-own', title: hangText(r.hang) }, icon(ddns ? 'refresh' : 'bolt'), words ? t(ddns ? 'dn.owner.ddns' : 'dn.owner.route') : null));
  return h('span', { class: 'dm-owns' }, own);
}

/* ---------- the tab ---------- */

/**
 * The tab of one domain. onState() is called when what the main bar offers may have changed (the records are read, a change is collected). Returns { el, canAdd(), add() }.
 */
export function dnsTab(d, ctx, { onState = () => {} } = {}) {
  const root = h('div', { class: 'stack dp-dns' });
  const st = { parent: null, ready: false };
  const pending = () => pendingBy.get(d.id) || [];
  const setPending = (list) => { if (list.length) pendingBy.set(d.id, list); else pendingBy.delete(d.id); paint({ stale: true }); onState(); };
  const queue = (item, replaceId) => {
    const list = pending().filter((x) => x.id !== replaceId);
    // a change of a record that is already waiting takes the place of the old one
    setPending([...list.filter((x) => !item.recId || x.recId !== item.recId), { ...item, id: replaceId || ++seq }]);
  };
  const add = () => { if (canAdd()) recordDialog({ d, ctx, onQueue: (item) => queue(item) }); };
  const canAdd = () => !!d.dnsProviderId && st.ready && !st.parent;
  const histBtn = () => h('button', { class: 'btn mini quiet', type: 'button', onclick: () => historyDialog({ d, ctx }) }, icon('clock'), t('dn.history'));

  async function paint({ stale = false } = {}) {
    if (!d.dnsProviderId) { root.replaceChildren(h('div', { class: 'panel dp-note' }, quiet(t('dm.dns.none')), h('button', { class: 'dm-link', type: 'button', text: t('dp.connect'), onclick: () => domainDialog({ ctx, domain: d, onDone: ctx.refresh }) }))); onState(); return; }
    if (!dnsCache.has(d.id) || !stale) root.replaceChildren(h('div', { class: 'panel dp-note' }, quiet(t('dm.dns.loading'))));
    const entry = await loadDns(d, { stale });
    if (entry.error) {
      st.ready = true; st.parent = entry.error instanceof ApiError && entry.error.code === 'dns.in_parent_zone' ? (ctx.domains.filter((x) => x.id !== d.id && d.name.endsWith('.' + x.name)).sort((a, b) => b.name.length - a.name.length)[0] || true) : null;
      if (st.parent) root.replaceChildren(h('div', { class: 'panel dp-note' }, h('p', { text: t('err.dns.in_parent_zone') }), st.parent !== true ? h('a', { class: 'btn mini', href: '#/domains/' + st.parent.id }, icon('globe'), t('dp.openParent', { name: st.parent.name })) : null));
      else root.replaceChildren(h('div', { class: 'panel dp-note' }, quiet(errorText(entry.error)), h('button', { class: 'dm-link', type: 'button', text: t('common.retry'), onclick: () => { dnsCache.delete(d.id); paint(); } })));
      onState(); return;
    }
    st.ready = true; st.parent = null;
    const rows = rowsOf(d, ctx, entry);
    overlay(rows, d);
    const provider = ctx.providers.find((p) => p.id === d.dnsProviderId);
    const list = pending();
    const bar = list.length ? h('div', { class: 'panel dp-pending', role: 'status' }, icon('clock'),
      h('div', { class: 'dp-pending-text' }, h('b', { text: tp('dp.pending', list.length) }), h('ul', { class: 'dp-pending-list' }, list.map((x) => h('li', { text: x.text })))),
      h('span', { class: 'grow' }),
      h('button', { class: 'btn mini quiet', type: 'button', onclick: () => setPending([]) }, t('dp.discard')),
      h('button', { class: 'btn mini main', type: 'button', onclick: () => applyDialog({ d, ctx, items: pending(), onDone: (cleared) => { if (cleared) { pendingBy.delete(d.id); } ctx.refresh(); } }) }, t('dp.review'))) : null;
    const act = (r) => {
      if (r.pend) return [...(r.pend.kind === 'delete' ? [] : [{ label: t('rt.edit'), icon: 'edit', run: () => recordDialog({ d, ctx, entry, row: r.rec ? r : null, pend: r.pend, onQueue: (item) => queue(item, r.pend.id) }) }]),
        { label: t('dp.revert'), icon: 'x', run: () => setPending(pending().filter((x) => x.id !== r.pend.id)) }];
      if (r.kind === 'gone') return [{ label: t('dn.undo'), kind: 'main', run: () => undoDialog({ d, ctx, change: r.change }) }];
      if (r.flag) return [{ label: t('dn.clear'), kind: 'main', run: () => clearDialog({ d, ctx, row: r }) }];
      if (r.kind !== 'rec' || !r.rec.editable) return [];
      return [{ label: t('rt.edit'), icon: 'edit', run: () => recordDialog({ d, ctx, entry, row: r, onQueue: (item) => queue(item) }) }, { label: t('common.delete'), icon: 'trash', kind: 'danger', run: () => deleteRecordDialog({ d, ctx, row: r, onQueue: (item) => queue(item) }) }];
    };
    const cls = (r) => (r.kind === 'gone' || (r.pend && r.pend.kind === 'delete') ? ' del' : '');
    const tbl = table({
      label: t('dm.part.dns'), rows, rowKey: (r) => r.key, actions: act,
      empty: { icon: 'list', title: t('dn.empty') },
      columns: [
        { key: 'name', label: t('dn.col.name'), render: (r) => h('span', { class: 'dm-namecell' + cls(r) }, h('span', { class: 'mono', text: r.full }), flagText(r)) },
        { key: 'type', label: t('dn.col.type'), phone: 'sub', render: (r) => h('span', { class: 'dm-type' + cls(r), text: r.type }) },
        { key: 'value', label: t('dn.col.value'), phone: 'sub', render: (r) => h('span', { class: 'mono dm-value' + cls(r), text: r.value }) },
        { key: 'owner', label: t('dn.col.owner'), phone: 'sub', render: (r) => owner(r, true) || '' },
      ],
    });
    root.replaceChildren(h('div', { class: 'dp-tabhead' }, h('b', { text: t('dp.records', { n: rows.filter((r) => r.kind === 'rec' || (r.pend && r.pend.kind === 'create')).length }) }),
      quiet(provider ? t('dp.direct', { provider: provider.label }) : ''), h('span', { class: 'grow' }), histBtn()), ...(bar ? [bar] : []), tbl.el);
    onState();
  }
  paint();
  return { el: root, canAdd, add, reload: () => { dnsCache.delete(d.id); return paint(); } };
}

/** The pending changes of a domain laid over the rows: a change of a record shows its new values, a new record is a row of its own, a deletion strikes the row through. */
function overlay(rows, d) {
  for (const item of pendingBy.get(d.id) || []) {
    const a = item.after, row = item.recId ? rows.find((r) => r.kind === 'rec' && r.rec.id === item.recId) : null;
    if (item.kind === 'create' || !row) { if (a) rows.push({ key: 'pend:' + item.id, kind: 'new', pend: item, name: a.name, full: full(d, a.name), type: a.type, value: a.destination, hang: null, flag: null }); continue; }
    row.pend = item;
    if (a) { row.full = full(d, a.name); row.type = a.type; row.value = a.destination; }
  }
}

/* ---------- writing records ---------- */

const toRec = (r) => ({ id: r.id, name: r.name, type: r.type, priority: r.priority ?? null, destination: r.destination });

/** Preview, then apply with the digest of the preview (used where the person decides in one step: "Noch einmal schicken"). Resolves { out } or { stop: true }. */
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

/**
 * The dialog of a record. Nothing is sent: "Vormerken" collects the change (onQueue) and it waits with the others for the preview. row: the record being changed; pend: a waiting change being edited
 * (its values are the start of the form).
 */
function recordDialog({ d, ctx, entry, row = null, pend = null, onQueue }) {
  const rec = row ? row.rec : null;
  const initial = pend && pend.after ? pend.after : rec || { name: '', type: 'A', destination: '' };
  const cached = entry || dnsCache.get(d.id) || {};
  const ttl = cached.data ? cached.data.ttl : null;
  const types = TYPES.map((x) => [x, x]);
  const typeField = field({ label: t('dn.col.type'), name: 'type', type: 'select', value: initial.type, options: types, search: false });
  const nameField = field({ label: t('dn.name'), name: 'name', value: initial.name === '@' ? '' : initial.name, placeholder: t('dn.name.ph', { domain: d.name }), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const valueField = field({ label: t('dn.col.value'), name: 'destination', value: initial.destination, placeholder: t('dn.value.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const ttlField = field({ label: t('dn.ttl'), name: 'ttl', value: ttl ? String(ttl) : '', placeholder: t('dn.ttl.ph'), disabled: true });
  const what = h('div', { class: 'stack s dn-what' });
  const ackBox = h('input', { type: 'checkbox' });
  const ack = h('label', { class: 'check dn-ack', hidden: true }, ackBox, h('span'));
  let hang = { any: false, routes: [], jobs: [] };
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
    lines.push(h('p', { text: t('dp.what.queued') }), h('p', { text: t('dn.what.propagation', { minutes: Math.max(1, Math.ceil((ttl || 300) / 60)) }) }), h('p', { text: t('dn.what.readback') }), h('p', { text: t('dn.what.undo') }));
    const warn = rec && hang.any ? [notice(t('dn.warn.change', { what: hangText(hang) }), 'danger')] : [];
    what.replaceChildren(...warn, ...lines);
    ack.hidden = !(rec && hang.any);
    ack.lastChild.textContent = t('dn.ack.change');
  };
  const form = h('form', { class: 'form' }, h('div', { class: 'dialog-cols' },
    h('div', { class: 'dialog-col' }, typeField, nameField, valueField, ttlField),
    h('div', { class: 'dialog-col' }, h('h3', { class: 'section-title', text: t('dn.what') }), what, ack)));
  form.addEventListener('input', sync); form.addEventListener('change', sync);
  sync();
  const go = async () => {
    clearErrors(form);
    const v = values();
    if (!v.destination) { const f = valueField; f.classList.add('invalid'); const p = f.querySelector('.field-error'); p.replaceChildren(icon('alert'), h('span', { text: t('field.required') })); p.hidden = false; return false; }
    if (rec && hang.any && !ackBox.checked) { toast(t('dn.ack.missing'), { kind: 'danger' }); return false; }
    const after = { id: rec ? rec.id : undefined, name: v.name, type: v.type, priority: null, destination: v.destination };
    const moved = rec && (v.name.toLowerCase() !== rec.name.toLowerCase() || v.type !== rec.type);
    const ops = !rec ? [{ kind: 'create', after }] : moved ? [{ kind: 'delete', before: toRec(rec) }, { kind: 'create', after: { ...after, id: undefined } }] : [{ kind: 'update', before: toRec(rec), after }];
    const fullName = full(d, v.name);
    const text = !rec ? t('dn.what.create', { type: v.type, name: fullName, after: v.destination })
      : moved ? t('dn.what.move', { name: full(d, rec.name), type: rec.type, newName: fullName, newType: v.type, after: v.destination })
      : t('dn.what.change', { type: v.type, name: fullName, before: rec.destination, after: v.destination });
    onQueue({ kind: rec ? 'update' : 'create', recId: rec ? rec.id : null, ops, after, text });
    return true;
  };
  const dlg = openDialog({ title: rec ? t('records.edit') : t('dn.new'), body: form, size: 'l', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('dp.queue'), kind: 'primary', run: go }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

function deleteRecordDialog({ d, ctx, row, onQueue }) {
  const rec = row.rec, hang = row.hang || hangOf(d, ctx, rec.fullName, rec.type);
  const ttl = (dnsCache.get(d.id) || {}).data && dnsCache.get(d.id).data.ttl;
  const box = h('input', { type: 'checkbox' });
  const body = h('div', { class: 'stack' },
    h('p', { text: t('dn.delete.text', { type: rec.type, name: rec.fullName, value: rec.destination }) }),
    h('p', { class: 'muted', text: t('dn.delete.gone', { minutes: Math.max(1, Math.ceil((ttl || 300) / 60)) }) }),
    h('p', { class: 'muted', text: t('dn.what.undo') }), h('p', { class: 'muted', text: t('dp.what.queued') }),
    hang.any ? notice(t('dn.warn.delete', { what: hangText(hang) }), 'danger') : null,
    hang.any ? h('label', { class: 'check dn-ack' }, box, h('span', { text: t('dn.ack.delete') })) : null);
  const go = async () => {
    if (hang.any && !box.checked) { toast(t('dn.ack.missing'), { kind: 'danger' }); return false; }
    onQueue({ kind: 'delete', recId: rec.id, ops: [{ kind: 'delete', before: toRec(rec) }], after: null, text: t('dp.what.delete', { type: rec.type, name: rec.fullName, value: rec.destination }) });
    return true;
  };
  const dlg = openDialog({ title: t('records.deleteTitle'), body, size: 'm', actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('dp.queueDelete'), kind: 'danger', run: go }] });
  const btn = dlg.el.querySelector('.dialog-foot-end .btn.danger');
  if (hang.any && btn) { btn.disabled = true; box.addEventListener('change', () => { btn.disabled = !box.checked; }); }
}

/**
 * "Vorschau und anwenden": all waiting changes of the domain are previewed together (the provider is read once), the person sees what would happen, the warnings and the names to confirm; "Schreiben" sends
 * exactly what was previewed (with its digest). If the zone changed meanwhile the server refuses and the preview is made again for the person to look at.
 */
async function applyDialog({ d, ctx, items, onDone }) {
  const ops = items.flatMap((i) => i.ops);
  const holder = h('div', { class: 'stack' }, h('p', { class: 'muted', text: t('dp.preview.loading') }));
  const box = h('input', { type: 'checkbox' });
  let pv = null, changed = false, cleared = false;
  const preview = async () => {
    pv = null; holder.replaceChildren(h('p', { class: 'muted', text: t('dp.preview.loading') }));
    try {
      pv = await api('POST', `/api/dns/${d.id}/preview`, { ops });
      box.checked = false;
      holder.replaceChildren(...[h('ul', { class: 'changes' }, pv.changes.map((c) => h('li', { text: t(c.code, { name: c.name, type: c.type, before: c.before || '', after: c.after || '' }) }))),
        pv.warnings.length ? notice(pv.warnings.map((w) => t('warning.' + w.code, { subject: w.subject })).join(' '), 'danger') : null,
        h('p', { class: 'muted', text: t('dn.what.readback') }), h('p', { class: 'muted', text: t('dn.what.undo') }),
        pv.confirmNames.length ? h('label', { class: 'check dn-ack' }, box, h('span', { text: t('dn.ack.names', { names: pv.confirmNames.join(', ') }) })) : null].filter(Boolean));
    } catch (e) {
      const codes = e instanceof ApiError && e.fields ? [...new Set(Object.values(e.fields))].map(dnsText).join(' ') : '';
      holder.replaceChildren(notice([errorText(e), codes].filter(Boolean).join(' '), 'danger'));
    }
  };
  const go = async () => {
    if (!pv) return false;
    if (pv.confirmNames.length && !box.checked) { toast(t('dn.ack.missing'), { kind: 'danger' }); return false; }
    try {
      const out = await api('POST', `/api/dns/${d.id}/apply`, { ops, expect: pv.digest, confirm: pv.confirmNames });
      dnsCache.delete(d.id); changed = true; cleared = true;
      if (out.result === 'applied') { toast(t('records.result.applied'), { kind: 'ok' }); return true; }
      holder.replaceChildren(resultNotice(out)); return false;
    } catch (e) {
      toast(errorText(e), { kind: 'danger' });
      if (e instanceof ApiError && e.code === 'dns.changed_since_preview') { dnsCache.delete(d.id); preview(); }
      return false;
    }
  };
  openDialog({ title: t('dp.apply.title', { name: d.name }), body: holder, size: 'l', onClose: () => { if (changed) onDone(cleared); }, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('dn.write'), kind: 'primary', run: go }] });
  preview();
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
