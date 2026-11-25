/* Overview: one status line, what waits for an apply, the last applied changes. */
import { t, tp, fmtDate } from '/base/i18n.js';
import { h, icon, api, notice, badge, emptyState } from '/base/base.js';
import { getStatus, changeText, pendingBar, when } from './common.js';
import { revisionRow } from './routes.js';

export async function overviewPage(pages) {
  const [status, revisions] = await Promise.all([getStatus(), api('GET', '/api/revisions?limit=5')]);
  pendingBar(status.pendingChanges);
  const notices = [];
  if (!status.reachable) notices.push(notice(t('overview.unreachable'), 'danger'));
  if (status.banner === 'failed') notices.push(notice(t('overview.failed'), 'danger'));
  if (status.banner === 'unknown') notices.push(notice(t('overview.unknown'), 'danger'));
  if (status.drift) notices.push(notice(t('overview.drift'), 'warn'));
  if (status.ddnsTrouble) notices.push(h('a', { class: 'banner-link', href: '#/domains' }, notice(tp('ddns.trouble', status.ddnsTrouble), 'warn')));

  const facts = h('dl', { class: 'facts' },
    h('dt', { text: t('overview.proxy') }), h('dd', null, status.reachable ? badge(t('overview.answers'), 'ok') : badge(t('overview.silent'), 'danger')),
    h('dt', { text: t('overview.live') }), h('dd', { text: status.liveRevisionId ? `${when(status.appliedAt)} (${fmtDate(status.appliedAt)})` : t('overview.never') }),
    h('dt', { text: t('overview.pending') }), h('dd', null, status.pendingChanges ? badge(tp('apply.pending', status.pendingChanges), 'accent') : t('overview.noPending')));

  const pending = status.changes.length ? h('section', { class: 'card stack s' },
    h('h2', { class: 'card-title', text: t('apply.changes') }),
    h('ul', { class: 'changes' }, status.changes.slice(0, 8).map((c) => h('li', { text: changeText(c) }))),
    status.changes.length > 8 ? h('p', { class: 'muted', text: t('overview.andMore', { n: status.changes.length - 8 }) }) : null,
    h('div', { class: 'cluster' }, h('a', { class: 'btn primary', href: '#/routes/apply' }, icon('check'), t('apply.review')))) : null;

  const recent = revisions.items.length
    ? h('section', { class: 'stack s' }, h('h2', { class: 'section-title', text: t('history.title') }), h('ul', { class: 'list' }, revisions.items.map((r) => revisionRow(r, { onChange: () => pages.refresh() }))))
    : emptyState({ icon: 'globe', title: t('overview.empty.title'), text: t('overview.empty.text'), action: { label: t('domains.new'), icon: 'plus', run: () => { location.hash = '#/domains'; } } });

  return { title: t('overview.title'), sub: t('overview.sub'), body: h('div', { class: 'page stack l' }, ...notices, h('section', { class: 'card stack s' }, h('h2', { class: 'card-title', text: t('overview.status') }), facts), pending, recent) };
}
