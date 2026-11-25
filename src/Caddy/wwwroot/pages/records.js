/* DNS records of one domain: read live from the provider, changed only through a preview (what a wrong record does is taking a site off the net). */
import { t, fmtAgo } from '/base/i18n.js';
import { h, icon, api, field, formValues, showErrors, clearErrors, openDialog, toast, emptyState, errorText, ApiError, badge, notice } from '/base/base.js';
import { loadAll } from './common.js';

const TYPES = ['A', 'AAAA', 'CNAME', 'TXT'];
const dnsText = (code) => t('field.' + code) || t('err.' + code) || code;

export async function recordsPage(pages, { id }) {
  const domains = await loadAll('/api/domains');
  const domain = domains.find((d) => d.id === id);
  if (!domain) throw new ApiError(404, { error: 'not_found' });
  const head = { title: t('records.title', { name: domain.name }), sub: t('records.sub'), back: '#/domains' };
  let data;
  try { data = await api('GET', `/api/dns/${id}/records`); }
  catch (e) { return { ...head, body: emptyState({ icon: 'alert', title: t('records.unreachable'), text: errorText(e), action: { label: t('common.retry'), icon: 'refresh', run: () => pages.refresh() } }) }; }
  const refresh = () => pages.refresh();

  const row = (r) => h('li', null, h('div', { class: 'row' + (r.editable ? '' : ' off') },
    h('span', { class: 'row-lead' }, icon('globe')),
    h('button', { class: 'row-main row-button', type: 'button', disabled: !r.editable, onclick: () => editRecord(r) },
      h('span', { class: 'row-title', text: r.fullName }),
      h('span', { class: 'row-sub', text: `${r.type} · ${r.priority ? r.priority + ' ' : ''}${r.destination}` })),
    h('span', { class: 'row-end' },
      r.carriesRoute ? h('span', { class: 'chip on', title: t('records.route') }, icon('bolt'), h('span', { class: 'chip-text', text: t('records.routeChip') })) : null,
      r.ownedByJob ? h('span', { class: 'chip', title: t('records.job') }, icon('refresh'), h('span', { class: 'chip-text', text: t('records.jobChip') })) : null,
      !r.editable && !r.ownedByJob ? badge(t('records.readonly')) : null)));

  function editRecord(rec) {
    const initial = rec || { name: '', type: 'A', destination: '' };
    const form = h('form', { class: 'form' },
      h('div', { class: 'grid2' },
        field({ label: t('records.name'), name: 'name', value: initial.name === '@' ? '@' : initial.name, hint: t('records.nameHint', { domain: domain.name }), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
        field({ label: t('records.type'), name: 'type', type: 'select', value: initial.type, options: TYPES.map((x) => [x, x]) })),
      field({ label: t('records.destination'), name: 'destination', value: initial.destination, autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }));
    const op = (v, kind) => kind === 'delete' ? { kind, before: toRec(rec) }
      : { kind, before: rec && kind !== 'create' ? toRec(rec) : undefined, after: { id: kind === 'create' ? undefined : rec ? rec.id : undefined, name: v.name.trim() || '@', type: v.type, priority: null, destination: v.destination.trim() } };
    // a record that changes its name or type is another record: the old one is deleted (which asks for its name when a route uses it) and a new one made
    const opsOf = (v, kind) => {
      if (kind === 'update' && (v.name.trim().toLowerCase() || '@') !== rec.name.toLowerCase() || kind === 'update' && v.type !== rec.type) return [op(v, 'delete'), op(v, 'create')];
      return [op(v, kind)];
    };
    const go = (kind) => async () => {
      clearErrors(form);
      const ok = await reviewDialog({ title: kind === 'delete' ? t('records.deleteTitle') : rec ? t('records.edit') : t('records.new'), form, ops: opsOf(formValues(form), kind),
        preview: (ops) => api('POST', `/api/dns/${id}/preview`, { ops }),
        apply: (ops, expect, confirm) => api('POST', `/api/dns/${id}/apply`, { ops, expect, confirm }), refresh });
      return ok;
    };
    openDialog({ title: rec ? t('records.edit') : t('records.new'), body: form, wide: true,
      actions: [...(rec ? [{ label: t('common.delete'), kind: 'ghost danger', run: go('delete') }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('records.review'), kind: 'primary', run: go(rec ? 'update' : 'create') }] });
  }

  return {
    ...head,
    actions: [h('button', { class: 'btn primary', type: 'button', onclick: () => editRecord(null) }, icon('plus'), t('records.new'))],
    body: h('div', { class: 'page stack l' },
      data.records.length ? h('ul', { class: 'list' }, data.records.map(row)) : emptyState({ icon: 'globe', title: t('records.empty.title'), text: t('records.empty.text') }),
      data.ttl ? h('p', { class: 'muted', text: t('records.ttl', { seconds: data.ttl }) }) : null,
      h('p', { class: 'muted', text: t('records.propagation') }),
      historySection(id, refresh)),
  };
}

const toRec = (r) => ({ id: r.id, name: r.name, type: r.type, priority: r.priority ?? null, destination: r.destination });

/** The second step of every change: what would change, what to look at, the names to type, and Apply. A change that fails the rules says which field. */
export async function reviewDialog({ title, form, ops, preview, apply, refresh }) {
  let pv;
  try { pv = await preview(ops); }
  catch (e) {
    if (e instanceof ApiError && e.fields && form) { showErrors(form, e); for (const [k, c] of Object.entries(e.fields)) toast(dnsText(c), { kind: 'danger' }); return false; }
    toast(errorText(e), { kind: 'danger' }); return false;
  }
  const typed = pv.confirmNames.map((n) => field({ label: t('records.typeToConfirm', { name: n }), name: 'confirm:' + n, autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }));
  const result = h('div', { class: 'stack s' });
  const body = h('div', { class: 'stack' },
    h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('apply.changes') }),
      h('ul', { class: 'changes' }, pv.changes.map((c) => h('li', { text: t(c.code, { name: c.name, type: c.type, before: c.before || '', after: c.after || '' }) })))),
    pv.warnings.length ? h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('apply.warnings') }),
      h('ul', { class: 'changes' }, pv.warnings.map((w) => h('li', null, icon('alert'), h('span', { text: t('warning.' + w.code, { subject: w.subject }) }))))) : null,
    typed.length ? h('form', { class: 'form' }, notice(t('records.confirmHint'), 'warn'), ...typed) : null, result);
  let finished = false, done = false;
  return new Promise((resolve) => { openDialog({ title, body, wide: true, onClose: () => resolve(done), actions: [{ label: t('common.cancel'), kind: 'ghost' },
    { label: t('apply.apply'), kind: 'primary', run: async () => {
      if (finished) return true;
      const confirm = pv.confirmNames.filter((n) => (body.querySelector(`[name="confirm:${CSS.escape(n)}"]`) || { value: '' }).value.trim().toLowerCase() === n.toLowerCase());
      if (confirm.length !== pv.confirmNames.length) { toast(t('records.confirmMissing'), { kind: 'danger' }); return false; }
      try {
        const out = await apply(ops, pv.digest, confirm);
        const kind = out.result === 'applied' ? 'ok' : 'danger';
        result.replaceChildren(notice(t('records.result.' + out.result), kind), ...(out.differing.length ? [h('ul', { class: 'changes' }, out.differing.map((x) => h('li', { text: x })))] : []));
        if (out.result === 'applied') { toast(t('records.result.applied'), { kind: 'ok' }); done = true; refresh(); return true; }
        finished = true; refresh(); return false;
      } catch (e) { toast(errorText(e), { kind: 'danger' }); if (e instanceof ApiError && e.code === 'dns.changed_since_preview') refresh(); return false; }
    } }] }); });
}

