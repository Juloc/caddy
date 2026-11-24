/* What the pages of the proxy part share: the status, the bar "N changes · Apply", words for changes and states. */
import { t, tp, fmtAgo, hasKey } from '/base/i18n.js';
import { h, icon, api, badge, floatBar } from '/base/base.js';

export const hostOf = (domain, label) => (label ? label + '.' : '') + domain;
export const getStatus = () => api('GET', '/api/proxy/status');

/** All pages of a list that comes in cursor pages (LIST-01), up to a sensible number: these lists are short. */
export async function loadAll(url, limit = 200, max = 5) {
  const items = [];
  let cursor = null;
  for (let i = 0; i < max; i++) {
    const page = await api('GET', `${url}${url.includes('?') ? '&' : '?'}limit=${limit}` + (cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''));
    items.push(...page.items);
    cursor = page.next;
    if (!cursor) break;
  }
  return items;
}

const STATE_KIND = { applied: 'ok', applying: 'accent', rejected: 'warn', rolled_back: 'warn', failed: 'danger', unknown: 'danger' };
export const stateBadge = (state) => badge(t('rev.state.' + state), STATE_KIND[state] || '');

/** A text for a code of the server: the error text, else the field text, else nothing. */
export const codeText = (code, fallback = '') => (code && hasKey('err.' + code) ? t('err.' + code) : fallback);

/** One change in plain words: "Route app.example.com added". */
export function changeText(c) {
  const fields = (c.fields || []).map((f) => (hasKey('label.' + f) ? t('label.' + f) : f)).join(', ');
  return t('change.' + c.code, { subject: c.subject, fields });
}

/** The floating bar "N changes · Apply" while changes wait; closed when the page is left. */
let bar = null;
export function closeBar() { if (bar) { bar.el.remove(); bar = null; } }
export function pendingBar(count) {
  closeBar();
  if (!count) return;
  bar = floatBar({ text: tp('apply.pending', count), icon: 'refresh', actions: [{ label: t('apply.review'), kind: 'primary', run: () => { location.hash = '#/routes/apply'; } }] });
}
addEventListener('hashchange', closeBar);

export const kindIcon = { proxy: 'bolt', redirect: 'external', answer: 'file', custom: 'sliders' };

/** What a route does, in one line. */
export function targetText(r) {
  if (r.kind === 'proxy') return `${r.upstreamHost}:${r.upstreamPort}`;
  if (r.kind === 'redirect') return `${r.redirectPermanent ? '301' : '302'} → ${r.redirectTarget}`;
  if (r.kind === 'answer') return t('route.answer.short', { status: r.answerStatus });
  return t('route.custom.short');
}

export function when(v) { return v ? fmtAgo(v) : ''; }
export { h, icon };
