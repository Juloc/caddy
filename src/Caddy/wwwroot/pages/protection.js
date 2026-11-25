/* Protection: what the guard limited today, the blocks (by hand and automatic), what the rating suggests, and the rules with their switches. Phone first. */
import { t, fmtAgo, fmtDate, fmtNumber } from '/base/i18n.js';
import { h, icon, api, field, switchField, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, errorText, ApiError, badge, notice, emptyState, busy } from '/base/base.js';

const RULES = [
  { key: 'rate', fields: [['perMinute', 400, 60, 100000], ['minutes', 3, 2, 10]] },
  { key: 'errors', fields: [['minRequests', 40, 20, 10000], ['percent', 80, 50, 100]] },
  { key: 'scanner', fields: [['hits', 5, 3, 1000]] },
  { key: 'agent', fields: [['minRequests', 20, 10, 10000]] },
];
const setting = (k) => 'protection.' + k;
const put = (key, value) => (value === null || value === '' ? api('DELETE', '/api/instance-settings/' + key) : api('PUT', '/api/instance-settings/' + key, { value }));
const ruleText = (hit) => t('prot.rule.' + hit.rule, { a: fmtNumber(hit.a), b: fmtNumber(hit.b) });
const until = (b) => t('prot.until', { when: fmtDate(b.expiresAt) });

export async function protectionPage(me) {
  const admin = me.roles.includes('admin');
  const root = h('div', { class: 'page stack l' });
  const page = { title: t('nav.protection'), body: root };
  const load = async () => {
    const [status, blocks, trusted, stored] = await Promise.all([api('GET', '/api/protection'), api('GET', '/api/blocks'), api('GET', '/api/protection/trusted'),
      admin ? api('GET', '/api/instance-settings').then((r) => r.settings) : Promise.resolve({})]);
    root.replaceChildren(...[summary(status), status.fileError ? notice(t('prot.fileError'), 'warn') : null, status.guardLive === false ? notice(t('prot.noGuard'), 'danger') : null,
      suggestions(status, admin, load), blocksSection(blocks, admin, load), limiterSection(status, admin, load), eventsSection(status.events),
      admin ? rulesCard(stored, load) : null, admin ? trustedCard(trusted.items, load) : null].filter(Boolean));
  };
  await load();
  return page;
}

function summary(s) {
  const tile = (value, label) => h('div', { class: 'card stack s' }, h('div', { class: 'big', text: fmtNumber(value) }), h('div', { class: 'muted', text: label }));
  return h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('prot.today') }),
    h('div', { class: 'grid3' }, tile(s.limitedToday, t('prot.limited')), tile(s.clientsLimitedToday, t('prot.clients')), tile(s.activeBlocks, t('prot.active'))),
    h('p', { class: 'muted', text: s.autoOn ? t('prot.autoOn', { minutes: s.autoMinutes }) : t('prot.autoOff') }),
    s.limiterBlocksToday ? h('p', { class: 'muted', text: t('prot.limiterBlocks', { n: s.limiterBlocksToday }) }) : null);
}

function suggestions(s, admin, refresh) {
  if (!s.suggestions.length) return null;
  const row = (x) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-lead' }, icon('alert')),
    h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: x.address }), h('span', { class: 'row-sub', text: x.hits.map(ruleText).join(' · ') })),
    admin ? h('span', { class: 'row-end' }, h('button', { class: 'btn outline', type: 'button', onclick: () => blockDialog(x.address, x.hits.map(ruleText).join('; '), refresh) }, t('prot.block'))) : null));
  return h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('prot.suggest') }), h('p', { class: 'muted', text: t('prot.suggestHint') }), h('ul', { class: 'list' }, s.suggestions.map(row)));
}

function blocksSection({ active, history, activeTotal }, admin, refresh) {
  const release = async (b) => { try { await api('DELETE', '/api/blocks/' + b.id); toast(t('prot.released'), { kind: 'ok' }); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); } };
  const never = async (b) => {
    if (!await confirmDialog({ title: t('prot.neverTitle'), text: t('prot.neverText', { address: b.address }), confirmLabel: t('prot.never') })) return;
    try { await api('POST', `/api/blocks/${b.id}/trust`); toast(t('prot.neverDone'), { kind: 'ok' }); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  const why = (b) => b.source === 'auto' && b.rule ? t('prot.rule.' + b.rule, { a: fmtNumber(b.ruleNumbers[0] ?? 0), b: fmtNumber(b.ruleNumbers[1] ?? 0) }) : b.reason;
  const row = (b) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-lead' }, icon('lock')),
    h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: b.address }),
      h('span', { class: 'row-sub', text: [why(b), until(b), b.actorName && b.source === 'manual' ? t('prot.by', { name: b.actorName }) : ''].filter(Boolean).join(' · ') })),
    h('span', { class: 'row-end' }, badge(t('prot.source.' + b.source), b.source === 'manual' ? '' : 'warn'))),
    admin ? h('div', { class: 'cluster', style: 'padding: 0 var(--space-3) var(--space-2)' },
      h('button', { class: 'btn outline', type: 'button', onclick: () => release(b) }, t('prot.release')),
      b.source === 'auto' ? h('button', { class: 'btn ghost', type: 'button', onclick: () => never(b) }, t('prot.never')) : null) : null);
  return h('section', { class: 'stack s' },
    h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('prot.blocks') }),
      admin ? h('button', { class: 'btn ghost', type: 'button', onclick: () => blockDialog('', '', refresh) }, icon('plus'), t('prot.new')) : null),
    active.length ? h('ul', { class: 'list' }, active.map(row), activeTotal > active.length ? h('li', null, h('p', { class: 'muted', text: t('prot.showing', { n: active.length, total: activeTotal }) })) : null)
      : emptyState({ icon: 'shield', title: t('prot.noBlocks'), text: t('prot.noBlocksText') }),
    history.items.length ? h('details', { class: 'stack s' }, h('summary', { text: t('prot.history', { n: history.items.length }) }),
      h('ul', { class: 'list' }, history.items.map((b) => h('li', null, h('div', { class: 'row' }, h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: b.address }),
        h('span', { class: 'row-sub', text: [why(b), b.releasedAt ? t('prot.releasedAgo', { ago: fmtAgo(b.releasedAt) }) : t('prot.ranOut', { ago: fmtAgo(b.expiresAt) })].join(' · ') }))))))) : null);
}

