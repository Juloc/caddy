/* Import from the old app: a connection string for one call (never stored), a dry run, then the import. It goes away after the switch. */
import { t } from '/base/i18n.js';
import { h, icon, api, field, passwordField, formValues, showErrors, clearErrors, openDialog, notice, toast, ApiError } from '/base/base.js';

export function importDialog(onDone) {
  const result = h('div', { class: 'stack s' });
  const form = h('form', { class: 'form' },
    notice(t('import.hint'), 'info'),
    passwordField({ label: t('import.connection'), name: 'connection', hint: t('import.connectionHint'), autocomplete: 'off', placeholder: 'Host=…;Database=…;Username=…;Password=…' }),
    result);
  const call = async (path) => {
    clearErrors(form);
    try { return await api('POST', '/api/import/' + path, { connection: formValues(form).connection }); }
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
