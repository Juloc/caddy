/* Routen (REDESIGN, "Routen"): a table as a tree, one folding block per domain (the domain itself, subdomains one level under it, paths under their host), markers as symbols,
 * selection, search and filters; a second tab "Verlauf" as a timeline; the route dialog (big, two columns). Anwenden is the dialog of apply.js. */
import { t, tp, fmtNumber, fmtDay } from '/base/i18n.js';
import { h, icon, api, field, switchField, segmented, choiceTiles, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError, notice } from '/base/base.js';
import { table, tabs, chips, timeline } from '/base/parts.js';
import { hostOf, loadAll, kindIcon, targetText, getStatus, mainBar, closeBar, codeText, fmtTime, changeText, revisionTitle } from './common.js';
import { openApply } from './apply.js';

const KINDS = ['proxy', 'redirect', 'answer', 'custom'];
// what the server says in words about a refused text (the code says what, the message says which)
const DETAILED = new Set(['custom.syntax', 'custom.handler', 'custom.matcher', 'custom.upstream', 'custom.transport']);
let search = '', filter = 'all';
const hostKey = (d, r) => hostOf(d.name, r.label).toLowerCase();
/** The public address of a route (null for '*': there is no one host to open). */
const publicUrl = (d, r) => (r.label === '*' ? null : 'https://' + hostKey(d, r) + (r.pathPrefix && r.pathPrefix !== '/' ? r.pathPrefix : ''));
/** The address of a proxy route's target, as the owner reaches it from the LAN. */
const targetUrl = (r) => (r.kind === 'proxy' && r.upstreamHost ? (r.upstreamTls ? 'https://' : 'http://') + r.upstreamHost + ':' + r.upstreamPort : null);
/** A link inside a table row: opens in a new tab and never also opens the route dialog (the row's own click). */
const rowLink = (href, label, ...children) => h('a', { class: 'rt-link', href, target: '_blank', rel: 'noopener noreferrer', title: label, onclick: (e) => e.stopPropagation(), onkeydown: (e) => e.stopPropagation() }, ...children);

/* ---------- the page ---------- */

