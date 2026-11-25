/* Import from the old app: a connection string for one call (never stored), a dry run, then the import. It goes away after the switch. */
import { t } from '/base/i18n.js';
import { h, icon, api, field, passwordField, formValues, showErrors, clearErrors, openDialog, notice, toast, ApiError } from '/base/base.js';

export function importDialog(onDone) {
  const result = h('div', { class: 'stack s' });
  const form = h('form', { class: 'form' },
    notice(t('import.hint'), 'info'),
    h('div', { class: 'grid2' }, field({ label: t('import.host'), name: 'host', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }), field({ label: t('import.port'), name: 'port', type: 'number', value: '5432', inputmode: 'numeric', min: 1, max: 65535 })),
    h('div', { class: 'grid2' }, field({ label: t('import.database'), name: 'database', autocomplete: 'off', autocapitalize: 'none' }), field({ label: t('import.user'), name: 'user', autocomplete: 'off', autocapitalize: 'none', hint: t('import.userHint') })),
    passwordField({ label: t('import.password'), name: 'password', autocomplete: 'off' }),
    result);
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
  const dry = async () => { const r = await call('preview'); if (r) show(r); return false; };   // the dialog makes the button busy while this runs
  const run = async () => { const r = await call('run'); if (r) { show(r); toast(t('import.done'), { kind: 'ok' }); if (onDone) onDone(); } return false; };
  openDialog({ title: t('import.title'), body: form, wide: true,
    actions: [{ label: t('common.close'), kind: 'ghost' }, { label: t('import.dryRun'), kind: 'outline', run: dry }, { label: t('import.run'), kind: 'primary', run }] });
}
