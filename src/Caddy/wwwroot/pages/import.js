/* Import from the old app (Einstellungen, "Umzug"): a connection for one call (never stored), a dry run first, then the import. It folds open under its row; nothing is applied
 * until the person applies the changes. It goes away after the switch. */
import { t } from '/base/i18n.js';
import { h, icon, api, field, passwordField, formValues, showErrors, clearErrors, notice, toast, busy, ApiError } from '/base/base.js';

export function importPanel(onDone) {
  const result = h('div', { class: 'stack s' });
  const form = h('form', { class: 'form' },
    notice(t('import.hint'), 'info'),
    h('div', { class: 'grid2' }, field({ label: t('import.host'), name: 'host', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }), field({ label: t('import.port'), name: 'port', type: 'number', value: '5432', inputmode: 'numeric', min: 1, max: 65535 })),
    h('div', { class: 'grid2' }, field({ label: t('import.database'), name: 'database', autocomplete: 'off', autocapitalize: 'none' }), field({ label: t('import.user'), name: 'user', autocomplete: 'off', autocapitalize: 'none', placeholder: t('import.userHint') })),
    passwordField({ label: t('import.password'), name: 'password', autocomplete: 'off' }));
  form.setAttribute('novalidate', '');
  const call = async (path) => {
    clearErrors(form);
    try { return await api('POST', '/api/import/' + path, (({ host, port, database, user, password }) => ({ host, port: port ? Number(port) : null, database, user, password }))(formValues(form))); }
    catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return null; }
  };
  const show = (report) => {
    const list = (title, items, kind) => items.length ? h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: title + ` (${items.length})` }),
      h('ul', { class: 'changes' }, items.map((i) => h('li', null, icon(kind === 'ok' ? 'check-circle' : kind === 'warn' ? 'alert' : 'info'), h('span', { text: t('imp.' + i.code, { subject: i.subject, detail: i.detail || '' }) }))))) : null;
    result.replaceChildren(...[
      notice(report.dryRun ? t('import.dryRunDone') : t('import.done'), report.dryRun ? 'info' : 'ok'),
      list(t('import.actions'), report.actions, 'ok'), list(t('import.skipped'), report.skipped, 'warn'), list(t('import.notes'), report.notes, 'info')].filter(Boolean));
  };
  const dry = h('button', { class: 'btn', type: 'button', text: t('import.dryRun'), onclick: async (e) => { const r = await busy(e.currentTarget, call('preview')); if (r) { show(r); run.disabled = false; } } });
  const run = h('button', { class: 'btn ghost', type: 'button', text: t('import.run'), disabled: true, onclick: async (e) => { const r = await busy(e.currentTarget, call('run')); if (r) { show(r); toast(t('import.done'), { kind: 'ok' }); if (onDone) onDone(); } } });
  return h('div', { class: 'stack' }, form, h('div', { class: 'cluster' }, dry, run), result);
}
