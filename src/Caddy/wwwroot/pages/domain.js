/* The page of one domain (milestone 8, owner 2026-11-28): a head card (name, provider · proof · plan, pills for certificates, extra wildcards, routes and the DDNS address, "Bearbeiten"),
 * then the tabs DNS-Einträge | Zertifikate | DDNS | Routen, each using the whole width. The main bar offers what the tab adds ("+ DNS-Eintrag", "+ DDNS-Auftrag", "+ Route").
 * The records and their pending changes are dns.js; the dialogs of the domain and of a DDNS job are in domains.js. */
import { t, tp, fmtAgo, fmtDay } from '/base/i18n.js';
import { h, icon, api, field, formValues, showErrors, clearErrors, confirmDialog, toast, emptyState, errorText, ApiError } from '/base/base.js';
import { table, tabs } from '/base/parts.js';
import { hostOf, targetText, mainBar, closeBar, kindIcon } from './common.js';
import { chip, quiet, certChip, certsOf, detailOf, domainBody, domainDialog, ddnsDialog, loadCtx, splitLabels } from './domains.js';
import { dnsTab } from './dns.js';
import { openRouteDialog } from './routes.js';

const lastTab = new Map();                       // which tab a domain was left on (the page is drawn again after every change)
const TABS = ['dns', 'certs', 'ddns', 'routes'];

export async function domainPage(pages, { id, tab = null, edit = false }) {
  const refresh = () => pages.refresh();
  const ctx = await loadCtx(refresh);
  const d = ctx.domains.find((x) => x.id === id);
  const crumb = h('a', { class: 'dp-crumb', href: '#/domains' }, icon('left'), t('nav.domains'));
  if (!d) { closeBar(); return { title: '', back: '#/domains', body: h('div', { class: 'page stack' }, crumb, emptyState({ icon: 'globe', title: t('dp.missing.title'), text: t('dp.missing.text') })) }; }
  if (edit) setTimeout(() => { history.replaceState(null, '', '#/domains/' + d.id); domainDialog({ ctx, domain: d, onDone: refresh }); });

  const provider = ctx.providers.find((p) => p.id === d.dnsProviderId);
  const mine = { certs: certsOf(d, ctx.certs), jobs: ctx.jobs.filter((j) => j.domainId === d.id), routes: ctx.routes.filter((r) => r.domainId === d.id) };
  let current = TABS.includes(tab) ? tab : lastTab.get(d.id) || 'dns';

  /* ----- the head card ----- */
  const withDates = mine.certs.filter((c) => c.state !== 'missing' && c.notAfter);
  const first = withDates.slice().sort((a, b) => a.daysLeft - b.daysLeft)[0];
  const certPill = !mine.certs.length || !first ? chip(t('dp.cert.none'), 'idle')
    : chip(t(first.daysLeft < 0 ? 'dp.cert.expired' : 'dp.cert.until', { date: fmtDay(first.notAfter) }), first.daysLeft < 0 ? 'bad' : first.daysLeft < 14 ? 'warn' : 'ok');
  const ddnsValue = mine.jobs.find((j) => j.lastValue);
  const line = [provider ? provider.label : null, d.challenge === 'dns' ? t('dp.proof.dns') : t('dp.proof.http'), t('dp.plan.' + d.certPlan)].filter(Boolean).join(' · ');
  const head = h('section', { class: 'panel dp-head' },
    h('div', { class: 'dp-title' }, h('h2', { text: d.name }), h('p', { text: line })),
    h('div', { class: 'dp-facts' }, certPill, ...(d.extraWildcards || []).map((x) => chip('*.' + x + '.' + d.name, 'acc')), chip(tp('dm.routes', mine.routes.length)),
      ddnsValue ? chip('DDNS ' + ddnsValue.lastValue, 'ok') : chip(t('dp.ddns.none'), 'idle'), d.enabled ? null : chip(t('route.filter.off'), 'off')),
    h('button', { class: 'btn dp-edit', type: 'button', onclick: () => domainDialog({ ctx, domain: d, onDone: refresh }) }, icon('edit'), t('dp.edit')));

  /* ----- the tabs (each is made when it is first opened and then kept, so a half-written form or a loaded zone stays when you switch) ----- */
  const content = h('div', { class: 'dp-content' });
  const made = {};
  const dns = dnsTab(d, ctx, { onState: () => setBar() });
  made.dns = dns.el;
  const maker = { certs: () => certsTab(d, ctx, mine.certs), ddns: () => ddnsTab(d, ctx, mine.jobs), routes: () => routesTab(d, ctx, mine.routes) };
  const show = (v) => {
    current = v; lastTab.set(d.id, v);
    if (!made[v]) made[v] = maker[v]();
    content.replaceChildren(made[v]);
    setBar();
  };
  const tabBar = tabs({ label: t('dp.tabs'), value: current, items: [
    { value: 'dns', label: t('dm.part.dns') }, { value: 'certs', label: t('dm.part.certs'), count: mine.certs.length || null },
    { value: 'ddns', label: t('dm.part.ddns'), count: mine.jobs.length || null }, { value: 'routes', label: t('nav.routes'), count: mine.routes.length || null }], onchange: show });

  /* ----- the bar at the bottom ----- */
  function setBar() {
    const pend = ctx.status.pendingChanges;
    const add = current === 'dns' ? (dns.canAdd() ? { label: t('dp.addRecord'), run: () => dns.add() } : null)
      : current === 'ddns' ? (d.dnsProviderId && d.enabled ? { label: t('ddns.new'), run: () => ddnsDialog({ ctx, domain: d, onDone: refresh }) } : null)
      : current === 'routes' ? { label: t('bar.route'), run: () => openRouteDialog({ domainId: d.id, onDone: refresh }) } : null;
    if (!add && !pend) { closeBar(); return; }
    mainBar({ pending: pend, addLabel: add ? add.label : undefined, onRoute: add ? add.run : undefined, onDone: refresh });
  }

  content.replaceChildren(made.dns);
  if (current !== 'dns') show(current); else setBar();
  return { title: '', back: '#/domains', body: h('div', { class: 'page stack dp' }, crumb, head, tabBar, content) };
}

