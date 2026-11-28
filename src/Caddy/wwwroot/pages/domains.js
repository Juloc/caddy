/* Domains (REDESIGN, "Domains"; milestone 8): the list is one row per domain; a click opens the page of the domain (domain.js). Here are also the dialogs of a domain and of a DDNS job,
 * which the page of the domain uses, and the little helpers both share. */
import { t, tp, fmtAgo, fmtDay, hasKey } from '/base/i18n.js';
import { h, icon, api, field, switchField, choiceTiles, segmented, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError, notice } from '/base/base.js';
import { table, ring } from '/base/parts.js';
import { loadAll, mainBar, getStatus } from './common.js';
import { providerDialog } from './providers.js';

/** Why a DDNS job is not fine, in words: its state detail is a code and a value ("ddns.found 192.0.2.7"). */
export const detailOf = (j) => { if (!j.stateDetail || j.state === 'ok') return ''; const [code, ...rest] = j.stateDetail.split(' '); return hasKey('ddns.detail.' + code) ? t('ddns.detail.' + code, { value: rest.join(' ') }) : ''; };
/** The labels of the extra-wildcard field: separated by commas or spaces, lower case, without empty parts (the server decides what is valid). */
export const splitLabels = (text) => (text || '').toLowerCase().split(/[\s,;]+/).filter(Boolean);
export const quiet = (text) => h('span', { class: 'dm-quiet', text });
export const chip = (text, tone = '') => h('span', { class: ('dm-chip ' + tone).trim(), text });
export const certsOf = (d, certs) => certs.filter((c) => { const s = c.subject.toLowerCase(); return s === d.name || s === '*.' + d.name || s.endsWith('.' + d.name); });
/** The body that saves a domain as it is (a change of one field starts from it). */
export const domainBody = (d, over = {}) => ({ name: d.name, certPlan: d.certPlan, coverApex: d.coverApex, challenge: d.challenge, dnsProviderId: d.dnsProviderId || null, enabled: d.enabled, extraWildcards: d.extraWildcards || [], ...over });
/** The expiry of a certificate as a chip: grey while missing, green, amber under 14 days, raspberry when over. */
export function certChip(c) {
  if (c.state === 'missing') return chip(t('cert.state.missing'), 'idle');
  const n = c.daysLeft;
  return chip(n < 0 ? t('cert.state.expired') : n < 1 ? t('cert.lastDay') : t('dm.cert.days', { n }), n < 0 ? 'bad' : n < 14 ? 'warn' : 'ok');
}
/** The days to the next expiry of a domain's certificates (null when none is known). */
export function nextExpiry(mine) { const days = mine.filter((c) => typeof c.daysLeft === 'number' && c.state !== 'missing').map((c) => c.daysLeft); return days.length ? Math.min(...days) : null; }
export function expiryRing(next) {
  return next === null ? ring(0, 1, '', { text: '–', label: t('dm.ring.none') })
    : ring(Math.max(0, next), 90, next < 0 ? 'danger' : next < 14 ? 'warn' : '', { text: next < 0 ? '!' : String(next), label: next < 0 ? t('cert.state.expired') : tp('cert.daysLeft', next) });
}

/** What the pages of the domains need: the domains, providers, routes, certificates, DDNS jobs and the proxy status in one go. */
export async function loadCtx(refresh) {
  const [domains, providers, routes, status, certs, jobsResult] = await Promise.all([loadAll('/api/domains'), loadAll('/api/dns-providers'), loadAll('/api/routes'), getStatus(),
    api('GET', '/api/certificates').catch(() => ({ items: [] })), api('GET', '/api/ddns-jobs').catch(() => ({ items: [] }))]);
  return { domains, providers, routes, jobs: jobsResult.items, certs: certs.items, status, refresh };
}

/* ---------- the list ---------- */

