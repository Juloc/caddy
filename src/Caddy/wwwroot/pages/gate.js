/* The two pages of the gate, at the app's own address: where a person who was sent here from a protected host gets the ticket for it,
 * and what is said when the ticket did not work. The sign-in itself is the base's (own account or the hub); this page only runs after it. */
import { t } from '/base/i18n.js';
import { h, icon, api, emptyState, loading, ApiError } from '/base/base.js';

const decode = (s) => {
  try {
    const b = s.replace(/-/g, '+').replace(/_/g, '/');
    return JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(b + '='.repeat((4 - (b.length % 4)) % 4)), (c) => c.charCodeAt(0))));
  } catch { return null; }
};

export async function gatePage({ data }) {
  const ask = decode(data);
  if (!ask || !ask.host || !ask.n) return denied({ code: 'gate.bad_request' });
  try {
    const ticket = await api('POST', '/api/access/ticket', { host: ask.host, return: ask.ret || '/', nonce: ask.n });
    // the ticket is on its way to the protected host, which is a different address: leave this page for it, and do not leave it in the history
    setTimeout(() => location.replace(ticket.url), 0);
    return { title: t('gate.title'), body: h('div', { class: 'page narrow stack' }, loading(), h('p', { class: 'muted', text: t('gate.going', { host: ask.host }) })) };
  } catch (e) {
    if (e instanceof ApiError && (e.status === 403 || e.status === 400)) return denied({ code: e.code === 'role.missing' ? 'gate.not_allowed' : e.code, host: ask.host });
    throw e;
  }
}

export function deniedPage({ code }) { return denied({ code }); }

function denied({ code, host }) {
  const key = 'gate.denied.' + code;
  return {
    title: t('gate.deniedTitle'),
    body: h('div', { class: 'page narrow stack' }, emptyState({ icon: 'lock', title: t('gate.deniedTitle'), text: t(key) || t('gate.denied.default'), action: host ? undefined : undefined }),
      h('p', { class: 'muted', text: t('gate.deniedHint') }), h('div', { class: 'cluster' }, h('a', { class: 'btn outline', href: '#/' }, icon('home'), t('nav.overview')))),
  };
}
