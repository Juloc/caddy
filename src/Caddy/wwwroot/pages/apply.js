/* Anwenden as a big dialog (REDESIGN, Routen): left the changes in words, a note about certificates and the steps running visibly, right the technical change (JSON) folded.
 * The same dialog serves "back to this version" of the history: only the two addresses differ. */
import { t, tp } from '/base/i18n.js';
import { h, icon, api, notice, toast, errorText, ApiError, openDialog } from '/base/base.js';
import { changeText, codeText } from './common.js';

const kindOf = { applied: 'ok', noChanges: 'info', rejected: 'warn', rolledBack: 'warn', failed: 'danger', unknown: 'danger' };
// the server's eight steps, shown as the three the person knows
const GROUPS = [['check', ['lock', 'read_live', 'build', 'secrets', 'record']], ['apply', ['load']], ['verify', ['verify', 'seal']]];

function stepList() {
  const items = GROUPS.map(([key]) => ({ key, el: h('li', { class: 'step', dataset: { key } }, h('span', { class: 'step-mark' }), h('span', { text: t('apply.step.' + key) })) }));
  const set = (key, state) => {
    const it = items.find((i) => i.key === key); if (!it) return;
    it.el.className = 'step ' + state;
    it.el.firstChild.replaceChildren(icon(state === 'ok' ? 'check-circle' : state === 'failed' ? 'x-circle' : state === 'run' ? 'refresh' : 'circle'));
  };
  items.forEach((i) => set(i.key, 'wait'));
  return { el: h('ol', { class: 'steps' }, items.map((i) => i.el)), set,
    fromServer(steps) {
      for (const [key, names] of GROUPS) {
        const mine = (steps || []).filter((s) => names.includes(s.name));
        set(key, mine.some((s) => s.state === 'failed') ? 'failed' : mine.length && mine.every((s) => s.state === 'ok') ? 'ok' : mine.length ? 'ok' : 'wait');
      }
    } };
}

/**
 * opts: { title?, previewUrl = '/api/proxy/preview', applyUrl = '/api/proxy/apply', onDone() }. onDone runs when the dialog is closed after something was applied (or tried).
 */
export async function openApply({ title, previewUrl = '/api/proxy/preview', applyUrl = '/api/proxy/apply', onDone } = {}) {
  let preview;
  try { preview = await api('POST', previewUrl, {}); }
  catch (e) {
    if (e instanceof ApiError && e.fields) {
      openDialog({ title: t('apply.title'), size: 's', body: h('div', { class: 'stack' }, notice(t('apply.invalid'), 'danger'),
        h('ul', { class: 'changes' }, Object.entries(e.fields).map(([k, code]) => h('li', { text: `${k.replace(/^(routes|domains)\.[0-9a-f]+\./, '')}: ${t('field.' + code) || code}` })))), actions: [{ label: t('common.close'), kind: 'ghost' }] });
      return;
    }
    toast(errorText(e), { kind: 'danger' });
    return;
  }
  let tried = false;
  const steps = stepList();
  steps.set('check', 'ok');
  const outcome = h('div', { class: 'stack s' });
  const driftBox = h('input', { type: 'checkbox', id: 'drift' });
  const certNew = preview.warnings.filter((w) => w.code === 'cert.new');
  const other = preview.warnings.filter((w) => w.code !== 'cert.new');
  const diffLines = preview.diff.filter((l) => l.op !== 'same');
  const nothing = !preview.changes.length && !preview.warnings.length;

  const left = h('div', { class: 'dialog-col' },
    outcome,
    !preview.liveReadable ? notice(t('apply.unreachable'), 'danger') : null,
    preview.liveEmpty ? notice(t('apply.empty'), 'warn') : null,
    preview.drift ? h('section', { class: 'notice warn' }, icon('alert'), h('div', { class: 'notice-text stack s' }, h('p', { text: t('apply.drift') }), h('label', { class: 'check' }, driftBox, h('span', { text: t('apply.driftAccept') })))) : null,
    preview.changes.length
      ? h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('apply.changes') }), h('ul', { class: 'changes' }, preview.changes.map((c) => h('li', null, icon('check'), h('span', { text: changeText(c) })))))
      : h('p', { class: 'muted', text: t('apply.none.text') }),
    preview.changes.length ? (certNew.length
      ? notice(certNew.map((w) => t('warning.cert.new', { subject: w.subject })).join(' '), 'warn')
      : notice(t('apply.certCovered'), 'ok')) : null,
    other.length ? h('ul', { class: 'changes' }, other.map((w) => h('li', null, icon('alert'), h('span', { text: t('warning.' + w.code, { subject: w.subject }) })))) : null,
    h('section', { class: 'stack s' }, h('h3', { class: 'section-title', text: t('apply.steps') }), steps.el));
  const right = h('div', { class: 'dialog-col' },
    diffLines.length
      ? h('details', { class: 'fold-json' }, h('summary', { text: t('apply.json', { n: diffLines.length }) }),
          h('pre', { class: 'diff', tabindex: '0' }, preview.diff.map((l) => h('span', { class: 'diff-line ' + l.op }, (l.op === 'added' ? '+ ' : l.op === 'removed' ? '- ' : '  ') + l.text + '\n'))))
      : h('p', { class: 'muted', text: t('apply.noJson') }));

  function showOutcome(out) {
    const pend = out.pendingHosts || [];
    const text = out.state === 'applied' && pend.length ? tp('apply.outcome.pending', pend.length, { hosts: pend.join(', ') }) : t('apply.outcome.' + out.state);
    const reason = [codeText(out.errorCode), out.detail].filter(Boolean).join(': ');
    outcome.replaceChildren(...[notice(text, out.state === 'applied' && pend.length ? 'warn' : kindOf[out.state] || 'info'), reason && out.state !== 'applied' ? h('p', { class: 'muted pre', text: reason }) : null].filter(Boolean));
    steps.fromServer(out.steps);
    if (out.state === 'rolledBack') steps.set('verify', 'failed');
  }
  const dlg = openDialog({
    title: title || t('apply.dialog'), size: 'l', onClose: () => { if (tried && onDone) onDone(); },
    body: h('div', { class: 'dialog-cols' }, left, right),
    actions: [
      { label: t('common.cancel'), kind: 'ghost' },
      ...(nothing && !preview.drift && !preview.liveEmpty ? [] : [{ label: t('apply.apply'), kind: 'primary', run: async () => {
        if (preview.drift && !driftBox.checked) { toast(t('apply.driftConfirm'), { kind: 'danger' }); driftBox.focus(); return false; }
        steps.set('apply', 'run');
        tried = true;
        try {
          const out = await api('POST', applyUrl, { expect: preview.digest, acceptDrift: driftBox.checked });
          showOutcome(out);
        } catch (e) {
          steps.set('apply', 'failed');
          outcome.replaceChildren(notice(errorText(e), 'danger'));
        }
        // the dialog stays: the person reads how it ended, then closes it
        const foot = dlg.el.querySelector('.dialog-foot');
        foot.querySelector('.btn.primary').hidden = true;
        const ghost = foot.querySelector('.btn.ghost'); (ghost.querySelector('span') || ghost).textContent = t('common.close');   // base 0.4.5: the label is a span
        return false;
      } }]),
    ],
  });
  return dlg;
}
