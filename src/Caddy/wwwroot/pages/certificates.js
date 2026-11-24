/* The one list of all certificates: what each covers, when it runs out, and a banner on every page when one is about to. */
import { t, tp, fmtDay, fmtAgo } from '/base/i18n.js';
import { h, icon, api, badge, toast, errorText, busy, notice } from '/base/base.js';

const KIND = { ok: 'ok', warning: 'warn', critical: 'danger', expired: 'danger', missing: '' };

export async function certificatesSection(refresh) {
  const { items } = await api('GET', '/api/certificates');
  if (!items.length) return null;
  const check = async (e) => {
    try { await busy(e.currentTarget, api('POST', '/api/certificates/check')); toast(t('cert.checked'), { kind: 'ok' }); refresh(); }
    catch (err) { toast(errorText(err), { kind: 'danger' }); }
  };
  return h('section', { class: 'stack s' },
    h('div', { class: 'cluster between' }, h('h2', { class: 'section-title', text: t('cert.title') }),
      h('button', { class: 'btn ghost', type: 'button', onclick: check }, icon('refresh'), t('cert.check'))),
    h('ul', { class: 'list' }, items.map((c) => h('li', null, h('div', { class: 'row' },
      h('span', { class: 'row-lead' }, icon('lock')),
      h('div', { class: 'row-main' },
        h('span', { class: 'row-title', text: c.subject }),
        h('span', { class: 'row-sub', text: detail(c) })),
      h('span', { class: 'row-end' }, badge(t('cert.state.' + c.state), KIND[c.state])))))),
    h('p', { class: 'muted', text: t('cert.hint') }));
}

function detail(c) {
  if (c.state === 'missing') return c.checkedAt ? t('cert.missing', { ago: fmtAgo(c.checkedAt) }) : t('cert.notChecked');
  const left = c.daysLeft < 0 ? t('cert.expiredSince', { n: -c.daysLeft }) : c.daysLeft === 0 ? t('cert.lastDay') : tp('cert.daysLeft', c.daysLeft);
  return [t('cert.expires', { date: fmtDay(c.notAfter) }), left, c.covers.length ? t('cert.covers', { names: c.covers.join(', ') }) : '', c.issuer ? issuerName(c.issuer) : ''].filter(Boolean).join(' · ');
}

const issuerName = (dn) => (/CN=([^,]+)/.exec(dn) || [])[1] || dn;

/** The banner under the head of every page: a certificate that runs out soon (or did). Null when all is well. */
export function certificateBanner(status) {
  const c = status.certificates;
  if (!c || (!c.warning && !c.critical)) return null;
  const n = c.warning + c.critical;
  return h('a', { class: 'banner-link', href: '#/domains' }, notice(tp(c.critical ? 'cert.banner.critical' : 'cert.banner.warning', n), c.critical ? 'danger' : 'warn'));
}
