/* Anbieter (REDESIGN, "Anbieter"): the DNS accounts as a table whose rows fold open to the account and the last calls to the provider; "Testen" reads, then writes
 * one test record and deletes it, the states change in place while it runs; the dialog makes and changes an account. */
import { t, fmtAgo, fmtDate } from '/base/i18n.js';
import { h, icon, api, field, passwordField, choiceTiles, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError } from '/base/base.js';
import { table } from '/base/parts.js';
import { withStepUp } from '/base/account.js';
import { loadAll, mainBar, codeText } from './common.js';

const READ = /(\.read|\.zone|^ddns\.check|^login\.check)$/, WRITE = /\.write$/;
const first = (calls, re) => calls.find((c) => re.test(c.what) || (c.what === 'login.failed' && re === READ));

export async function providersPage(pages) {
  const refresh = () => pages.refresh();
  const [providers, domains] = await Promise.all([loadAll('/api/dns-providers'), loadAll('/api/domains')]);
  const calls = Object.fromEntries(await Promise.all(providers.map(async (p) => [p.id, (await api('GET', `/api/dns-providers/${p.id}/calls?limit=200`).catch(() => ({ items: [] }))).items])));
  const using = (p) => domains.filter((d) => d.dnsProviderId === p.id);
  mainBar({ addLabel: t('pv.add'), onRoute: () => providerDialog({ providers, onDone: refresh }) });
  if (!providers.length) {
    return { title: '', body: h('div', { class: 'page wide' }, emptyState({ icon: 'key', title: t('pv.empty.title'), text: t('pv.empty.text'), action: { label: t('pv.add'), icon: 'plus', run: () => providerDialog({ providers, onDone: refresh }) } })) };
  }

  /* the states are nodes that live as long as the page: a test changes their text, nothing is drawn again */
  const live = new Map();
  const stateText = (call) => {
    if (!call) return { text: t('pv.never'), tone: 'quiet' };
    const ago = fmtAgo(call.at);
    return call.ok ? { text: ago, tone: 'ok' } : { text: `${call.what === 'login.failed' ? t('pv.loginRefused') : codeText(call.errorCode, call.errorCode || t('pv.failed'))} · ${ago}`, tone: 'bad' };
  };
  // a state is shown in two places (the column, and the second line on a phone): every copy is kept and all change together
  const paintOne = (el, s) => { el.className = 'pv-state ' + s.tone; el.replaceChildren(...[s.tone === 'ok' ? icon('check-circle') : s.tone === 'bad' ? icon('x-circle') : s.tone === 'run' ? icon('refresh') : null, h('span', { text: s.text })].filter(Boolean)); };
  const paintState = (copies, s) => { copies.nodes = copies.nodes.filter((n) => n.isConnected); for (const n of copies.nodes) paintOne(n, s); copies.last = s; };
  const cellsOf = (p) => {
    if (!live.has(p.id)) {
      const mk = (re) => { const c = { nodes: [], last: stateText(first(calls[p.id], re)), make() { const n = h('span'); n._seen = true; c.nodes.push(n); paintOne(n, c.last); return n; } }; return c; };
      live.set(p.id, { read: mk(READ), write: mk(WRITE) });
    }
    return live.get(p.id);
  };

  async function test(p, button) {
    const c = cellsOf(p), mine = using(p).filter((d) => d.enabled);
    if (mine.length && !await confirmDialog({ title: t('pv.testTitle', { name: p.label }), text: t('pv.testText'), confirmLabel: t('pv.test') })) return;
    button.disabled = true;
    paintState(c.read, { text: t('pv.reading'), tone: 'run' }); paintState(c.write, { text: t('pv.waiting'), tone: 'quiet' });
    try {
      const r = await api('POST', `/api/dns-providers/${p.id}/test`);
      const now = new Date().toISOString();
      if (!r.ok) {
        const code = r.code || (r.domains.find((d) => !d.ok) || {}).code;
        paintState(c.read, { text: `${codeText(code, code || t('pv.failed'))} · ${fmtAgo(now)}`, tone: 'bad' });
        paintState(c.write, { text: t('pv.notTried'), tone: 'quiet' });
        return;
      }
      paintState(c.read, { text: fmtAgo(now), tone: 'ok' });
      if (!mine.length) { paintState(c.write, { text: t('pv.noDomain'), tone: 'quiet' }); return; }
      paintState(c.write, { text: t('pv.writing'), tone: 'run' });
      const w = await api('POST', `/api/dns-providers/${p.id}/test-write`, { domainId: mine[0].id, confirm: true });
      paintState(c.write, w.ok ? { text: fmtAgo(new Date().toISOString()), tone: 'ok' } : { text: w.left ? t('provider.write.failed', { left: w.left }) : t('provider.write.failedClean'), tone: 'bad' });
    } catch (e) {
      paintState(c.read, { text: errorText(e), tone: 'bad' });
      if (e instanceof ApiError) paintState(c.write, { text: t('pv.notTried'), tone: 'quiet' }); else throw e;
    } finally {
      button.disabled = false;
      calls[p.id] = (await api('GET', `/api/dns-providers/${p.id}/calls?limit=200`).catch(() => ({ items: calls[p.id] }))).items;
      const old = detailEls.get(p.id);
      if (old && old.isConnected) { const fresh = detail(p); old.replaceWith(fresh); }
    }
  }

  const columns = [
    { key: 'name', label: t('pv.col.account'), render: (p) => h('span', { class: 'pv-account' }, h('span', { class: 'pv-mark', text: (p.label || '?').slice(0, 1).toUpperCase() }),
      h('span', { class: 'pv-account-text' }, h('b', { text: p.label }), h('span', { text: `netcup · ${t('provider.customer', { number: p.customerNumber })}` }))) },
    { key: 'domains', label: t('pv.col.domains'), phone: 'hide', render: (p) => h('span', { class: 'pv-chips' }, using(p).length ? using(p).map((d) => h('span', { class: 'pv-chip', text: d.name })) : h('span', { class: 'pv-quiet', text: t('pv.noDomains') })) },
    { key: 'read', label: t('pv.col.read'), phone: 'sub', render: (p) => h('span', { class: 'pv-line' }, h('span', { class: 'pv-k', text: t('pv.read') }), cellsOf(p).read.make()) },
    { key: 'write', label: t('pv.col.write'), phone: 'sub', render: (p) => h('span', { class: 'pv-line' }, h('span', { class: 'pv-k', text: t('pv.write') }), cellsOf(p).write.make()) },
  ];
  const detailEls = new Map();
  const detail = (p) => {
    const node = detailNode(p); detailEls.set(p.id, node); return node;
  };
  const detailNode = (p) => {
    const list = calls[p.id] || [], week = list.filter((c) => Date.now() - new Date(c.at).getTime() < 7 * 86400000).length;
    return h('div', { class: 'pv-detail' },
      h('div', { class: 'pv-card' }, h('b', { text: t('pv.account') }),
        h('dl', { class: 'facts' }, h('dt', { text: t('pv.provider') }), h('dd', { text: 'netcup' }), h('dt', { text: t('provider.customerNumber') }), h('dd', { class: 'mono', text: p.customerNumber }),
          h('dt', { text: t('pv.key') }), h('dd', { text: p.hasSecret ? t('pv.keyStored') : t('provider.noSecret') }), h('dt', { text: t('pv.col.domains') }), h('dd', { text: using(p).map((d) => d.name).join(', ') || t('pv.noDomains') }))),
      h('div', { class: 'pv-card' }, h('div', { class: 'pv-calls-head' }, h('b', { text: t('pv.calls') }), h('span', { class: 'pv-quiet', text: t('pv.week', { n: week }) })),
        list.length ? h('ul', { class: 'pv-calls' }, list.slice(0, 8).map((c) => h('li', { title: fmtDate(c.at) },
          h('span', { class: 'pv-dot ' + (c.ok ? 'ok' : 'bad') }), h('span', { class: 'pv-call-what', text: [t('pv.call.' + c.what) === 'pv.call.' + c.what ? c.what : t('pv.call.' + c.what), c.domain].filter(Boolean).join(' · ') + (c.ok ? '' : ': ' + codeText(c.errorCode, c.errorCode || '')) }), h('span', { class: 'pv-quiet', text: fmtAgo(c.at) })))) : h('p', { class: 'pv-quiet', text: t('pv.noCalls') })));
  };
  const tbl = table({
    label: t('nav.providers'), columns, rows: providers, detail,
    actions: (p) => [{ label: t('pv.test'), kind: 'main', run: (row, btn) => test(row, btn) }, { label: t('rt.edit'), icon: 'edit', run: () => providerDialog({ provider: p, providers, domains, onDone: refresh }) }],
  });
  return { title: '', body: h('div', { class: 'page wide stack' }, tbl.el) };
}