function limiterSection(s, admin, refresh) {
  if (!s.limiterBlocks.length) return null;
  const reload = async () => {
    if (!await confirmDialog({ title: t('prot.reloadTitle'), text: t('prot.reloadText'), confirmLabel: t('prot.reload'), danger: true })) return;
    try { await api('POST', '/api/protection/reload-limiter'); toast(t('prot.reloaded'), { kind: 'ok' }); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  };
  return h('section', { class: 'stack s' }, h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('prot.limiterNow') }),
      admin ? h('button', { class: 'btn outline', type: 'button', onclick: reload }, icon('refresh'), t('prot.reload')) : null),
    h('p', { class: 'muted', text: t('prot.limiterNowHint') }),
    h('ul', { class: 'list' }, s.limiterBlocks.map((b) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-lead' }, icon('clock')),
      h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: b.address }), h('span', { class: 'row-sub', text: until({ expiresAt: b.until }) })))))));
}

function blockDialog(address, reason, refresh) {
  const form = h('form', { class: 'form' },
    field({ label: t('prot.address'), name: 'address', value: address, hint: t('prot.addressHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false', inputmode: 'text' }),
    field({ label: t('prot.reason'), name: 'reason', value: reason, autocomplete: 'off' }),
    field({ label: t('prot.minutes'), name: 'minutes', type: 'select', value: '60', options: [['15', t('prot.m15')], ['60', t('prot.m60')], ['360', t('prot.m360')], ['1440', t('prot.m1440')], ['10080', t('prot.m10080')], ['43200', t('prot.m43200')]], hint: t('prot.minutesHint') }));
  form.setAttribute('novalidate', '');
  const save = async () => {
    clearErrors(form);
    const v = formValues(form);
    try { await api('POST', '/api/blocks', { address: v.address, reason: v.reason, minutes: Number(v.minutes) }); }
    catch (e) { if (e instanceof ApiError) { if (e.fields && Object.keys(e.fields).length) showErrors(form, e); else toast(errorText(e), { kind: 'danger' }); return false; } throw e; }
    toast(t('prot.blocked'), { kind: 'ok' }); refresh();
  };
  openDialog({ title: t('prot.new'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('prot.block'), kind: 'primary', run: save }] });
}

function eventsSection(events) {
  if (!events.length) return null;
  return h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('prot.events') }),
    h('ul', { class: 'list' }, events.map((e) => h('li', null, h('div', { class: 'row' }, h('span', { class: 'row-lead' }, icon('activity')),
      h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: [t('prot.event.' + e.kind), e.address].filter(Boolean).join(' · ') }),
        h('span', { class: 'row-sub', text: [e.host, fmtAgo(e.at)].filter(Boolean).join(' · ') })))))));
}

