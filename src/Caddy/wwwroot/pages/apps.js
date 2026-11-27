/* Apps (milestone 7): the apps of the family that may ask this proxy for routes. A table whose rows fold open to the app's routes and its last calls; a dialog makes and
 * changes a grant; the key of an app is shown once in its own dialog. Draft A of the owner's choice. Everything an app sends (names, hosts, results) is shown as text only (SEC-05). */
import { t, fmtAgo, fmtDate, hasKey } from '/base/i18n.js';
import { h, icon, api, field, choiceTiles, switchField, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError, notice, copyText } from '/base/base.js';
import { table, chips } from '/base/parts.js';
import { loadAll, mainBar, codeText } from './common.js';

const DOOR = 'http://caddy-app:8080';
const stateTone = { active: 'ok', cert_pending: 'wait', asked: 'wait', removing: 'wait', refused: 'bad' };

/** The state of one route of an app in words (the reason of a refusal with it). */
// the usage bar: its width is set through the element, never as a style attribute (the base's CSP forbids inline styles, SEC-02)
const usageBar = (used, max) => { const fill = h('i'); fill.style.width = `${Math.min(100, Math.round((used / Math.max(1, max)) * 100))}%`; return h('span', { class: 'ap-bar' }, fill); };

export const stateText = (state, reason) => state === 'refused' && reason ? `${t('ap.state.refused')}: ${reasonText(reason)}` : t('ap.state.' + state);
export const reasonText = (code) => (hasKey('ap.reason.' + code) ? t('ap.reason.' + code) : code);
/** The result of a call as the door wrote it ("refused:name_not_allowed", "created", ...). */
const resultText = (r) => { const [head, tail] = r.split(':'); const base = hasKey('ap.res.' + head) ? t('ap.res.' + head) : head; return tail ? `${base}: ${reasonText(tail)}` : base; };
const callText = (a) => (hasKey('ap.call.' + a.call) ? t('ap.call.' + a.call) : a.call);

export async function appsPage(pages) {
  const refresh = () => pages.refresh();
  const [res, domains] = await Promise.all([api('GET', '/api/app-grants'), loadAll('/api/domains')]);
  const grants = res.items;
  const connect = () => grantDialog({ domains, onDone: refresh });
  mainBar({ addLabel: t('ap.add'), onRoute: connect });
  if (!grants.length) return { title: '', body: h('div', { class: 'page wide' }, emptyState({ icon: 'grid', title: t('ap.empty.title'), text: t('ap.empty.text'), action: { label: t('ap.add'), icon: 'plus', run: connect } })) };

  const rules = (g) => h('span', { class: 'ap-rules' },
    g.domains.map((d) => h('span', { class: 'ap-pill', text: d.name })),
    h('span', { class: 'ap-pill', text: g.anyName ? t('ap.anyName') : g.patterns.join(', ') }),
    h('span', { class: 'ap-pill', text: g.mode === 'protected' ? t('ap.mode.protected') : t('ap.mode.public') }));
  const columns = [
    { key: 'app', label: t('ap.col.app'), render: (g) => h('span', { class: 'ap-app' }, h('span', { class: 'ap-mark', text: (g.label || '?').slice(0, 1).toUpperCase() }),
      h('span', { class: 'ap-app-text' }, h('b', { text: g.label }), h('span', { text: `${g.name} · ${t('ap.target')} ${g.upstreamHost}:${g.upstreamPort}` }))) },
    { key: 'rules', label: t('ap.col.rules'), phone: 'hide', render: rules },
    { key: 'use', label: t('ap.col.routes'), phone: 'sub', render: (g) => h('span', { class: 'ap-use' }, h('span', null, h('b', { text: String(g.routesUsed) }), ' ' + t('ap.of', { max: g.maxRoutes }) + (g.waiting ? ' · ' + t('ap.waiting', { n: g.waiting }) : '')),
      usageBar(g.routesUsed, g.maxRoutes)) },
    { key: 'last', label: t('ap.col.last'), phone: 'hide', render: (g) => h('span', { class: g.lastCallAt ? 'ap-ok' : 'pv-quiet', text: g.lastCallAt ? fmtAgo(g.lastCallAt) : t('ap.never') }) },
  ];
  const detail = (g) => {
    const box = h('div', { class: 'ap-detail' }, h('p', { class: 'pv-quiet', text: t('common.loading') }));
    api('GET', '/api/app-grants/' + g.id).then((d) => {
      const routes = d.routes.length ? h('ul', { class: 'ap-list' }, d.routes.map((r) => h('li', null, h('span', { class: 'mono', text: r.host }), h('span', { class: 'ap-' + (stateTone[r.state] || 'wait'), text: stateText(r.state, r.reason) }))))
        : h('p', { class: 'pv-quiet', text: t('ap.noRoutes') });
      const calls = d.audit.length ? h('ul', { class: 'ap-list' }, d.audit.map((a) => h('li', { title: fmtDate(a.at) }, h('span', { text: [callText(a), a.host].filter(Boolean).join(' · ') }), h('span', { class: /^(unauthorized|rate_limited|refused)/.test(a.result) ? 'ap-bad' : '', text: `${fmtAgo(a.at)} · ${resultText(a.result)}` }))))
        : h('p', { class: 'pv-quiet', text: t('ap.noCalls') });
      box.replaceChildren(h('div', null, h('h3', { text: t('ap.routes') }), routes), h('div', null, h('h3', { text: t('ap.calls') }), calls));
    }).catch((e) => box.replaceChildren(h('p', { class: 'pv-quiet', text: errorText(e) })));
    return box;
  };
  const tbl = table({
    label: t('nav.apps'), columns, rows: grants, detail,
    actions: (g) => [{ label: t('ap.newKey'), kind: 'main', run: () => rotateDialog(g) }, { label: t('rt.edit'), icon: 'edit', run: () => grantDialog({ grant: g, domains, onDone: refresh }) }],
    active: {
      label: t('ap.active'), get: (g) => g.enabled,
      set: async (g, on) => {
        if (!on && !await confirmDialog({ title: t('ap.offTitle', { name: g.label }), text: t('ap.offText'), confirmLabel: t('ap.off') })) { refresh(); return; }
        await api('POST', `/api/app-grants/${g.id}/enabled`, { enabled: on });
        g.enabled = on; refresh();
      },
    },
  });
  return { title: '', body: h('div', { class: 'page wide stack' }, res.blocked ? notice(t('ap.blocked'), 'warn') : null, tbl.el) };
}