/* ---------- Zertifikate ---------- */

function certsTab(d, ctx, certs) {
  const check = async (btn) => {
    btn.disabled = true;
    try { await api('POST', '/api/certificates/check'); toast(t('cert.checked'), { kind: 'ok' }); ctx.refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); } finally { btn.disabled = false; }
  };
  const tbl = table({
    label: t('dm.part.certs'), rows: certs, rowKey: (c) => c.subject,
    empty: { icon: 'lock', title: t('dp.certs.none.title'), text: t('dm.cert.none') },
    columns: [
      { key: 'subject', label: t('dp.col.cert'), render: (c) => h('span', { class: 'mono', text: c.subject }) },
      { key: 'until', label: t('dp.col.until'), phone: 'sub', render: (c) => (c.notAfter ? t('cert.expires', { date: fmtDay(c.notAfter) }) : t('cert.notChecked')) },
      { key: 'state', label: t('dp.col.state'), phone: 'sub', render: (c) => certChip(c) },
    ],
  });
  // the extra wildcards: one certificate name each (*.os.example.com); only a wildcard domain proved by DNS can have them
  const can = d.certPlan === 'wildcard' && d.challenge === 'dns';
  const extra = field({ label: t('domain.extra'), name: 'extraWildcards', value: (d.extraWildcards || []).join(', '), placeholder: t('domain.extra.ph'), hint: '', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false', disabled: !can });
  const hint = extra.querySelector('.field-hint');
  const input = extra.querySelector('input');
  const hintNow = () => { if (hint) hint.textContent = t('domain.extra.hint', { label: splitLabels(input.value)[0] || t('domain.extra.example'), domain: d.name }); };
  input.addEventListener('input', hintNow); hintNow();
  const form = h('form', { class: 'form dp-extra' }, extra, can ? h('button', { class: 'btn', type: 'submit' }, t('common.save')) : h('p', { class: 'muted', text: t('dp.extra.na') }));
  form.addEventListener('submit', async (e) => {
    e.preventDefault(); clearErrors(form);
    try { await api('PUT', '/api/domains/' + d.id, domainBody(d, { extraWildcards: splitLabels(formValues(form).extraWildcards) })); toast(t('domain.saved'), { kind: 'ok' }); ctx.refresh(); }
    catch (err) { if (!(err instanceof ApiError)) throw err; showErrors(form, err); }
  });
  return h('div', { class: 'stack' },
    h('div', { class: 'dp-tabhead' }, h('b', { text: t('dm.part.certs') }), h('span', { class: 'grow' }), h('button', { class: 'btn mini quiet', type: 'button', onclick: (e) => check(e.currentTarget) }, icon('refresh'), t('cert.check'))),
    tbl.el, h('section', { class: 'panel dp-card' }, form));
}

/* ---------- DDNS ---------- */

function ddnsTab(d, ctx, jobs) {
  if (!d.dnsProviderId) return h('div', { class: 'panel dp-note' }, quiet(t('dm.ddns.noProvider')));
  const tone = (j) => (j.state === 'ok' ? 'ok' : j.state === 'new' ? 'idle' : j.state === 'uncertain' || j.state === 'error' ? 'warn' : 'bad');
  const toggle = async (j) => {
    try { await api('PUT', '/api/ddns-jobs/' + j.id, { intervalSeconds: j.intervalSeconds, keepOnMyAddress: j.keepOnMyAddress, enabled: !j.enabled, confirm: true }); toast(t(j.enabled ? 'dp.ddns.paused' : 'ddns.resumed'), { kind: 'ok' }); ctx.refresh(); }
    catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  const remove = async (j) => {
    if (!await confirmDialog({ title: t('ddns.deleteTitle'), text: t('ddns.deleteText'), confirmLabel: t('common.delete'), danger: true })) return;
    try { await api('DELETE', '/api/ddns-jobs/' + j.id); ctx.refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  const tbl = table({
    label: t('dm.part.ddns'), rows: jobs, rowKey: (j) => j.id,
    onRowClick: (j) => ddnsDialog({ ctx, domain: d, job: j, onDone: ctx.refresh }),
    empty: { icon: 'refresh', title: t('dp.ddns.empty.title'), text: t('ddns.hint'), action: d.enabled ? { label: t('ddns.new'), icon: 'plus', run: () => ddnsDialog({ ctx, domain: d, onDone: ctx.refresh }) } : undefined },
    actions: (j) => [{ label: t('rt.edit'), icon: 'edit', run: () => ddnsDialog({ ctx, domain: d, job: j, onDone: ctx.refresh }) },
      { label: j.enabled ? t('dd.pause') : t('dd.resume'), icon: j.enabled ? 'pause' : 'play', run: () => toggle(j) }, { label: t('common.delete'), icon: 'trash', kind: 'danger', run: () => remove(j) }],
    columns: [
      { key: 'name', label: t('dn.name'), render: (j) => h('span', { class: 'mono', text: j.fullName }) },
      { key: 'type', label: t('dn.col.type'), phone: 'sub', render: (j) => h('span', { class: 'dm-type', text: j.recordType }) },
      { key: 'value', label: t('dp.col.address'), phone: 'sub', render: (j) => h('span', { class: 'mono', text: j.lastValue || t('ddns.noValue') }) },
      { key: 'state', label: t('dp.col.state'), phone: 'sub', render: (j) => h('span', { class: 'dp-state' }, chip(j.enabled ? t('ddns.state.' + j.state) : t('dd.paused'), j.enabled ? tone(j) : 'idle'), detailOf(j) ? quiet(detailOf(j)) : null) },
      { key: 'ran', label: t('dp.col.checked'), phone: 'sub', render: (j) => quiet(j.lastRunAt ? t('ddns.ran', { ago: fmtAgo(j.lastRunAt) }) + ' · ' + t('dp.every', { n: Math.round(j.intervalSeconds / 60) }) : t('ddns.notRun')) },
    ],
  });
  return h('div', { class: 'stack' }, h('div', { class: 'dp-tabhead' }, h('b', { text: t('dm.part.ddns') })), tbl.el);
}

/* ---------- Routen ---------- */

function routesTab(d, ctx, routes) {
  const tbl = table({
    label: t('nav.routes'), rows: routes.slice().sort((a, b) => (a.label || '').localeCompare(b.label || '') || a.pathPrefix.localeCompare(b.pathPrefix)), rowKey: (r) => r.id,
    onRowClick: (r) => openRouteDialog({ route: r, onDone: ctx.refresh }),
    empty: { icon: 'list', title: t('dp.routes.empty'), action: { label: t('bar.route'), icon: 'plus', run: () => openRouteDialog({ domainId: d.id, onDone: ctx.refresh }) } },
    actions: (r) => [{ label: t('rt.stats'), icon: 'activity', run: () => { location.hash = '#/stats/' + encodeURIComponent(hostOf(d.name, r.label)); } }, { label: t('rt.edit'), icon: 'edit', run: () => openRouteDialog({ route: r, onDone: ctx.refresh }) }],
    columns: [
      { key: 'host', label: t('rt.col.host'), render: (r) => h('span', { class: 'rt-host' }, h('span', { class: 'rt-icon' }, icon(kindIcon[r.kind])), h('span', { class: 'rt-name' }, h('b', { text: hostOf(d.name, r.label) }), r.pathPrefix && r.pathPrefix !== '/' ? h('span', { class: 'rt-dom mono', text: r.pathPrefix }) : null)) },
      { key: 'target', label: t('rt.col.target'), phone: 'sub', render: (r) => h('span', { class: 'rt-target', text: targetText(r) }) },
      { key: 'state', label: t('dp.col.state'), phone: 'sub', render: (r) => h('span', { class: 'dm-chips' }, chip(r.enabled ? t('rt.active') : t('route.filter.off'), r.enabled ? 'ok' : 'off'), r.protected ? h('span', { class: 'rt-mark lock', title: t('rt.mark.login') }, icon('lock')) : null) },
    ],
  });
  return h('div', { class: 'stack' }, h('div', { class: 'dp-tabhead' }, h('b', { text: tp('dm.routes', routes.length) }), h('span', { class: 'grow' }), h('a', { class: 'btn mini quiet', href: '#/routes' }, icon('external'), t('dp.routes.open'))), tbl.el);
}