export async function domainsPage(pages) {
  const refresh = () => pages.refresh();
  const ctx = await loadCtx(refresh);
  mainBar({ pending: ctx.status.pendingChanges, addLabel: t('domains.new'), onRoute: () => domainDialog({ ctx, onDone: refresh }), onDone: refresh });
  if (!ctx.domains.length) {
    return { title: '', body: h('div', { class: 'page' }, emptyState({ icon: 'globe', title: t('domains.empty.title'), text: t('domains.empty.text'), action: { label: t('domains.new'), icon: 'plus', run: () => domainDialog({ ctx, onDone: refresh }) } })) };
  }
  const rows = ctx.domains.map((d) => ({ id: d.id, d, certs: certsOf(d, ctx.certs), jobs: ctx.jobs.filter((j) => j.domainId === d.id), nRoutes: ctx.routes.filter((r) => r.domainId === d.id).length, provider: ctx.providers.find((p) => p.id === d.dnsProviderId) }));
  const open = (r) => { location.hash = '#/domains/' + r.id; };
  const tbl = table({
    label: t('nav.domains'), rows, rowKey: (r) => r.id, onRowClick: open,
    actions: (r) => [{ label: t('dm.stats'), icon: 'activity', run: () => { location.hash = '#/stats/' + encodeURIComponent(r.d.name); } }, { label: t('dm.edit'), icon: 'edit', run: () => domainDialog({ ctx, domain: r.d, onDone: refresh }) }],
    columns: [
      { key: 'name', label: t('domain.name'), render: (r) => h('span', { class: 'dm-namerow' + (r.d.enabled ? '' : ' off') }, expiryRing(nextExpiry(r.certs)), h('b', { text: r.d.name }), r.d.enabled ? null : chip(t('route.filter.off'), 'off')) },
      { key: 'plan', label: t('domain.plan'), render: (r) => h('span', { class: 'dm-chips' }, chip(t('domain.plan.' + r.d.certPlan + '.short')), chip(r.d.challenge === 'dns' ? 'DNS' + (r.provider ? ' · ' + r.provider.label : '') : 'HTTP')) },
      { key: 'certs', label: t('dm.part.certs'), render: (r) => { const n = nextExpiry(r.certs); const soon = r.certs.filter((c) => c.state !== 'missing' && typeof c.daysLeft === 'number').sort((a, b) => a.daysLeft - b.daysLeft)[0]; return soon ? h('span', { class: 'dm-chips' }, certChip(soon), quiet(soon.notAfter ? fmtDay(soon.notAfter) : '')) : quiet(n === null ? t('dm.cert.pendingShort') : ''); } },
      { key: 'routes', label: t('nav.routes'), render: (r) => tp('dm.routes', r.nRoutes) },
      { key: 'ddns', label: t('dm.part.ddns'), render: (r) => (r.jobs.length ? tp('dp.jobs', r.jobs.length) : quiet(t('dp.ddns.noneShort'))) },
    ],
  });
  return { title: '', body: h('div', { class: 'page stack' }, tbl.el) };
}

export async function setEnabled(d, enabled, done) {
  try { await api('PUT', '/api/domains/' + d.id, { name: d.name, certPlan: d.certPlan, coverApex: d.coverApex, challenge: d.challenge, dnsProviderId: d.dnsProviderId || null, enabled, extraWildcards: d.extraWildcards || [] }); done(); }
  catch (e) { toast(errorText(e), { kind: 'danger' }); }
}
export async function deleteDomain(d, done) {
  if (!await confirmDialog({ title: t('domain.deleteTitle'), text: t('domain.deleteText', { name: d.name }), confirmLabel: t('common.delete'), danger: true })) return;
  try { await api('DELETE', '/api/domains/' + d.id); toast(t('domain.deleted'), { kind: 'ok' }); done(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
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
    try { await api('DELETE', '/api/domains/' + domain.id); toast(t('domain.deleted'), { kind: 'ok' }); saved = true; } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const dlg = openDialog({ title: domain ? t('domain.edit') : t('domains.new'), body: form, size: 'm', onClose: () => { if (saved && onDone) onDone(); },
    actions: [...(domain ? [{ label: domain.enabled ? t('dm.disable') : t('dm.enable'), kind: 'ghost', side: 'start', run: toggle }, { label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/* ---------- the DDNS dialog ---------- */

export function ddnsDialog({ ctx, domain, job = null, onDone }) {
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
