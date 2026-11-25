/* Routes: the list by domain, the dialog to add or change one, the history of applies. */
import { t, tp, fmtDate } from '/base/i18n.js';
import { h, icon, api, field, switchField, segmented, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError, badge, notice } from '/base/base.js';
import { importDialog } from './import.js';
import { hostOf, loadAll, kindIcon, targetText, pendingBar, getStatus, stateBadge, codeText, when, changeText } from './common.js';

let filter = 'all';
const KINDS = ['proxy', 'redirect', 'answer', 'custom'];
// what the server says in words about a refused text (the code says what, the message says which)
const DETAILED = new Set(['custom.syntax', 'custom.handler', 'custom.matcher', 'custom.upstream', 'custom.transport']);

export async function routesPage(pages) {
  const [domains, routes, status] = await Promise.all([loadAll('/api/domains'), loadAll('/api/routes'), getStatus()]);
  pendingBar(status.pendingChanges);
  const byId = Object.fromEntries(domains.map((d) => [d.id, d]));
  const pending = new Set(status.changes.filter((c) => c.id).map((c) => c.id));
  const refresh = () => pages.refresh();

  const filtered = routes.filter((r) => filter === 'all' || (filter === 'on' ? r.enabled : !r.enabled));
  const listing = h('div', { class: 'stack l' });
  for (const d of domains) {
    const mine = filtered.filter((r) => r.domainId === d.id).sort((a, b) => a.label.localeCompare(b.label) || a.pathPrefix.localeCompare(b.pathPrefix));
    if (!mine.length) continue;
    listing.append(h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: d.name }), h('ul', { class: 'list' }, mine.map((r) => row(r, d)))));
  }

  function row(r, d) {
    const toggle = h('input', { type: 'checkbox', role: 'switch', 'aria-label': t('route.enabled') });
    toggle.checked = r.enabled;
    toggle.addEventListener('change', async () => {
      try { await api('PUT', '/api/routes/' + r.id, { ...r, enabled: toggle.checked }); refresh(); }
      catch (e) { toggle.checked = !toggle.checked; toast(errorText(e), { kind: 'danger' }); }
    });
    return h('li', null, h('div', { class: 'row' + (r.enabled ? '' : ' off') },
      h('span', { class: 'row-lead' }, icon(kindIcon[r.kind])),
      h('button', { class: 'row-main row-button', type: 'button', onclick: () => editRoute(r) },
        h('span', { class: 'row-title', text: hostOf(d.name, r.label) + (r.pathPrefix === '/' ? '' : r.pathPrefix) }),
        h('span', { class: 'row-sub', text: targetText(r) })),
      h('span', { class: 'row-end' },
        r.protected ? h('span', { class: 'chip on', title: t('route.protectedHint'), 'aria-label': t('route.protectedChip') }, icon('lock'), h('span', { class: 'chip-text', text: t('route.protectedChip') })) : null,
        pending.has(r.id) ? badge(t('route.pending'), 'accent') : null,
        h('label', { class: 'switch compact' }, toggle, h('span', { class: 'switch-track' })))));
  }

  function editRoute(route) {
    const domainOptions = domains.map((d) => [d.id, d.name]);
    const initial = route || { domainId: domainOptions[0] && domainOptions[0][0], label: '', pathPrefix: '/', kind: 'proxy', enabled: true, certSource: 'inherit', upstreamPort: 80, redirectPermanent: false, answerStatus: 200 };
    const kinds = h('div', null);
    const kindSeg = segmented({ name: 'kind', label: t('route.kind'), value: initial.kind, options: KINDS.map((k) => [k, t('route.kind.' + k), kindIcon[k]]), onchange: showKind });
    const groups = {
      proxy: h('div', { class: 'stack s' },
        h('div', { class: 'grid2' }, field({ label: t('route.upstreamHost'), name: 'upstreamHost', value: initial.upstreamHost || '', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
          field({ label: t('route.upstreamPort'), name: 'upstreamPort', type: 'number', value: initial.upstreamPort ?? '', inputmode: 'numeric', min: 1, max: 65535 })),
        switchField({ label: t('route.upstreamTls'), name: 'upstreamTls', checked: !!initial.upstreamTls }),
        switchField({ label: t('route.upstreamTlsSkipVerify'), hint: t('route.upstreamTlsSkipVerifyHint'), name: 'upstreamTlsSkipVerify', checked: !!initial.upstreamTlsSkipVerify }),
        switchField({ label: t('route.preserveHost'), hint: t('route.preserveHostHint'), name: 'preserveHost', checked: !!initial.preserveHost })),
      redirect: h('div', { class: 'stack s' },
        field({ label: t('route.redirectTarget'), name: 'redirectTarget', value: initial.redirectTarget || '', hint: t('route.redirectTargetHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
        switchField({ label: t('route.redirectPermanent'), name: 'redirectPermanent', checked: !!initial.redirectPermanent })),
      answer: h('div', { class: 'stack s' },
        field({ label: t('route.answerStatus'), name: 'answerStatus', type: 'number', value: initial.answerStatus ?? 200, inputmode: 'numeric', min: 100, max: 599 }),
        field({ label: t('route.answerBody'), name: 'answerBody', type: 'textarea', value: initial.answerBody || '', rows: 3, maxlength: 4096 })),
      custom: h('div', { class: 'stack s' },
        notice(t('route.customWarning'), 'warn'),
        field({ label: t('route.customText'), name: 'customText', type: 'textarea', value: initial.customText || '', rows: 8, maxlength: 16384, hint: t('route.customTextHint'), spellcheck: 'false', autocapitalize: 'none' })),
    };
    function showKind(k) { for (const [name, el] of Object.entries(groups)) el.hidden = name !== k; }
    kinds.append(...Object.values(groups));
    showKind(initial.kind);

    const form = h('form', { class: 'form' },
      field({ label: t('route.domain'), name: 'domainId', type: 'select', options: domainOptions, value: initial.domainId }),
      h('div', { class: 'grid2' },
        field({ label: t('route.label'), name: 'label', value: initial.label, hint: t('route.labelHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
        field({ label: t('route.pathPrefix'), name: 'pathPrefix', value: initial.pathPrefix, hint: t('route.pathPrefixHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' })),
      kindSeg, kinds,
      field({ label: t('route.certSource'), name: 'certSource', type: 'select', value: initial.certSource,
        options: [['inherit', t('route.cert.inherit')], ['wildcard', t('route.cert.wildcard')], ['own', t('route.cert.own')]], hint: t('route.certSourceHint') }),
      switchField({ label: t('route.protected'), hint: t('route.protectedHint'), name: 'protected', checked: !!initial.protected }),
      switchField({ label: t('route.enabled'), name: 'enabled', checked: initial.enabled }));

    const save = async () => {
      clearErrors(form);
      const v = formValues(form);
      const body = { ...v, upstreamPort: v.upstreamPort ? Number(v.upstreamPort) : null, answerStatus: v.answerStatus ? Number(v.answerStatus) : null };
      try { if (route) await api('PUT', '/api/routes/' + route.id, body); else await api('POST', '/api/routes', body); }
      catch (e) {
        if (!(e instanceof ApiError)) throw e;
        showErrors(form, e);
        // Caddy's own words (the line of a syntax error, the name of a handler that is not allowed) belong under the text
        const shown = form.querySelector('.field[data-field="customText"] .field-error span');
        if (shown && DETAILED.has(e.code) && e.message) shown.textContent += ' ' + e.message;
        return false;
      }
      toast(t('route.saved'), { kind: 'ok' });
      refresh();
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('route.deleteTitle'), text: t('route.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
      try { await api('DELETE', '/api/routes/' + route.id); toast(t('route.deleted'), { kind: 'ok' }); refresh(); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    };
    const dlg = openDialog({
      title: route ? t('route.edit') : t('route.new'), body: form, wide: true,
      actions: [...(route ? [{ label: t('common.delete'), kind: 'ghost danger', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }],
    });
    form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
  }

  const filterBar = segmented({ name: 'filter', label: t('route.filter'), value: filter, onchange: (v) => { filter = v; refresh(); },
    options: [['all', t('route.filter.all')], ['protected', t('route.filter.protected')], ['off', t('route.filter.off')]] });

  const empty = !routes.length
    ? emptyState({ icon: 'globe', title: t('routes.empty.title'), text: domains.length ? t('routes.empty.text') : t('routes.empty.noDomain'),
        action: domains.length ? { label: t('route.new'), icon: 'plus', run: () => editRoute(null) } : { label: t('domains.new'), icon: 'plus', run: () => { location.hash = '#/domains'; } } })
    : null;

  return {
    title: t('routes.title'), sub: t('routes.sub'),
    actions: [h('button', { class: 'btn ghost', type: 'button', onclick: () => importDialog(refresh) }, icon('download'), t('import.title')),
      ...(domains.length ? [h('button', { class: 'btn primary', type: 'button', onclick: () => editRoute(null) }, icon('plus'), t('route.new'))] : [])],
    body: h('div', { class: 'page stack l' }, routes.length ? filterBar : null, empty || (filtered.length ? listing : emptyState({ icon: 'search', title: t('routes.none.title'), text: t('routes.none.text') })), historySection()),
  };
}

/* ---------- applied changes ---------- */
function historySection() {
  const list = h('ul', { class: 'list' });
  const more = h('button', { class: 'btn ghost wide', type: 'button', text: t('common.more'), hidden: true });
  let next = null;
  const holder = h('div', null);
  async function load(fresh) {
    const page = await api('GET', '/api/revisions?limit=10' + (!fresh && next ? '&cursor=' + encodeURIComponent(next) : ''));
    if (fresh) list.replaceChildren();
    list.append(...page.items.map(revisionRow));
    next = page.next; more.hidden = !next;
    holder.replaceChildren(list.children.length ? list : h('p', { class: 'muted', text: t('history.empty') }));
  }
  more.addEventListener('click', () => load(false));
  load(true).catch((e) => holder.replaceChildren(h('p', { class: 'muted', text: errorText(e) })));
  return h('section', { class: 'stack s', id: 'history' }, h('h2', { class: 'section-title', text: t('history.title') }), holder, more);
}

export function revisionRow(r, opts = {}) {
  return h('li', null, h('button', { class: 'row row-button-wide', type: 'button', onclick: () => revisionDialog(r.id, opts) },
    h('span', { class: 'row-main' },
      h('span', { class: 'row-title', text: t('rev.kind.' + r.kind) + (r.reason ? ' · ' + r.reason : '') }),
      h('span', { class: 'row-sub', text: `${when(r.createdAt)} · ${r.actorName}` })),
    h('span', { class: 'row-end' }, stateBadge(r.state), icon('right'))));
}

export async function revisionDialog(id, opts = {}) {
  const { revision: r, steps } = await api('GET', '/api/revisions/' + id);
  const detail = [];
  if (r.errorCode || r.errorDetail) detail.push(h('div', { class: 'notice warn' }, icon('alert'), h('div', { class: 'notice-text', text: [codeText(r.errorCode), r.errorDetail].filter(Boolean).join(': ') })));
  const body = h('div', { class: 'stack' }, ...detail,
    h('dl', { class: 'facts' },
      h('dt', { text: t('history.state') }), h('dd', null, stateBadge(r.state)),
      h('dt', { text: t('history.when') }), h('dd', { text: fmtDate(r.createdAt) }),
      h('dt', { text: t('history.who') }), h('dd', { text: r.actorName }),
      h('dt', { text: t('history.kind') }), h('dd', { text: t('rev.kind.' + r.kind) })),
    h('h3', { class: 'section-title', text: t('history.steps') }),
    h('ol', { class: 'steps' }, steps.map((s) => h('li', { class: 'step ' + s.state }, icon(s.state === 'ok' ? 'check-circle' : s.state === 'failed' ? 'x-circle' : 'circle'), h('span', { text: t('step.' + s.name) })))));
  const back = async () => {
    let preview;
    try { preview = await api('POST', `/api/revisions/${id}/preview`); }
    catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    // what would change is shown first: a route that was open then is open again at once
    const lines = preview.changes.map((c) => changeText(c)).slice(0, 12);
    const text = [t('history.backText'), preview.changes.length ? lines.join(' · ') + (preview.changes.length > 12 ? ' …' : '') : t('apply.none.title'),
      ...preview.warnings.map((w) => t('warning.' + w.code, { subject: w.subject }))].join(' ');
    if (!await confirmDialog({ title: t('history.backTitle'), text, confirmLabel: t('history.back') })) return false;
    try {
      const out = await api('POST', `/api/revisions/${id}/back-to`, { expect: preview.digest, acceptDrift: preview.drift });
      toast(t('apply.outcome.' + out.state), { kind: out.state === 'applied' && !out.errorCode ? 'ok' : 'danger' });
      if (opts.onChange) opts.onChange(); else location.reload();
    } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  openDialog({ title: t('history.detail'), body, actions: [{ label: t('common.close'), kind: 'ghost' }, ...(r.state === 'applied' && r.kind !== 'adopt' ? [{ label: t('history.back'), kind: 'primary', run: back }] : [])] });
}
