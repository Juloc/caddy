/* Caddy: the pages of the proxy part. The pattern of every app on the base: texts through t() (I18N-01), the frame from shell(), pages from router(),
 * data through api(), forms with field(), a dialog for adding and editing, an empty state, settings that follow the person. */
import { addMessages, t } from '/base/i18n.js';
import { h, api, shell, router } from '/base/base.js';
import { start } from '/base/auth.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';
import { overviewPage } from '/pages/overview.js';
import { routesPage } from '/pages/routes.js';
import { domainsPage } from '/pages/domains.js';
import { applyPage } from '/pages/apply.js';
import { settingsPage } from '/pages/settings.js';
import { gatePage, deniedPage } from '/pages/gate.js';
import { recordsPage } from '/pages/records.js';
import { protectionPage } from '/pages/protection.js';
import { statsPage } from '/pages/stats.js';
import { certificateBanner } from '/pages/certificates.js';
import { getStatus } from '/pages/common.js';

addMessages('de', de);
addMessages('en', en);
if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => { /* the app works without it */ });

start({ icon: 'shield', onSignedIn: run });

function run(me) {
  const frame = shell({
    app: { name: me.app.name, icon: 'shield' },
    // Access is not here until its milestone: the navigation never shows a page that does nothing
    nav: [
      { label: t('nav.overview'), icon: 'home', href: '#/' },
      { label: t('nav.routes'), icon: 'list', href: '#/routes' },
      { label: t('nav.domains'), icon: 'globe', href: '#/domains' },
      { label: t('nav.protection'), icon: 'lock', href: '#/protection' },
      { label: t('nav.stats'), icon: 'activity', href: '#/stats' },
      { label: t('shell.settings'), icon: 'sliders', href: '#/settings', foot: true },
    ],
    person: { name: me.user },
    menu: [{ label: t('shell.settings'), icon: 'sliders', href: '#/settings' }],
    onSignOut: async () => { const r = await api('POST', '/api/auth/logout'); if (r && r.hubLogoutUrl) location.assign(r.hubLogoutUrl); else location.reload(); },
  });
  document.body.append(frame.el);
  // a certificate about to run out is said on every page (under the head), not only where certificates are listed
  const banner = h('div', { class: 'banner' });
  frame.el.querySelector('.shell-main').before(banner);
  const refreshBanner = async () => { try { banner.replaceChildren(...[certificateBanner(await getStatus())].filter(Boolean)); } catch { banner.replaceChildren(); } };
  addEventListener('hashchange', refreshBanner);
  refreshBanner();
  const pages = {};
  Object.assign(pages, router({
    '/': () => overviewPage(pages),
    '/routes': () => routesPage(pages),
    '/domains': () => domainsPage(pages),
    '/domains/:id/records': (p) => recordsPage(pages, p),
    '/routes/apply': () => applyPage(pages),
    '/protection': () => protectionPage(me),
    '/stats': () => statsPage(me),
    '/settings': () => settingsPage(me),
    // where a protected host sends a person to sign in, and where a ticket that did not work ends up
    '/gate/:data': (p) => gatePage(p),
    '/gate-denied/:code': (p) => deniedPage(p),
  }, frame));
}
