/* "Kept up to date": the DDNS jobs of the domains. A job keeps one name on the address two services agree on; making one shows what its first run would do. */
import { t, fmtAgo } from '/base/i18n.js';
import { h, icon, api, field, switchField, formValues, showErrors, clearErrors, openDialog, confirmDialog, toast, errorText, ApiError, badge, notice } from '/base/base.js';

const KIND = { ok: 'ok', new: '', uncertain: 'warn', error: 'warn', flapping: 'danger', stopped: 'danger', changed_elsewhere: 'danger' };
const NEEDS_YOU = new Set(['flapping', 'stopped', 'changed_elsewhere']);

export async function ddnsSection(domains, refresh) {
  const { items } = await api('GET', '/api/ddns-jobs');
  const withProvider = domains.filter((d) => d.dnsProviderId && d.enabled);
  if (!items.length && !withProvider.length) return null;

  const row = (j) => h('li', null, h('div', { class: 'row' },
    h('span', { class: 'row-lead' }, icon('refresh')),
    h('button', { class: 'row-main row-button', type: 'button', onclick: () => editJob(j) },
      h('span', { class: 'row-title', text: `${j.fullName} (${j.recordType})` }),
      h('span', { class: 'row-sub', text: [j.lastValue || t('ddns.noValue'), j.lastRunAt ? t('ddns.ran', { ago: fmtAgo(j.lastRunAt) }) : t('ddns.notRun'), detail(j)].filter(Boolean).join(' · ') })),
    h('span', { class: 'row-end' }, badge(t('ddns.state.' + j.state), KIND[j.state]),
      NEEDS_YOU.has(j.state) ? h('button', { class: 'btn outline', type: 'button', onclick: () => resume(j) }, t('ddns.resume')) : null)));

  const detail = (j) => j.stateDetail && j.state !== 'ok' ? t('ddns.detail.' + j.stateDetail.split(' ')[0], { value: j.stateDetail.split(' ').slice(1).join(' ') }) || j.stateDetail : '';

  async function resume(j) {
    try { await api('POST', `/api/ddns-jobs/${j.id}/resume`); toast(t('ddns.resumed'), { kind: 'ok' }); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
  }

  function editJob(job) {
    const domainSelect = field({ label: t('route.domain'), name: 'domainId', type: 'select', value: job ? job.domainId : withProvider[0] && withProvider[0].id, options: withProvider.map((d) => [d.id, d.name]), disabled: !!job });
    const form = h('form', { class: 'form' }, domainSelect,
      h('div', { class: 'grid2' },
        field({ label: t('records.name'), name: 'name', value: job ? job.name : '', hint: t('ddns.nameHint'), autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false', disabled: !!job }),
        field({ label: t('records.type'), name: 'recordType', type: 'select', value: job ? job.recordType : 'A', options: [['A', 'A (IPv4)'], ['AAAA', 'AAAA (IPv6)']], disabled: !!job })),
      field({ label: t('ddns.interval'), name: 'intervalSeconds', type: 'number', value: job ? job.intervalSeconds : 300, min: 60, max: 86400, hint: t('ddns.intervalHint'), inputmode: 'numeric' }),
      switchField({ label: t('ddns.keep'), hint: t('ddns.keepHint'), name: 'keepOnMyAddress', checked: !!(job && job.keepOnMyAddress) }),
      ...(job ? [switchField({ label: t('domain.enabled'), name: 'enabled', checked: job.enabled })] : []),
      h('div', { class: 'stack s', id: 'ddns-first' }));
    const body = () => { const v = formValues(form); return { ...v, domainId: job ? job.domainId : v.domainId, name: job ? job.name : v.name, recordType: job ? job.recordType : v.recordType, intervalSeconds: Number(v.intervalSeconds), keepOnMyAddress: !!v.keepOnMyAddress, enabled: v.enabled !== false }; };
    const preview = async () => {
      clearErrors(form);
      try {
        const p = await api('POST', '/api/ddns-jobs/preview', body());
        form.querySelector('#ddns-first').replaceChildren(notice(t('ddns.first.' + p.action, { address: p.address || '', existing: p.existing || '' }), p.action === 'create' || p.action === 'keep' || p.action === 'change' ? 'info' : 'warn'));
        return p.action;
      } catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return null; }
    };
    const save = async () => {
      clearErrors(form);
      try {
        if (job) {
          // switching "keep on my address" on lets the job overwrite what somebody else set: the first run is looked at again
          if (body().keepOnMyAddress && !job.keepOnMyAddress) {
            const action = await preview();
            if (!action) return false;
            if (!await confirmDialog({ title: t('ddns.confirmTitle'), text: t('ddns.first.' + action, { address: '', existing: '' }), confirmLabel: t('common.save') })) return false;
          }
          await api('PUT', '/api/ddns-jobs/' + job.id, { ...body(), confirm: true });
        }
        else {
          const action = await preview();                                   // the first run is looked at before the job exists
          if (!action) return false;
          if (!await confirmDialog({ title: t('ddns.confirmTitle'), text: t('ddns.first.' + action, { address: '', existing: '' }), confirmLabel: t('ddns.create') })) return false;
          await api('POST', '/api/ddns-jobs', { ...body(), confirm: true });
        }
      } catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
      toast(t('ddns.saved'), { kind: 'ok' }); refresh();
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('ddns.deleteTitle'), text: t('ddns.deleteText'), confirmLabel: t('common.delete'), danger: true })) return false;
      try { await api('DELETE', '/api/ddns-jobs/' + job.id); refresh(); } catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    };
    openDialog({ title: job ? t('ddns.edit') : t('ddns.new'), body: form, wide: true, actions: [...(job ? [{ label: t('common.delete'), kind: 'ghost danger', run: remove }] : []), { label: t('common.cancel'), kind: 'ghost' }, { label: job ? t('common.save') : t('ddns.preview'), kind: 'primary', run: save }] });
  }

  return h('section', { class: 'stack s' },
    h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('ddns.title') }),
      withProvider.length ? h('button', { class: 'btn ghost', type: 'button', onclick: () => editJob(null) }, icon('plus'), t('ddns.new')) : null),
    items.length ? h('ul', { class: 'list' }, items.map(row)) : h('p', { class: 'muted', text: t('ddns.empty') }),
    h('p', { class: 'muted', text: t('ddns.hint') }));
}