function historySection(domainId, refresh) {
  const holder = h('div', null);
  api('GET', `/api/dns/changes?domain=${domainId}&limit=10`).then((page) => {
    holder.replaceChildren(page.items.length ? h('ul', { class: 'list' }, page.items.map((c) => h('li', null, h('div', { class: 'row' },
      h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: c.changes.map((x) => t(x.code, { name: x.name, type: x.type, before: x.before || '', after: x.after || '' })).join(' · ') || '—' }),
        h('span', { class: 'row-sub', text: `${fmtAgo(c.at)} · ${c.actorName} · ${t('records.kind.' + c.kind)}` })),
      h('span', { class: 'row-end' }, badge(t('records.result.' + c.result), c.result === 'applied' ? 'ok' : 'danger'),
        c.result !== 'failed' && !c.undoneBy && c.kind !== 'test' && c.kind !== 'ddns' ? h('button', { class: 'btn ghost', type: 'button', onclick: () => undo(c) }, t('records.undo')) : c.undoneBy ? badge(t('records.undone')) : null))))) : h('p', { class: 'muted', text: t('records.history.empty') }));
  }).catch((e) => holder.replaceChildren(h('p', { class: 'muted', text: errorText(e) })));
  const undo = (c) => reviewDialog({ title: t('records.undoTitle'), ops: [], preview: () => api('POST', `/api/dns/changes/${c.id}/undo-preview`),
    apply: (ops, expect, confirm) => api('POST', `/api/dns/changes/${c.id}/undo`, { expect, confirm }), refresh });
  return h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('history.title') }), holder);
}
