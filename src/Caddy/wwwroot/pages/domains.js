/* Domains and certificates: the domains with their certificate plan, the DNS providers that can prove a name, and (slice 1e) the list of certificates. */
import { t } from '/base/i18n.js';
import { h, icon, api, field, passwordField, switchField, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, emptyState, errorText, ApiError, badge } from '/base/base.js';
import { loadAll, pendingBar, getStatus } from './common.js';
import { certificatesSection } from './certificates.js';

export async function domainsPage(pages) {
  const [domains, providers, status] = await Promise.all([loadAll('/api/domains'), loadAll('/api/dns-providers'), getStatus()]);
  pendingBar(status.pendingChanges);
  const refresh = () => pages.refresh();
  const certs = await certificatesSection(refresh);
  const providerName = (id) => (providers.find((p) => p.id === id) || {}).label || '';

  /* ----- domains ----- */
  function domainRow(d) {
    return h('li', null, h('div', { class: 'row' + (d.enabled ? '' : ' off') },
      h('span', { class: 'row-lead' }, icon('globe')),
      h('button', { class: 'row-main row-button', type: 'button', onclick: () => editDomain(d) },
        h('span', { class: 'row-title', text: d.name }),
        h('span', { class: 'row-sub', text: [t('domain.plan.' + d.certPlan), d.challenge === 'dns' ? t('domain.challenge.dns') + ' · ' + providerName(d.dnsProviderId) : t('domain.challenge.http')].join(' · ') })),
      h('span', { class: 'row-end' }, d.enabled ? null : badge(t('route.filter.off')),
        d.dnsProviderId ? h('a', { class: 'btn ghost', href: '#/domains/' + d.id + '/records' }, icon('list'), t('records.link')) : null, icon('right'))));
  }

  function editDomain(domain) {
    const initial = domain || { name: '', certPlan: 'single', coverApex: true, challenge: 'http', enabled: true, dnsProviderId: providers[0] && providers[0].id };
    const plan = field({ label: t('domain.plan'), name: 'certPlan', type: 'select', value: initial.certPlan, hint: t('domain.planHint'), options: [['single', t('domain.plan.single')], ['wildcard', t('domain.plan.wildcard')]] });
    const challenge = field({ label: t('domain.challenge'), name: 'challenge', type: 'select', value: initial.challenge, hint: t('domain.challengeHint'), options: [['http', t('domain.challenge.http')], ['dns', t('domain.challenge.dns')]] });
    const provider = field({ label: t('domain.provider'), name: 'dnsProviderId', type: 'select', value: initial.dnsProviderId || '', options: [['', '—'], ...providers.map((p) => [p.id, p.label])] });
    const apex = switchField({ label: t('domain.coverApex'), hint: t('domain.coverApexHint'), name: 'coverApex', checked: initial.coverApex });
    const sync = () => {
      const wildcard = plan.querySelector('select').value === 'wildcard';
      if (wildcard) challenge.querySelector('select').value = 'dns';
      challenge.querySelector('select').disabled = wildcard;
      provider.hidden = challenge.querySelector('select').value !== 'dns';
      apex.hidden = !wildcard;
    };
    plan.querySelector('select').addEventListener('change', sync);
    challenge.querySelector('select').addEventListener('change', sync);
    const form = h('form', { class: 'form' },
      field({ label: t('domain.name'), name: 'name', value: initial.name, hint: t('domain.nameHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
      plan, apex, challenge, provider, switchField({ label: t('domain.enabled'), name: 'enabled', checked: initial.enabled }));
    sync();
    const save = async () => {
      clearErrors(form);
      const v = formValues(form);
      v.challenge = challenge.querySelector('select').value;   // a disabled select is not in the form values
      v.dnsProviderId = v.challenge === 'dns' && v.dnsProviderId ? v.dnsProviderId : null;
      try { if (domain) await api('PUT', '/api/domains/' + domain.id, v); else await api('POST', '/api/domains', v); }
      catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
      toast(t('domain.saved'), { kind: 'ok' });
      refresh();
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('domain.deleteTitle'), text: t('domain.deleteText', { name: domain.name }), confirmLabel: t('common.delete'), danger: true })) return false;
      try { await api('DELETE', '/api/domains/' + domain.id); toast(t('domain.deleted'), { kind: 'ok' }); refresh(); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    };
    const dlg = openDialog({ title: domain ? t('domain.edit') : t('domains.new'), body: form,
      actions: [...(domain ? [{ label: t('common.delete'), kind: 'ghost danger', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
    form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
  }

  /* ----- DNS providers ----- */
  function providerRow(p) {
    const test = async (e) => {
      e.currentTarget.disabled = true;
      try {
        const r = await api('POST', `/api/dns-providers/${p.id}/test`);
        toast(r.ok ? t('provider.test.ok') : t('provider.test.failed', { message: r.message || r.code }), { kind: r.ok ? 'ok' : 'danger' });
      } catch (err) { toast(errorText(err), { kind: 'danger' }); } finally { e.currentTarget.disabled = false; }
    };
    return h('li', null, h('div', { class: 'row' },
      h('span', { class: 'row-lead' }, icon('key')),
      h('button', { class: 'row-main row-button', type: 'button', onclick: () => editProvider(p) },
        h('span', { class: 'row-title', text: p.label }),
        h('span', { class: 'row-sub', text: t('provider.customer', { number: p.customerNumber }) })),
      h('span', { class: 'row-end' }, p.hasSecret ? null : badge(t('provider.noSecret'), 'warn'), h('button', { class: 'btn outline', type: 'button', onclick: test }, icon('refresh'), t('provider.test')))));
  }

  function editProvider(provider) {
    const form = h('form', { class: 'form' },
      field({ label: t('provider.label'), name: 'label', value: provider ? provider.label : '', autocomplete: 'off' }),
      field({ label: t('provider.customerNumber'), name: 'customerNumber', value: provider ? provider.customerNumber : '', autocomplete: 'off', inputmode: 'numeric' }),
      passwordField({ label: t('provider.apiKey'), name: 'apiKey', hint: provider ? t('provider.keepHint') : undefined, autocomplete: 'off' }),
      passwordField({ label: t('provider.apiPassword'), name: 'apiPassword', hint: provider ? t('provider.keepHint') : undefined, autocomplete: 'off' }),
      field({ label: t('provider.endpoint'), name: 'endpoint', value: provider ? provider.endpoint : '', hint: t('provider.endpointHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }));
    const save = async () => {
      clearErrors(form);
      try { if (provider) await api('PUT', '/api/dns-providers/' + provider.id, formValues(form)); else await api('POST', '/api/dns-providers', formValues(form)); }
      catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
      toast(t('provider.saved'), { kind: 'ok' });
      refresh();
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('provider.deleteTitle'), text: t('provider.deleteText', { name: provider.label }), confirmLabel: t('common.delete'), danger: true })) return false;
      try { await api('DELETE', '/api/dns-providers/' + provider.id); toast(t('provider.deleted'), { kind: 'ok' }); refresh(); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    };
    const dlg = openDialog({ title: provider ? t('provider.edit') : t('provider.new'), body: form,
      actions: [...(provider ? [{ label: t('common.delete'), kind: 'ghost danger', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }] });
    form.addEventListener('submit', (e) => { e.preventDefault(); dlg.el.querySelector('.dialog-foot .btn.primary').click(); });
  }

  return {
    title: t('domains.title'), sub: t('domains.sub'),
    actions: [h('button', { class: 'btn primary', type: 'button', onclick: () => editDomain(null) }, icon('plus'), t('domains.new'))],
    body: h('div', { class: 'page stack l' },
      domains.length ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('domains.list') }), h('ul', { class: 'list' }, domains.map(domainRow)))
        : emptyState({ icon: 'globe', title: t('domains.empty.title'), text: t('domains.empty.text'), action: { label: t('domains.new'), icon: 'plus', run: () => editDomain(null) } }),
      certs,
      h('section', { class: 'stack s' },
        h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('providers.title') }), h('button', { class: 'btn ghost', type: 'button', onclick: () => editProvider(null) }, icon('plus'), t('provider.new'))),
        providers.length ? h('ul', { class: 'list' }, providers.map(providerRow)) : h('p', { class: 'muted', text: t('providers.empty') }))),
  };
}