/* ---------- the key: shown once ---------- */

export function keyDialog({ title, key, onClose }) {
  const box = h('div', { class: 'ap-key mono', text: key });
  openDialog({
    title, size: 'm', onClose,
    body: h('div', { class: 'form' },
      h('p', { text: t('ap.key.where') }), h('p', { class: 'ap-addr' }, h('span', { text: t('ap.key.address') + ' ' }), h('span', { class: 'mono', text: DOOR })),
      box, h('p', { class: 'pv-note warn' }, icon('lock'), h('span', { text: t('ap.key.once') }))),
    actions: [{ label: t('ap.key.copy'), kind: 'ghost', run: () => { copyText(key); return false; } }, { label: t('ap.key.done'), kind: 'primary' }],
  });
}

/** "Neuer Schlüssel": asks how long the old one may live on, then shows the new one. */
export function rotateDialog(g) {
  let overlap = true;
  const tiles = choiceTiles({ name: 'overlap', label: t('ap.newKey'), value: 'yes', onchange: (v) => { overlap = v === 'yes'; },
    options: [['yes', t('ap.rotate.overlap'), t('ap.rotate.overlap.line')], ['no', t('ap.rotate.now'), t('ap.rotate.now.line')]] });
  openDialog({
    title: t('ap.rotate.title', { name: g.label }), size: 's', body: h('div', { class: 'form' }, h('p', { class: 'muted', text: t('ap.rotate.text') }), tiles),
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('ap.newKey'), kind: 'primary', run: async () => {
      const r = await api('POST', `/api/app-grants/${g.id}/rotate-key`, { overlap });
      setTimeout(() => keyDialog({ title: t('ap.key.title', { name: g.label }), key: r.key }), 0);
    } }],
  });
}

/* ---------- the dialog ---------- */