export async function routesPage(pages, { tab = 'routes' } = {}) {
  const refresh = () => pages.refresh();
  const tabBar = tabs({ label: t('rt.tabs'), value: tab, items: [{ value: 'routes', label: t('nav.routes') }, { value: 'history', label: t('rt.history') }],
    onchange: (v) => { location.hash = v === 'routes' ? '#/routes' : '#/routes/history'; } });
  if (tab === 'history') { closeBar(); return { title: '', body: h('div', { class: 'page wide stack' }, h('div', { class: 'rt-bar' }, tabBar), await historyView(refresh)) }; }

  const [domains, routes, status, certs, stats] = await Promise.all([loadAll('/api/domains'), loadAll('/api/routes'), getStatus(), api('GET', '/api/certificates').catch(() => ({ items: [] })), api('GET', '/api/stats?period=24h').catch(() => ({ hosts: [] }))]);
  const pending = new Set(status.changes.filter((c) => c.id).map((c) => c.id));
  const counts = new Map((stats.hosts || []).map((x) => [x.host.toLowerCase(), x.requests]));
  const bar = mainBar({ pending: status.pendingChanges, onRoute: () => openRouteDialog({ onDone: refresh }), onDone: refresh });

  const certOf = (host) => {
    const wild = '*.' + host.split('.').slice(1).join('.');
    return certs.items.find((c) => c.subject.toLowerCase() === host) || certs.items.find((c) => c.subject.toLowerCase() === wild);
  };
  const matches = (r, d) => {
    if (search && !(hostOf(d.name, r.label) + r.pathPrefix).toLowerCase().includes(search.toLowerCase())) return false;
    if (filter === 'wait') return pending.has(r.id);
    if (filter === 'login') return r.protected;
    if (filter === 'apps') return !!r.madeBy;
    if (filter === 'off') return !r.enabled || !d.enabled;
    return true;
  };

  /* the tree of one domain: [the domain itself] > [subdomains] > [paths of a host] */
  function treeOf(d) {
    const mine = routes.filter((r) => r.domainId === d.id && matches(r, d));
    const byLabel = new Map();
    for (const r of mine) { if (!byLabel.has(r.label)) byLabel.set(r.label, []); byLabel.get(r.label).push(r); }
    const hostRow = (label, list) => {
      const own = list.find((r) => r.pathPrefix === '/');
      const paths = list.filter((r) => r !== own).sort((a, b) => a.pathPrefix.localeCompare(b.pathPrefix));
      const key = own ? own.id : 'host:' + d.id + ':' + label;
      return { id: key, kind: own ? 'host' : 'pseudo', route: own, domain: d, label, host: hostOf(d.name, label), children: paths.map((r) => ({ id: r.id, kind: 'path', route: r, domain: d, label, host: hostOf(d.name, label) })) };
    };
    const subs = [...byLabel.keys()].filter((l) => l !== '').sort((a, b) => (a === '*') - (b === '*') || a.localeCompare(b)).map((l) => hostRow(l, byLabel.get(l)));
    const apex = byLabel.has('') ? hostRow('', byLabel.get('')) : { id: 'apex:' + d.id, kind: 'empty', domain: d, label: '', host: d.name, children: [] };
    apex.children = [...apex.children, ...subs];
    return [apex];
  }
  const groupsNow = () => domains.map((d) => ({ d, rows: treeOf(d) })).filter(({ d, rows }) => (!search && filter === 'all') || (rows[0].route || rows[0].children.length)).map(({ d, rows }) => {
    const n = routes.filter((r) => r.domainId === d.id).length;
    return {
      id: d.id, title: d.name, count: n, rows, active: d.enabled, activeLabel: t('rt.domainActive', { name: d.name }),
      onAdd: () => openRouteDialog({ domainId: d.id, onDone: refresh }), addLabel: t('rt.addRoute', { name: d.name }),
      onActive: async (on) => { try { await api('PUT', '/api/domains/' + d.id, domainBody(d, on)); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); refresh(); } },
      menu: [
        { label: t('rt.domain.edit'), icon: 'edit', href: '#/domains/' + d.id + '/edit' },
        { label: t('rt.domain.stats'), icon: 'activity', href: '#/stats/' + encodeURIComponent(d.name) },
        { label: t('rt.domain.dns'), icon: 'list', href: '#/domains/' + d.id + '/records' },
        '-',
        { label: t('rt.domain.delete'), icon: 'trash', danger: true, run: () => deleteDomain(d) },
      ],
    };
  });
  async function deleteDomain(d) {
    if (!await confirmDialog({ title: t('domain.deleteTitle'), text: t('domain.deleteText', { name: d.name }), confirmLabel: t('common.delete'), danger: true })) return;
    try { await api('DELETE', '/api/domains/' + d.id); toast(t('domain.deleted'), { kind: 'ok' }); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  }

  /* ----- the cells ----- */
  const rowKeyOfHost = new Map();
  const mark = (row) => {
    const r = row.route, out = [];
    if (!r) return out;
    if (r.madeBy) out.push(h('span', { class: 'ap-made', title: t('rt.fromApp', { name: r.madeByLabel || '' }) }, icon('grid'), h('span', { text: t('rt.fromApp', { name: r.madeByLabel || '' }) })));
    if (r.protected) out.push(h('span', { class: 'rt-mark lock', title: t('rt.mark.login'), role: 'img', 'aria-label': t('rt.mark.login') }, icon('lock')));
    if (pending.has(r.id)) out.push(h('span', { class: 'rt-mark dot', title: t('rt.mark.pending'), role: 'img', 'aria-label': t('rt.mark.pending') }));
    const c = row.kind === 'host' && certOf(hostKey(row.domain, r));
    if (c && (c.state === 'warning' || c.state === 'critical' || c.state === 'expired')) {
      const days = c.state === 'expired' ? t('rt.mark.expired') : (c.daysLeft < 1 ? t('rt.mark.lessDay') : t('rt.mark.days', { n: c.daysLeft }));
      out.push(h('span', { class: 'rt-mark clock', title: t('rt.mark.cert', { when: days }), role: 'img', 'aria-label': t('rt.mark.cert', { when: days }) }, icon('clock'), h('span', { text: days })));
    }
    return out;
  };
  const hostCell = (row) => {
    const d = row.domain, r = row.route;
    if (row.kind === 'empty') return h('span', { class: 'rt-host rt-pseudo' }, h('span', { class: 'rt-icon quiet' }, icon('globe')), h('span', { class: 'rt-name' }, h('b', { text: d.name }), h('span', { class: 'rt-quiet', text: t('rt.noOwn') })));
    if (row.kind === 'pseudo') return h('span', { class: 'rt-host rt-pseudo' }, h('span', { class: 'rt-icon quiet' }, icon('globe')), h('span', { class: 'rt-name' }, ...hostParts(row)));
    const url = publicUrl(d, r);
    const name = (kids) => (url ? rowLink(url, t('rt.open.title', { url }), h('span', { class: 'rt-name' }, ...kids)) : h('span', { class: 'rt-name' }, ...kids));
    if (row.kind === 'path') return h('span', { class: 'rt-host' }, h('span', { class: 'rt-icon' }, icon(kindIcon[r.kind])), name([h('b', { class: 'mono', text: r.pathPrefix })]), ...mark(row));
    return h('span', { class: 'rt-host' }, h('span', { class: 'rt-icon' }, icon(kindIcon[r.kind])), name(hostParts(row)), ...mark(row));
  };
  const hostParts = (row) => row.label === '' ? [h('b', { text: row.domain.name })] : [h('b', { text: row.label }), h('span', { class: 'rt-dom', text: '.' + row.domain.name })];
  const targetCell = (row) => {
    const r = row.route;
    if (!r) return '';
    const tu = targetUrl(r);
    if (tu) return rowLink(tu, t('rt.open.title', { url: tu }), h('span', { class: 'rt-target', text: targetText(r) }));
    if (r.kind !== 'redirect') return h('span', { class: 'rt-target', text: targetText(r) });
    let host = '';
    try { host = new URL(r.redirectTarget.replace(/\{[^}]*\}/g, '')).hostname.toLowerCase(); } catch { /* a path or another text: no row to light */ }
    const chip = h('span', { class: 'rt-chip', tabindex: '0' }, icon('external'), h('span', { text: (r.redirectPermanent ? '301 ' : '302 ') + (host || r.redirectTarget) }));
    const lit = (on) => { const key = rowKeyOfHost.get(host); const tr = key && tbl.el.querySelector(`tr.t-row[data-key="${CSS.escape(key)}"]`); if (tr) tr.classList.toggle('lit', on); };
    chip.addEventListener('mouseenter', () => lit(true)); chip.addEventListener('mouseleave', () => lit(false)); chip.addEventListener('focus', () => lit(true)); chip.addEventListener('blur', () => lit(false));
    return chip;
  };

  const columns = [
    { key: 'host', label: t('rt.col.host'), render: hostCell },
    { key: 'target', label: t('rt.col.target'), render: targetCell, phone: 'sub' },
    { key: 'requests', label: t('rt.col.requests'), align: 'end', phone: 'hide', render: (row) => (row.route && row.kind !== 'path' && counts.has(hostKey(row.domain, row.route)) ? fmtNumber(counts.get(hostKey(row.domain, row.route))) : row.route && row.kind !== 'path' ? '0' : '') },
  ];
  const tbl = table({
    label: t('nav.routes'), columns, groups: indexed(groupsNow()),
    actions: (row) => row.route
      ? [...(publicUrl(row.domain, row.route) ? [{ label: t('rt.open'), icon: 'external', run: () => { window.open(publicUrl(row.domain, row.route), '_blank', 'noopener'); } }] : []), { label: t('rt.stats'), icon: 'activity', run: () => { location.hash = '#/stats/' + encodeURIComponent(hostKey(row.domain, row.route)); } }, { label: t('rt.edit'), icon: 'edit', run: () => openRouteDialog({ route: row.route, onDone: refresh }) }]
      : [{ label: t('rt.addRoute', { name: row.host }), icon: 'plus', run: () => openRouteDialog({ domainId: row.domain.id, label: row.label, onDone: refresh }) }],
    active: { label: t('rt.active'), get: (row) => (row.route ? row.route.enabled : true), set: async (row, on) => { if (!row.route) return; await api('PUT', '/api/routes/' + row.route.id, { ...row.route, enabled: on }); row.route.enabled = on; refresh(); } },
    onRowClick: (row) => (row.route ? openRouteDialog({ route: row.route, onDone: refresh }) : openRouteDialog({ domainId: row.domain.id, label: row.label, onDone: refresh })),
    selection: {
      actions: [
        { label: t('rt.enable'), icon: 'check', run: (rows, tb) => bulk(rows, 'enable', tb) },
        { label: t('rt.disable'), icon: 'power', run: (rows, tb) => bulk(rows, 'disable', tb) },
        { label: t('common.delete'), icon: 'trash', kind: 'danger', run: (rows, tb) => bulk(rows, 'delete', tb) },
      ],
    },
    empty: { icon: 'search', title: t('routes.none.title'), text: t('routes.none.text') },
  });
  function indexed(groups) {
    rowKeyOfHost.clear();
    const walk = (rows) => { for (const r of rows) { if (r.kind === 'host') rowKeyOfHost.set(r.host.toLowerCase(), r.id); walk(r.children || []); } };
    groups.forEach((g) => walk(g.rows));
    return groups;
  }
  async function bulk(rows, what, tb) {
    const list = rows.filter((r) => r.route);
    if (!list.length) return;
    if (what === 'delete' && !await confirmDialog({ title: t('rt.bulkDeleteTitle', { n: list.length }), text: t('route.deleteText'), confirmLabel: t('common.delete'), danger: true })) return;
    try {
      for (const r of list) {
        if (what === 'delete') await api('DELETE', '/api/routes/' + r.route.id);
        else await api('PUT', '/api/routes/' + r.route.id, { ...r.route, enabled: what === 'enable' });
      }
      tb.clearSelection();
      toast(t('rt.bulkDone', { n: list.length }), { kind: 'ok' });
    } catch (e) { toast(errorText(e), { kind: 'danger' }); }
    refresh();
  }

  /* ----- search and filters ----- */
  const redraw = () => tbl.set({ groups: indexed(groupsNow()) });
  const searchField = field({ label: t('rt.search'), name: 'q', type: 'search', value: search, placeholder: t('rt.search'), labelHidden: true, autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  searchField.querySelector('input').addEventListener('input', (e) => { search = e.target.value.trim(); redraw(); });
  const waiting = pending.size ? status.pendingChanges : 0;
  const fromApps = routes.filter((r) => r.madeBy).length;
  const filterChips = chips({ label: t('route.filter'), value: filter, onchange: (v) => { filter = v; redraw(); },
    items: [{ value: 'all', label: t('route.filter.all') }, { value: 'wait', label: waiting ? `${t('rt.filter.wait')} (${waiting})` : t('rt.filter.wait') }, { value: 'login', label: t('rt.filter.login'), icon: 'lock' }, ...(fromApps ? [{ value: 'apps', label: `${t('rt.filter.apps')} (${fromApps})`, icon: 'grid' }] : []), { value: 'off', label: t('route.filter.off') }] });

  const toolbar = h('div', { class: 'rt-bar' }, tabBar, h('div', { class: 'rt-search' }, searchField), filterChips);
  const empty = !routes.length
    ? emptyState({ icon: 'globe', title: t('routes.empty.title'), text: domains.length ? t('routes.empty.text') : t('routes.empty.noDomain'),
        action: domains.length ? { label: t('route.new'), icon: 'plus', run: () => openRouteDialog({ onDone: refresh }) } : { label: t('domains.new'), icon: 'plus', run: () => { location.hash = '#/domains'; } } })
    : null;
  return { title: '', body: h('div', { class: 'page wide stack' }, toolbar, empty && !domains.length ? empty : tbl.el, empty && domains.length ? empty : null) };
}

const domainBody = (d, enabled) => ({ name: d.name, certPlan: d.certPlan, coverApex: d.coverApex, challenge: d.challenge, dnsProviderId: d.dnsProviderId || null, enabled, extraWildcards: d.extraWildcards || [] });

/* ---------- the route dialog ---------- */

/**
 * Opens the route dialog. { route } edits one; { domainId, label } starts a new one for that domain (and host); nothing starts a new one with the first domain.
 * onDone() runs after the dialog closed because something was saved, deleted or switched.
 */
export async function openRouteDialog({ route = null, domainId, label, onDone } = {}) {
  const domains = await loadAll('/api/domains');
  if (!domains.length) { toast(t('routes.empty.noDomain'), { kind: 'danger' }); location.hash = '#/domains'; return; }
  if (route && route.madeBy) { openAppRouteDialog({ route, domains, onDone }); return; }
  const initial = route || { domainId: domainId || domains[0].id, label: label ?? '', pathPrefix: '/', kind: 'proxy', enabled: true, certSource: 'inherit', upstreamPort: 80, redirectPermanent: false, answerStatus: 200 };
  const nameOf = (id) => (domains.find((d) => d.id === id) || domains[0]).name;
  let mode = route ? (route.label === '*' ? 'all' : route.label === '' ? 'apex' : 'sub') : label === '' ? 'apex' : 'sub';
  let kind = initial.kind;
  let outcome = null;                       // what happened when the dialog closed: 'saved'
  let applyNow = true;                      // the main button saves and applies; "Nur speichern" in its menu only saves

  const subField = field({ label: t('rt.subdomain'), name: 'label', value: initial.label === '*' ? '' : initial.label, placeholder: t('rt.subdomain.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const domainField = field({ label: t('route.domain'), name: 'domainId', type: 'select', value: initial.domainId, options: domains.map((d) => [d.id, d.name]) });
  const pathField = field({ label: t('rt.path'), name: 'pathPrefix', value: initial.pathPrefix === '/' ? '' : initial.pathPrefix, placeholder: t('rt.path.ph'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const preview = h('div', { class: 'rt-preview', role: 'status' }, h('span', { class: 'rt-preview-label', text: t('rt.address') }), h('b', { class: 'mono' }));
  const modeSeg = segmented({ name: 'hostMode', label: t('rt.host'), value: mode, options: [['sub', t('rt.mode.sub')], ['apex', t('rt.mode.apex')], ['all', t('rt.mode.all')]], onchange: (v) => { mode = v; sync(); } });
  const dom = () => domainField.querySelector('input[name=domainId]').value;
  const sync = () => {
    subField.hidden = mode !== 'sub';
    const v = subField.querySelector('input').value.trim().toLowerCase();
    const host = mode === 'apex' ? nameOf(dom()) : mode === 'all' ? '*.' + nameOf(dom()) : (v ? v + '.' : '') + nameOf(dom());
    const p = pathField.querySelector('input').value.trim();
    preview.lastChild.textContent = 'https://' + host + (p ? (p.startsWith('/') ? p : '/' + p) : '');
  };
  subField.querySelector('input').addEventListener('input', sync);
  pathField.querySelector('input').addEventListener('input', sync);
  domainField.querySelector('input[name=domainId]').addEventListener('change', sync);

  const certField = field({ label: t('rt.cert'), name: 'certSource', type: 'select', value: initial.certSource, options: [['inherit', t('route.cert.inherit')], ['wildcard', t('route.cert.wildcard')], ['own', t('route.cert.own')]] });
  // who reaches the route: a section of its own below the two columns, so it is not read as one more detail of the address (the owner, 2026-11-28)
  const accessTiles = choiceTiles({ name: 'access', label: t('rt.access'), value: initial.protected ? 'login' : 'open',
    options: [['open', t('rt.access.open'), t('rt.access.open.line')], ['login', t('rt.access.login'), t('rt.access.login.line')]] });
  const accessSection = h('section', { class: 'rt-access stack s' }, h('span', { class: 'field-label', text: t('rt.access') }), accessTiles);

  const typeTiles = choiceTiles({ name: 'kind', label: t('rt.type'), value: kind, onchange: (v) => { kind = v; showKind(); },
    options: [['proxy', t('rt.type.proxy'), t('rt.type.proxy.line')], ['redirect', t('rt.type.redirect'), t('rt.type.redirect.line')], ['answer', t('rt.type.answer'), t('rt.type.answer.line')], ['custom', t('rt.type.custom'), t('rt.type.custom.line')]] });
  const noSpell = { autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' };
  const groups = {
    proxy: h('div', { class: 'stack' },
      h('div', { class: 'rt-target-row' }, field({ label: t('rt.target'), name: 'upstreamHost', value: initial.upstreamHost || '', placeholder: t('rt.target.ph'), ...noSpell }),
        field({ label: t('route.upstreamPort'), name: 'upstreamPort', type: 'number', value: initial.upstreamPort ?? '', inputmode: 'numeric', min: 1, max: 65535 })),
      switchField({ label: t('rt.tls'), name: 'upstreamTls', checked: !!initial.upstreamTls }),
      switchField({ label: t('rt.skipVerify'), name: 'upstreamTlsSkipVerify', checked: !!initial.upstreamTlsSkipVerify }),
      switchField({ label: t('rt.preserveHost'), name: 'preserveHost', checked: !!initial.preserveHost })),
    redirect: h('div', { class: 'stack' },
      field({ label: t('rt.redirectTo'), name: 'redirectTarget', value: initial.redirectTarget || '', placeholder: t('rt.redirectTo.ph'), ...noSpell }),
      switchField({ label: t('rt.permanent'), name: 'redirectPermanent', checked: !!initial.redirectPermanent })),
    answer: h('div', { class: 'stack' },
      field({ label: t('route.answerStatus'), name: 'answerStatus', type: 'number', value: initial.answerStatus ?? 200, inputmode: 'numeric', min: 100, max: 599 }),
      field({ label: t('route.answerBody'), name: 'answerBody', type: 'textarea', value: initial.answerBody || '', rows: 4, maxlength: 4096, placeholder: t('rt.body.ph') })),
    custom: h('div', { class: 'stack' },
      notice(t('route.customWarning'), 'warn'),
      field({ label: t('route.customText'), name: 'customText', type: 'textarea', value: initial.customText || '', rows: 9, maxlength: 16384, placeholder: t('rt.custom.ph'), spellcheck: 'false', autocapitalize: 'none' })),
  };
  function showKind() { for (const [name, el] of Object.entries(groups)) el.hidden = name !== kind; }
  showKind(); sync();

  const form = h('form', { class: 'form rt-form' },
    h('div', { class: 'dialog-cols' },
      h('div', { class: 'dialog-col' }, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('rt.host') }), modeSeg), subField, domainField, preview, pathField, certField),
      h('div', { class: 'dialog-col' }, h('div', { class: 'stack s' }, h('span', { class: 'field-label', text: t('rt.type') }), typeTiles), ...Object.values(groups))),
    accessSection);

  const save = async () => {
    clearErrors(form);
    const v = formValues(form);
    const p = (v.pathPrefix || '').trim();
    const body = { ...v, kind, label: mode === 'apex' ? '' : mode === 'all' ? '*' : (v.label || '').trim().toLowerCase(), pathPrefix: p ? (p.startsWith('/') ? p : '/' + p) : '/',
      domainId: dom(), enabled: route ? route.enabled : true, upstreamPort: v.upstreamPort ? Number(v.upstreamPort) : null, answerStatus: v.answerStatus ? Number(v.answerStatus) : null };
    body.protected = v.access === 'login';
    delete body.hostMode; delete body.access;
    try { if (route) await api('PUT', '/api/routes/' + route.id, body); else await api('POST', '/api/routes', body); }
    catch (e) {
      if (!(e instanceof ApiError)) throw e;
      showErrors(form, e);
      const shown = form.querySelector('.field[data-field="customText"] .field-error span');
      if (shown && DETAILED.has(e.code) && e.message) shown.textContent += ' ' + e.message;
      return false;
    }
    outcome = 'saved';
  };
  const toggle = async () => {
    try { await api('PUT', '/api/routes/' + route.id, { ...route, enabled: !route.enabled }); outcome = 'saved'; }
    catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('route.deleteTitle'), text: t('route.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/routes/' + route.id); toast(t('route.deleted'), { kind: 'ok' }); outcome = 'deleted'; }
    catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const dlg = openDialog({
    title: route ? t('route.edit') : t('route.new'), body: form, size: 'l',
    actions: [
      ...(route ? [{ label: route.enabled ? t('rt.disable') : t('rt.enable'), icon: route.enabled ? 'power' : 'play', kind: 'ghost', side: 'start', run: toggle }, { label: t('common.delete'), icon: 'trash', kind: 'ghost danger', side: 'start', run: remove }] : []),
      { label: t('common.cancel'), kind: 'ghost' },
      { label: t('rt.saveApply'), kind: 'primary', run: () => { applyNow = true; return save(); }, more: [{ label: t('rt.saveOnly'), icon: 'check', run: () => { applyNow = false; return save(); } }] },
    ],
    onClose: () => {
      if (!outcome) return;
      if (onDone) onDone();
      if (applyNow && outcome === 'saved') openApply({ onDone });
    },
  });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/* A route an app made belongs to the app: its fields are shown, not edited. The owner may switch it off or on and delete it (the app can ask for it again). */
function openAppRouteDialog({ route, domains, onDone }) {
  const d = domains.find((x) => x.id === route.domainId);
  let outcome = null;
  const toggle = async () => {
    try { await api('PUT', '/api/routes/' + route.id, { enabled: !route.enabled }); outcome = 'saved'; }
    catch (e) { toast(codeText(e.code, errorText(e)), { kind: 'danger' }); return false; }
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('route.deleteTitle'), text: t('rt.app.deleteText', { name: route.madeByLabel || '' }), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/routes/' + route.id); toast(t('route.deleted'), { kind: 'ok' }); outcome = 'deleted'; }
    catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  openDialog({
    title: t('route.edit'), size: 'm',
    body: h('div', { class: 'stack' }, notice(t('rt.app.note', { name: route.madeByLabel || '' }), 'info'),
      h('dl', { class: 'facts' },
        h('dt', { text: t('rt.col.host') }), h('dd', { class: 'mono', text: hostOf(d ? d.name : '', route.label) }),
        h('dt', { text: t('rt.col.target') }), h('dd', { class: 'mono', text: targetText(route) }),
        h('dt', { text: t('ap.mode') }), h('dd', { text: route.protected ? t('ap.mode.protected') : t('ap.mode.public') }),
        h('dt', { text: t('rt.app.madeBy') }), h('dd', { text: route.madeByLabel || '' }))),
    actions: [{ label: route.enabled ? t('rt.disable') : t('rt.enable'), kind: 'ghost', side: 'start', run: toggle }, { label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }, { label: t('common.close'), kind: 'primary' }],
    onClose: () => { if (outcome && onDone) onDone(); },
  });
}

/* ---------- Verlauf: a timeline of applies ---------- */

async function historyView(refresh) {
  const status = await getStatus();
  const wrap = h('div', { class: 'stack' });
  const more = h('button', { class: 'btn ghost wide', type: 'button', text: t('common.more'), hidden: true });
  const items = [];
  let next = null;
  const dayLabel = (v) => {
    const d = new Date(v), now = new Date();
    const same = (a, b) => a.toDateString() === b.toDateString();
    return same(d, now) ? t('rt.today') : same(d, new Date(now.getTime() - 86400000)) ? t('rt.yesterday') : fmtDay(d, { dateStyle: 'full' });
  };
  const tone = { applied: 'ok', applying: 'ok', rolled_back: 'warn' };
  function paint() {
    if (!items.length) { wrap.replaceChildren(emptyState({ icon: 'clock', title: t('history.empty') })); return; }
    const days = [];
    for (const r of items) {
      const label = dayLabel(r.createdAt);
      let day = days[days.length - 1];
      if (!day || day.label !== label) { day = { label, items: [] }; days.push(day); }
      const live = r.id === status.liveRevisionId;
      const reason = [codeText(r.errorCode), r.errorDetail].filter(Boolean).join(': ');
      const list = r.changes || [];
      const title = revisionTitle(r);
      day.items.push({
        state: tone[r.state] || 'danger', title, time: fmtTime(r.createdAt),
        meta: [r.actorName, t('rev.state.' + r.state)].filter(Boolean).join(' · '),
        body: h('div', { class: 'rt-rev' }, list.length ? h('ul', { class: 'rt-changes' }, list.map((c) => h('li', null, h('span', { text: changeText(c) }), c.before || c.after ? h('span', { class: 'rt-ba mono', text: [c.before, c.after].filter(Boolean).join(' → ') }) : null))) : null,
          reason && r.state !== 'applied' ? h('p', { class: 'rt-reason', text: reason }) : null,
          h('div', { class: 'rt-rev-actions' }, h('button', { class: 'btn mini quiet icon-only', type: 'button', title: t('history.detail'), 'aria-label': t('history.detail'), onclick: () => revisionDialog(r.id, { onChange: refresh }) }, icon('info')),
            r.state === 'applied' && r.kind !== 'adopt' && !live ? h('button', { class: 'btn mini quiet icon-only', type: 'button', title: t('history.back'), 'aria-label': t('history.back'), onclick: () => backTo(r.id, refresh) }, icon('refresh')) : null,
            live ? h('span', { class: 'rt-live', text: t('rt.liveNow') }) : null)),
      });
    }
    wrap.replaceChildren(timeline({ days, label: t('rt.history') }));
  }
  async function load() {
    const page = await api('GET', '/api/revisions?limit=20' + (next ? '&cursor=' + encodeURIComponent(next) : ''));
    items.push(...page.items); next = page.next; more.hidden = !next; paint();
  }
  more.addEventListener('click', () => load().catch((e) => toast(errorText(e), { kind: 'danger' })));
  await load();
  return h('div', { class: 'stack' }, wrap, more);
}

export const backTo = (id, onDone) => openApply({ title: t('history.backTitle'), previewUrl: `/api/revisions/${id}/preview`, applyUrl: `/api/revisions/${id}/back-to`, onDone });

export async function revisionDialog(id, opts = {}) {
  const { revision: r, steps } = await api('GET', '/api/revisions/' + id);
  const detail = [];
  if (r.errorCode || r.errorDetail) detail.push(notice([codeText(r.errorCode), r.errorDetail].filter(Boolean).join(': '), 'warn'));
  const body = h('div', { class: 'stack' }, ...detail,
    h('dl', { class: 'facts' },
      h('dt', { text: t('history.state') }), h('dd', { text: t('rev.state.' + r.state) }),
      h('dt', { text: t('history.when') }), h('dd', { text: new Date(r.createdAt).toLocaleString() }),
      h('dt', { text: t('history.who') }), h('dd', { text: r.actorName }),
      h('dt', { text: t('history.kind') }), h('dd', { text: t('rev.kind.' + r.kind) })),
    h('h3', { class: 'section-title', text: t('history.steps') }),
    h('ol', { class: 'steps' }, steps.map((s) => h('li', { class: 'step ' + s.state }, icon(s.state === 'ok' ? 'check-circle' : s.state === 'failed' ? 'x-circle' : 'circle'), h('span', { text: t('step.' + s.name) })))));
  openDialog({ title: t('history.detail'), body, size: 'm', actions: [{ label: t('common.close'), kind: 'ghost' }, ...(r.state === 'applied' && r.kind !== 'adopt' ? [{ label: t('history.back'), kind: 'primary', run: () => { backTo(id, opts.onChange); } }] : [])] });
}
