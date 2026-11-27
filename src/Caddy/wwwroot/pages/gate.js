/* The two pages of the gate, at the app's own address: where a person who was sent here from a protected host gets the ticket for it, and what is said when the ticket did not work.
 * The sign-in itself is the base's (own account or the hub); these pages only run after it. Each is one card in the middle (the base's stateCard): "Angemeldet", "Hier nicht erlaubt", "Link abgelaufen". */
import { t, hasKey } from '/base/i18n.js';
import { h, api, ApiError } from '/base/base.js';
import { stateCard, mountAuth } from '/base/gate.js';

export const decode = (s) => {
  try {
    const b = s.replace(/-/g, '+').replace(/_/g, '/');
    return JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(b + '='.repeat((4 - (b.length % 4)) % 4)), (c) => c.charCodeAt(0))));
  } catch { return null; }
};
const nothing = { title: '', body: h('div') };

export async function gatePage({ data }) {
  const ask = decode(data);
  if (!ask || !ask.host || !ask.n) return denied({ code: 'gate.bad_request' });
  const going = (url) => mountAuth(stateCard({ icon: 'refresh', tone: 'run', title: t('gate.signedIn'), text: t('gate.going', { host: ask.host }), actions: url ? [{ label: t('gate.continue', { host: ask.host }), icon: 'external', href: url }] : [] }));
  going();
  try {
    const ticket = await api('POST', '/api/access/ticket', { host: ask.host, return: ask.ret || '/', nonce: ask.n });
    going(ticket.url);
    // the ticket is on its way to the protected host, which is a different address: leave this page for it, and do not leave it in the history
    setTimeout(() => location.replace(ticket.url), 0);
    return nothing;
  } catch (e) {
    if (e instanceof ApiError && (e.status === 403 || e.status === 400)) return denied({ code: e.code === 'role.missing' ? 'gate.not_allowed' : e.code, host: ask.host, retry: true });
    throw e;
  }
}

export function deniedPage({ code }) { return denied({ code }); }

function denied({ code, host, retry = false }) {
  const key = 'gate.denied.' + code;
  const expired = code === 'gate.ticket_invalid' || code === 'gate.ticket_foreign';
  const text = host && code === 'gate.not_allowed' ? t('gate.denied.host', { host }) : hasKey(key) ? t(key) : t('gate.denied.default');
  const other = async () => { try { await api('POST', '/api/auth/logout'); } catch { /* the page reloads anyway */ } if (retry) location.reload(); else location.assign('/'); };
  mountAuth(stateCard({
    icon: expired ? 'clock' : 'lock', tone: expired ? 'info' : 'danger', title: t(expired ? 'gate.expiredTitle' : 'gate.deniedTitle'), text,
    actions: expired && host ? [{ label: t('gate.reopen', { host }), icon: 'refresh', href: 'https://' + host }]
      : [{ label: t('gate.otherAccount'), icon: 'user', run: other }, { label: t('gate.toApp'), icon: 'home', run: () => location.assign('/') }],
    foot: true,
  }));
  return nothing;
}