export function grantDialog({ grant = null, domains, onDone }) {
  let saved = false, names = grant && grant.anyName ? 'any' : 'list';
  let made = null;
  const g = grant;
  const sub = (v) => (g ? '' : v);
  const form = h('form', { class: 'form' });
  const domainItems = domains.map((d) => ({ value: d.id, label: d.name + (d.certPlan === 'wildcard' ? ' · *' : '') }));
  const domainChips = chips({ label: t('ap.domains'), items: domainItems, multiple: true, value: g ? g.domains.map((d) => d.id) : [] });
  const domainField = h('div', { class: 'field', dataset: { field: 'domainIds' } }, h('span', { class: 'field-label', text: t('ap.domains') }), domainChips, h('p', { class: 'field-hint', text: t('ap.domains.hint') }), h('p', { class: 'field-error', hidden: true }));
  const patterns = field({ label: t('ap.patterns'), name: 'patterns', value: g ? g.patterns.join(', ') : '', placeholder: t('ap.patterns.ph'), hint: t('ap.patterns.hint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' });
  const warn = h('div', { class: 'pv-note warn' }, icon('alert'), h('span', { text: t('ap.any.warn') }));
  const showNames = () => { patterns.hidden = names === 'any'; warn.hidden = names !== 'any'; };
  const nameTiles = choiceTiles({ name: 'names', label: t('ap.names'), value: names, onchange: (v) => { names = v; showNames(); },
    options: [['list', t('ap.names.list'), t('ap.names.list.line')], ['any', t('ap.names.any'), t('ap.names.any.line')]] });
  const modeTiles = choiceTiles({ name: 'mode', label: t('ap.mode'), value: g ? g.mode : 'public', options: [['public', t('ap.mode.public'), t('ap.mode.public.line')], ['protected', t('ap.mode.protected'), t('ap.mode.protected.line')]] });
  const num = (label, name, value) => field({ label, name, type: 'number', value, inputmode: 'numeric', min: 1 });
  const limits = h('details', { class: 'ap-limits' }, h('summary', { text: t('ap.limits') }),
    h('div', { class: 'ap-row3' }, num(t('ap.maxRoutes'), 'maxRoutes', g ? g.maxRoutes : 20), num(t('ap.newPerDay'), 'newNamesPerDay', g ? g.newNamesPerDay : 20), num(t('ap.changesPerDay'), 'changesPerDay', g ? g.changesPerDay : 100)));
  const nn = { autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' };
  form.append(
    ...(g ? [h('p', { class: 'pv-note' }, icon('lock'), h('span', { text: t('ap.fixed', { name: g.name, target: `${g.upstreamHost}:${g.upstreamPort}`, mode: g.mode === 'protected' ? t('ap.mode.protected') : t('ap.mode.public') }) }))] : []),
    h('div', { class: 'ap-row2' }, ...(g ? [] : [field({ label: t('ap.name'), name: 'name', placeholder: t('ap.name.ph'), hint: t('ap.name.hint'), ...nn })]), field({ label: t('ap.label'), name: 'label', value: g ? g.label : '', placeholder: t('ap.label.ph'), autocomplete: 'off' })),
    ...(g ? [] : [h('div', { class: 'ap-row2' }, field({ label: t('ap.upstream'), name: 'upstreamHost', placeholder: t('ap.upstream.ph'), hint: t('ap.upstream.hint'), ...nn }), field({ label: t('route.upstreamPort'), name: 'upstreamPort', type: 'number', inputmode: 'numeric', min: 1, max: 65535 })),
      switchField({ label: t('rt.tls'), name: 'upstreamTls' })]),
    domainField, nameTiles, patterns, warn, ...(g ? [] : [modeTiles]), limits);
  showNames();
  const save = async () => {
    clearErrors(form);
    const v = formValues(form);
    const body = { name: v.name, label: v.label, upstreamHost: v.upstreamHost, upstreamPort: v.upstreamPort ? Number(v.upstreamPort) : null, upstreamTls: !!v.upstreamTls, mode: v.mode || (g && g.mode),
      domainIds: domainChips.get(), patterns: names === 'any' ? [] : (v.patterns || '').split(',').map((x) => x.trim()).filter(Boolean), anyName: names === 'any',
      maxRoutes: Number(v.maxRoutes) || null, newNamesPerDay: Number(v.newNamesPerDay) || null, changesPerDay: Number(v.changesPerDay) || null };
    try { if (g) await api('PUT', '/api/app-grants/' + g.id, body); else made = await api('POST', '/api/app-grants', body); }
    catch (e) { if (!(e instanceof ApiError)) throw e; if (e.fields && (e.fields.maxRoutes || e.fields.newNamesPerDay || e.fields.changesPerDay)) limits.open = true; showErrors(form, e); return false; }
    saved = true;
    toast(t('ap.saved'), { kind: 'ok' });
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('ap.deleteTitle', { name: g.label }), text: t('ap.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/app-grants/' + g.id); toast(t('ap.deleted'), { kind: 'ok' }); saved = true; }
    catch (e) { toast(codeText(e.code, errorText(e)), { kind: 'danger' }); return false; }   // grant.has_routes says: delete its routes first
  };
  const dlg = openDialog({
    title: g ? t('ap.edit') : t('ap.new'), body: form, size: 'l',
    onClose: () => { if (!saved) return; if (made) keyDialog({ title: t('ap.key.title', { name: made.grant.label }), key: made.key, onClose: onDone }); else if (onDone) onDone(); },
    actions: [...(g ? [{ label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: g ? t('common.save') : t('ap.connect'), kind: 'primary', run: save }],
  });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}
