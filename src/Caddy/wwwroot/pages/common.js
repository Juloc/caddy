/* What the pages of the proxy part share: the status, the bar "N changes · Apply", words for changes and states. */
import { t, tp, fmtAgo, hasKey } from '/base/i18n.js';
import { h, icon, api, badge, actionBar } from '/base/base.js';
import { openApply } from './apply.js';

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

/** The bar at the bottom of a page: "+ Route" and, while changes wait, "Anwenden (n)". One bar per page, updated in place, closed when the page is left. */
let bar = null;
export function closeBar() { if (bar) { bar.el.remove(); bar = null; } }
export function mainBar({ pending = 0, onRoute, onDone, addLabel }) {
  const actions = (n) => [
    ...(onRoute ? [{ label: addLabel || t('bar.route'), icon: 'plus', kind: 'primary', run: () => { onRoute(); return false; } }] : []),
    ...(n ? [{ label: tp('bar.apply', n), kind: 'primary', run: () => { openApply({ onDone }); return false; } }] : []),
  ];
  if (bar) bar.update({ actions: actions(pending) });
  else bar = actionBar({ actions: actions(pending) });
  return { update: (n) => bar && bar.update({ actions: actions(n) }) };
}
/** Domains and the pages still to be rebuilt: the old bar "N changes · Review", now opening the apply dialog. */
export function pendingBar(count) {
  closeBar();
  if (!count) return;
  bar = actionBar({ text: tp('apply.pending', count), icon: 'refresh', actions: [{ label: t('apply.review'), kind: 'primary', run: () => { openApply({ onDone: () => location.reload() }); return false; } }] });
}
addEventListener('hashchange', closeBar);

/** The time of day and the day in words come from the base since 0.4.7 (fmtTime, fmtDayLabel of i18n.js). */
export { fmtTime, fmtDayLabel as dayLabel } from '/base/i18n.js';

/** Today's hourly values up to the current hour (UTC, like the server's buckets): the hours still to come stay out of a spark(). */
export const hoursSoFar = (values = []) => values.slice(0, Math.max(2, new Date().getUTCHours() + 1));

/** The title of a revision: its reason, else the one host it changed, else "n Änderungen", else its kind. */
export const revisionTitle = (r) => { const list = r.changes || []; return r.reason || (list.length === 1 ? list[0].subject : list.length > 1 ? tp('rt.changesN', list.length) : t('rev.kind.' + r.kind)); };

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

/* ---------- countries (ARCHITECTURE, section 12): a flag from the ISO code (regional indicator letters) and the name in the language of the page; no country name is in the code ---------- */
export const flagOf = (code) => (/^[A-Z]{2}$/.test(code || '') ? String.fromCodePoint(...[...code].map((c) => 0x1F1A5 + c.charCodeAt(0))) : '');
let names = null, namesLang = '';
export function countryName(code) {
  const lang = document.documentElement.lang || 'de';
  try { if (!names || namesLang !== lang) { names = new Intl.DisplayNames([lang], { type: 'region' }); namesLang = lang; } return names.of(code) || code; } catch { return code; }
}
/** The flag and the code beside an address, the country's name as its title; nothing when the server knows no country. */
export const countryTag = (code) => (code ? h('span', { class: 'sh-flag', title: countryName(code) }, h('span', { class: 'sh-flag-icon', 'aria-hidden': 'true', text: flagOf(code) }), h('span', { class: 'sh-flag-code', text: code })) : null);