/* ---------- the dialog ---------- */

export function providerDialog({ provider = null, providers, domains = [], onDone }) {
  let saved = false;
  const used = provider ? domains.filter((d) => d.dnsProviderId === provider.id) : [];
  const keep = provider ? t('pv.keep') : '';
  const tiles = choiceTiles({ name: 'type', label: t('pv.provider'), value: 'netcup', options: [['netcup', 'netcup', t('pv.netcup.line')]] });
  for (const name of ['Cloudflare', 'Hetzner']) tiles.append(h('div', { class: 'choice later', 'aria-disabled': 'true' }, h('span', { class: 'choice-title', text: name }), h('span', { class: 'choice-line', text: t('pv.later') })));
  const form = h('form', { class: 'form' }, tiles,
    field({ label: t('pv.name'), name: 'label', value: provider ? provider.label : '', placeholder: t('pv.name.ph'), autocomplete: 'off' }),
    field({ label: t('provider.customerNumber'), name: 'customerNumber', value: provider ? provider.customerNumber : '', placeholder: t('pv.customer.ph'), autocomplete: 'off', inputmode: 'numeric' }),
    passwordField({ label: t('provider.apiKey'), name: 'apiKey', placeholder: keep, autocomplete: 'off' }),
    passwordField({ label: t('provider.apiPassword'), name: 'apiPassword', placeholder: keep, autocomplete: 'off' }),
    h('p', { class: 'pv-note' }, icon('lock'), h('span', { text: t('pv.note') })),
    used.length ? h('p', { class: 'pv-note warn' }, icon('alert'), h('span', { text: t('pv.inUse', { names: used.map((d) => d.name).join(', ') }) })) : null);
  const save = async () => {
    clearErrors(form);
    const v = formValues(form); delete v.type;
    v.endpoint = provider ? provider.endpoint : '';
    // new keys: the server asks the person to confirm it is them first (AUTH-15); cancelled, the dialog stays open
    const send = () => (provider ? api('PUT', '/api/dns-providers/' + provider.id, v) : api('POST', '/api/dns-providers', v)).then(() => true);
    try { if (!await withStepUp(send, { purpose: 'dns.provider', text: t('pv.stepup') })) return false; }
    catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
    saved = true;
    toast(t('provider.saved'), { kind: 'ok' });
  };
  const remove = async () => {
    if (!await confirmDialog({ title: t('provider.deleteTitle'), text: t('provider.deleteText', { name: provider.label }), confirmLabel: t('common.delete'), danger: true })) return false;
    try { await api('DELETE', '/api/dns-providers/' + provider.id); toast(t('provider.deleted'), { kind: 'ok' }); saved = true; }
    catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
  };
  const dlg = openDialog({
    title: provider ? t('provider.edit') : t('provider.new'), body: form, size: 'm', onClose: () => { if (saved && onDone) onDone(); },
    actions: [...(provider ? [{ label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }],
  });
  const del = dlg.el.querySelector('.dialog-foot-start .btn');
  if (del && used.length) { del.disabled = true; del.title = t('pv.inUse', { names: used.map((d) => d.name).join(', ') }); }
  form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
}
