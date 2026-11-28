/* Caddy: the pages of the proxy part. The pattern of every app on the base: texts through t() (I18N-01), the frame from shell(), pages from router(),
 * data through api(), forms with field(), a dialog for adding and editing, an empty state, settings that follow the person. */
import { addMessages, t } from '/base/i18n.js';
import { api, shell, router, pwa } from '/base/base.js';
import { start } from '/base/auth.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';
import { overviewPage } from '/pages/overview.js';
import { routesPage } from '/pages/routes.js';
import { domainsPage } from '/pages/domains.js';
import { domainPage } from '/pages/domain.js';
import { settingsPage } from '/pages/settings.js';
import { gatePage, deniedPage, decode as decodeGate } from '/pages/gate.js';
import { protectionPage } from '/pages/protection.js';
import { statsPage } from '/pages/stats.js';
import { providersPage } from '/pages/providers.js';
import { appsPage } from '/pages/apps.js';
import { clearPage, startLive, watchMenu } from '/pages/live.js';

addMessages('de', de);
addMessages('en', en);
pwa();

// a person sent here from a protected host sees where the sign-in leads
const gateAsk = location.hash.startsWith('#/gate/') ? decodeGate(location.hash.slice(7)) : null;
start({ icon: 'shield', line: gateAsk && gateAsk.host ? t('gate.signInFor', { host: gateAsk.host }) : undefined, onSignedIn: run });

function run(me) {
  const frame = shell({
    app: { name: me.app.name, icon: 'shield' },
    // Access is not here until its milestone: the navigation never shows a page that does nothing
    nav: [
      { label: t('nav.overview'), icon: 'home', href: '#/' },
      { label: t('nav.routes'), icon: 'list', href: '#/routes' },
      { label: t('nav.domains'), icon: 'globe', href: '#/domains' },
      { label: t('nav.providers'), icon: 'key', href: '#/providers' },
      { label: t('nav.apps'), icon: 'grid', href: '#/apps' },
      { label: t('nav.protection'), icon: 'lock', href: '#/protection' },
      { label: t('nav.stats'), icon: 'activity', href: '#/stats' },
      { label: t('shell.settings'), icon: 'sliders', href: '#/settings', foot: true },
    ],
    person: { name: me.user },
    menu: [{ label: t('shell.settings'), icon: 'sliders', href: '#/settings' }],
    onSignOut: async () => { const r = await api('POST', '/api/auth/logout'); if (r && r.hubLogoutUrl) location.assign(r.hubLogoutUrl); else location.reload(); },
  });
  document.body.append(frame.el);
  watchMenu();
  startLive();
  const pages = {};
  // a page's live listeners go with the page
  const own = (fn) => (p) => { clearPage(); return fn(p); };
  Object.assign(pages, router(Object.fromEntries(Object.entries({
    '/': () => overviewPage(pages),
    '/routes': () => routesPage(pages),
    '/routes/history': () => routesPage(pages, { tab: 'history' }),
    '/domains': () => domainsPage(pages),
    '/providers': () => providersPage(pages),
    '/apps': () => appsPage(pages),
    '/domains/:id': (p) => domainPage(pages, { id: p.id }),
    '/domains/:id/records': (p) => domainPage(pages, { id: p.id, tab: 'dns' }),
    '/domains/:id/edit': (p) => domainPage(pages, { id: p.id, edit: true }),
    '/protection': () => protectionPage(me),
    '/stats': () => statsPage(me),
    '/stats/:host': (p) => statsPage(me, { host: decodeURIComponent(p.host) }),
    '/settings': () => settingsPage(me),
    // where a protected host sends a person to sign in, and where a ticket that did not work ends up
    '/gate/:data': (p) => gatePage(p),
    '/gate-denied/:code': (p) => deniedPage(p),
  }).map(([k, fn]) => [k, own(fn)])), frame));
}
