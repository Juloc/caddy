/* Settings: the cards of the base, with the proxy's own settings in between (administrator). */
import { t } from '/base/i18n.js';
import { h, api, field, switchField, formValues, showErrors, clearErrors, toast, errorText, ApiError, busy } from '/base/base.js';
import { appearanceCard, securityCard, devicesCard, historyCard, installationCard, aboutCard } from '/base/account.js';
import { peopleCard } from '/base/people.js';
import { hubCard } from '/base/hub.js';

const TEXTS = ['acme.email', 'proxy.probeAddress', 'gate.appUrl'];
const NUMBERS = [['cert.warnDays', 21, 2, 90], ['cert.criticalDays', 7, 1, 60], ['stats.maxMegabytes', 4096, 64, 10485760]];
const PORT = ['gate.publicPort', 443, 1, 65535];

export async function settingsPage(me) {
  const isAdmin = me.roles.includes('admin');
  const stored = isAdmin ? (await api('GET', '/api/instance-settings')).settings : {};
  const proxyCard = isAdmin ? proxySettingsCard(stored) : null;
  return {
    title: t('settings.title'),
    body: h('div', { class: 'page narrow stack l' }, appearanceCard(), proxyCard, securityCard(me), devicesCard(), historyCard(),
      isAdmin ? peopleCard(me) : null, isAdmin ? hubCard(me) : null, isAdmin ? installationCard() : null, aboutCard(me)),
  };
}

function proxySettingsCard(s) {
  const form = h('form', { class: 'form' },
    field({ label: t('set.acmeEmail'), name: 'acme.email', type: 'email', value: s['acme.email'] || '', hint: t('set.acmeEmailHint'), autocomplete: 'off' }),
    switchField({ label: t('set.acmeStaging'), hint: t('set.acmeStagingHint'), name: 'acme.staging', checked: s['acme.staging'] === true }),
    h('div', { class: 'grid2' },
      ...NUMBERS.map(([key, def, min, max]) => field({ label: t('set.' + key), name: key, type: 'number', value: s[key] ?? def, min, max, inputmode: 'numeric' }))),
    switchField({ label: t('set.statsEnabled'), hint: t('set.statsEnabledHint'), name: 'stats.enabled', checked: s['stats.enabled'] !== false }),
    field({ label: t('set.gateAppUrl'), name: 'gate.appUrl', value: s['gate.appUrl'] || '', hint: t('set.gateAppUrlHint'), placeholder: 'https://caddy.example.com', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
    field({ label: t('set.gatePublicPort'), name: PORT[0], type: 'number', value: s[PORT[0]] ?? PORT[1], min: PORT[2], max: PORT[3], inputmode: 'numeric', hint: t('set.gatePublicPortHint') }),
    field({ label: t('set.probeAddress'), name: 'proxy.probeAddress', value: s['proxy.probeAddress'] || '', hint: t('set.probeAddressHint'), placeholder: 'caddy:443', autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' }),
    h('div', { class: 'cluster' }, h('button', { class: 'btn primary', type: 'submit' }, t('common.save'))));
  form.setAttribute('novalidate', '');
  form.addEventListener('submit', async (e) => {
    e.preventDefault(); clearErrors(form);
    const v = formValues(form);
    try {
      await busy(form.querySelector('button[type=submit]'), (async () => {
        await put('acme.staging', v['acme.staging']);
        await put('stats.enabled', v['stats.enabled'] ? null : false);
        for (const k of TEXTS) await put(k, v[k] || null);
        for (const [k] of NUMBERS) await put(k, v[k] ? Number(v[k]) : null);
        await put(PORT[0], v[PORT[0]] && Number(v[PORT[0]]) !== PORT[1] ? Number(v[PORT[0]]) : null);
      })());
      toast(t('common.saved'), { kind: 'ok' });
    } catch (err) { if (err instanceof ApiError) toast(errorText(err), { kind: 'danger' }); else throw err; }
  });
  return h('section', { class: 'card stack' }, h('h2', { class: 'card-title', text: t('set.title') }), form);
}

// an empty value forgets the setting: the default applies again
const put = (key, value) => (value === null || value === '' ? api('DELETE', '/api/instance-settings/' + key) : api('PUT', '/api/instance-settings/' + key, { value }));
