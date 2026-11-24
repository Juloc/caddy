/* Preview and apply: what changes in plain words, warnings, the JSON diff behind "details", one Apply button, then the steps and how it ended. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, notice, toast, errorText, ApiError, busy, emptyState } from '/base/base.js';
import { changeText, codeText } from './common.js';

const kindOf = { applied: 'ok', noChanges: 'info', rejected: 'warn', rolledBack: 'warn', failed: 'danger', unknown: 'danger' };

export async function applyPage(pages) {
  let preview;
  try { preview = await api('POST', '/api/proxy/preview'); }
  catch (e) {
    if (e instanceof ApiError && e.fields) return { title: t('apply.title'), back: '#/routes', body: h('div', { class: 'page narrow stack' }, notice(t('apply.invalid'), 'danger'), fieldErrors(e.fields)) };
    throw e;
  }
  const result = h('div', { class: 'stack' });
  const driftBox = h('input', { type: 'checkbox', id: 'drift' });
  const applyBtn = h('button', { class: 'btn primary', type: 'button' }, icon('check'), t('apply.apply'));

  applyBtn.addEventListener('click', async () => {
    if (preview.drift && !driftBox.checked) { toast(t('apply.driftConfirm'), { kind: 'danger' }); driftBox.focus(); return; }
    try {
      const out = await busy(applyBtn, api('POST', '/api/proxy/apply', { expect: preview.digest, acceptDrift: driftBox.checked }));
      showOutcome(out);
    } catch (e) { toast(errorText(e), { kind: 'danger' }); if (e instanceof ApiError && e.code === 'apply.changed_since_preview') pages.refresh(); }
  });

  function showOutcome(out) {
    const pend = out.pendingHosts || [];
    const text = out.state === 'applied' && pend.length ? tp('apply.outcome.pending', pend.length, { hosts: pend.join(', ') }) : t('apply.outcome.' + out.state);
    const reason = [codeText(out.errorCode), out.detail].filter(Boolean).join(': ');
    rest.hidden = true;
    result.replaceChildren(...[
      notice(text, out.state === 'applied' && pend.length ? 'warn' : kindOf[out.state] || 'info'),
      reason && out.state !== 'applied' ? h('p', { class: 'muted pre', text: reason }) : null,
      h('ol', { class: 'steps' }, (out.steps || []).map((s) => h('li', { class: 'step ' + s.state }, icon(s.state === 'ok' ? 'check-circle' : s.state === 'failed' ? 'x-circle' : 'circle'), h('span', { text: t('step.' + s.name) })))),
      h('div', { class: 'cluster' }, h('a', { class: 'btn outline', href: '#/routes' }, t('apply.toRoutes')))].filter(Boolean));
    applyBtn.hidden = true;
    scrollTo({ top: 0, behavior: 'smooth' });
  }

  const nothing = !preview.changes.length && !preview.warnings.length;
  const diffLines = preview.diff.filter((l) => l.op !== 'same');
  const rest = h('div', { class: 'stack l' },
    !preview.liveReadable ? notice(t('apply.unreachable'), 'danger') : null,
    preview.drift ? h('section', { class: 'notice warn' }, icon('alert'), h('div', { class: 'notice-text stack s' }, h('p', { text: t('apply.drift') }),
      h('label', { class: 'check' }, driftBox, h('span', { text: t('apply.driftAccept') })))) : null,
    preview.changes.length ? h('section', { class: 'card stack s' }, h('h2', { class: 'card-title', text: t('apply.changes') }), h('ul', { class: 'changes' }, preview.changes.map((c) => h('li', { text: changeText(c) })))) :
      emptyState({ icon: 'check-circle', title: t('apply.none.title'), text: t('apply.none.text') }),
    preview.warnings.length ? h('section', { class: 'card stack s' }, h('h2', { class: 'card-title', text: t('apply.warnings') }), h('ul', { class: 'changes' }, preview.warnings.map((w) => h('li', null, icon('alert'), h('span', { text: t('warning.' + w.code, { subject: w.subject }) }))))) : null,
    diffLines.length ? h('details', { class: 'card' }, h('summary', { text: t('apply.details', { n: diffLines.length }) }),
      h('pre', { class: 'diff', tabindex: '0' }, preview.diff.map((l) => h('span', { class: 'diff-line ' + l.op }, (l.op === 'added' ? '+ ' : l.op === 'removed' ? '- ' : '  ') + l.text + '\n')))) : null,
    nothing && !preview.drift ? null : h('div', { class: 'cluster' }, applyBtn));
  const body = h('div', { class: 'page narrow stack l' }, result, rest);
  return { title: t('apply.title'), sub: t('apply.sub'), back: '#/routes', body };
}

function fieldErrors(fields) {
  return h('ul', { class: 'changes' }, Object.entries(fields).map(([k, code]) => h('li', { text: `${k.replace(/^(routes|domains)\.[0-9a-f]+\./, '')}: ${t('field.' + code) || code}` })));
}