function rulesCard(s, refresh) {
  const sw = (key, def) => s[key] === undefined ? def : s[key] === true;
  const ruleBlock = (r) => h('div', { class: 'stack s' },
    switchField({ label: t('prot.r.' + r.key), hint: t('prot.r.' + r.key + 'Hint'), name: setting(r.key + '.enabled'), checked: sw(setting(r.key + '.enabled'), true) }),
    h('div', { class: 'grid2' }, ...r.fields.map(([f, def, min, max]) => field({ label: t('prot.f.' + r.key + '.' + f), name: setting(`${r.key}.${f}`), type: 'number', value: s[setting(`${r.key}.${f}`)] ?? def, min, max, inputmode: 'numeric' }))));
  const form = h('form', { class: 'form' },
    switchField({ label: t('prot.auto'), hint: t('prot.autoHint'), name: setting('auto.enabled'), checked: s[setting('auto.enabled')] === true }),
    field({ label: t('prot.autoMinutes'), name: setting('auto.minutes'), type: 'number', value: s[setting('auto.minutes')] ?? 15, min: 1, max: 1440, inputmode: 'numeric', hint: t('prot.autoMinutesHint') }),
    h('h3', { class: 'card-title', text: t('prot.rules') }), h('p', { class: 'muted', text: t('prot.rulesHint') }),
    ...RULES.map(ruleBlock),
    field({ label: t('prot.extraPaths'), name: setting('scanner.extraPaths'), type: 'textarea', rows: 3, value: (s[setting('scanner.extraPaths')] || []).join('\n'), hint: t('prot.extraPathsHint'), autocapitalize: 'none', spellcheck: 'false' }),
    h('h3', { class: 'card-title', text: t('prot.limiter') }),
    switchField({ label: t('prot.limiterOn'), hint: t('prot.limiterHint'), name: 'guard.enabled', checked: sw('guard.enabled', true) }),
    h('div', { class: 'grid2' },
      field({ label: t('prot.g.requests'), name: 'guard.requests', type: 'number', value: s['guard.requests'] ?? 300, min: 120, max: 100000, inputmode: 'numeric', hint: t('prot.g.floor') }),
      field({ label: t('prot.g.window'), name: 'guard.window', type: 'select', value: s['guard.window'] ?? '1m', options: [['30s', '30 s'], ['1m', '1 min'], ['5m', '5 min']] })),
    field({ label: t('prot.allow'), name: 'protection.allowlist', type: 'textarea', rows: 3, value: (s['protection.allowlist'] || []).join('\n'), hint: t('prot.allowHint'), autocapitalize: 'none', spellcheck: 'false' }),
    h('div', { class: 'cluster' }, h('button', { class: 'btn primary', type: 'submit' }, t('common.save'))),
    h('p', { class: 'muted', text: t('prot.applyHint') }));
  form.setAttribute('novalidate', '');
  const lines = (v) => String(v || '').split('\n').map((x) => x.trim()).filter(Boolean);
  form.addEventListener('submit', async (e) => {
    e.preventDefault(); clearErrors(form);
    const v = formValues(form);
    try {
      await busy(form.querySelector('button[type=submit]'), (async () => {
        await put(setting('auto.enabled'), v[setting('auto.enabled')] ? true : null);
        await put(setting('auto.minutes'), v[setting('auto.minutes')] && Number(v[setting('auto.minutes')]) !== 15 ? Number(v[setting('auto.minutes')]) : null);
        for (const r of RULES) {
          await put(setting(r.key + '.enabled'), v[setting(r.key + '.enabled')] ? null : false);
          for (const [f, def] of r.fields) { const k = setting(`${r.key}.${f}`); await put(k, v[k] && Number(v[k]) !== def ? Number(v[k]) : null); }
        }
        const extra = lines(v[setting('scanner.extraPaths')]); await put(setting('scanner.extraPaths'), extra.length ? extra : null);
        await put('guard.enabled', v['guard.enabled'] ? null : false);
        await put('guard.requests', v['guard.requests'] && Number(v['guard.requests']) !== 300 ? Number(v['guard.requests']) : null);
        await put('guard.window', v['guard.window'] && v['guard.window'] !== '1m' ? v['guard.window'] : null);
        const allow = lines(v['protection.allowlist']); await put('protection.allowlist', allow.length ? allow : null);
      })());
      toast(t('common.saved'), { kind: 'ok' }); refresh();
    } catch (err) { if (err instanceof ApiError) toast(errorText(err), { kind: 'danger' }); else throw err; }
  });
  return h('section', { class: 'card stack' }, h('h2', { class: 'card-title', text: t('prot.settings') }), form);
}

function trustedCard(items, refresh) {
  const add = () => {
    const form = h('form', { class: 'form' }, field({ label: t('prot.address'), name: 'address', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }), field({ label: t('prot.note'), name: 'note', autocomplete: 'off' }));
    form.setAttribute('novalidate', '');
    openDialog({ title: t('prot.trustedAdd'), body: form, actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: async () => {
      clearErrors(form); const v = formValues(form);
      try { await api('POST', '/api/protection/trusted', { address: v.address, note: v.note }); } catch (e) { if (e instanceof ApiError) { if (e.fields && Object.keys(e.fields).length) showErrors(form, e); else toast(errorText(e), { kind: 'danger' }); return false; } throw e; }
      refresh();
    } }] });
  };
  const remove = async (a) => { try { await api('DELETE', '/api/protection/trusted/' + encodeURIComponent(a)); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); } };
  return h('section', { class: 'card stack' }, h('div', { class: 'cluster between' }, h('h2', { class: 'card-title', text: t('prot.trusted') }), h('button', { class: 'btn ghost', type: 'button', onclick: add }, icon('plus'), t('prot.trustedAdd'))),
    h('p', { class: 'muted', text: t('prot.trustedHint') }),
    items.length ? h('ul', { class: 'list' }, items.map((x) => h('li', null, h('div', { class: 'row' }, h('div', { class: 'row-main' }, h('span', { class: 'row-title', text: x.address }), h('span', { class: 'row-sub', text: x.note })),
      h('span', { class: 'row-end' }, h('button', { class: 'btn ghost', type: 'button', onclick: () => remove(x.address) }, t('common.delete'))))))) : null);
}
