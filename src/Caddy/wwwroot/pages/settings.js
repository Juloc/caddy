/* Einstellungen (REDESIGN, "Einstellungen"): one list in the groups Für dich, Proxy and System. Each row has a tonal icon, a name, one short line and its value at the right.
 * Simple settings are changed in the row and saved on change; bigger parts fold open under their row (the cards of the base sit inside, flattened by the css). */
import { t, LANG_CHOICES, getPref, setPref, fmtNumber } from '/base/i18n.js';
import { h, icon, api, dropdown, segmented, switchField, toast, theme, prefs, errorText, ApiError } from '/base/base.js';
import { appearanceCard, securityCard, devicesCard, historyCard, installationCard, aboutCard } from '/base/account.js';
import { dbipCredit } from './shield.js';
import { peopleCard } from '/base/people.js';
import { hubCard } from '/base/hub.js';
import { importPanel } from './import.js';

// an empty value forgets the setting: the default applies again
const put = (key, value) => (value === null || value === '' || value === undefined ? api('DELETE', '/api/instance-settings/' + key) : api('PUT', '/api/instance-settings/' + key, { value }));
const noSpell = { autocomplete: 'off', autocapitalize: 'none', spellcheck: 'false' };
const CEILINGS = [512, 1024, 2048, 4096, 8192, 16384];
const sizeText = (mb) => (mb >= 1024 ? fmtNumber(mb / 1024, mb % 1024 ? 1 : 0) + ' GB' : fmtNumber(mb) + ' MB');

export async function settingsPage(me) {
  const admin = me.roles.includes('admin');
  const [stored, reader] = admin ? await Promise.all([api('GET', '/api/instance-settings').then((r) => r.settings), api('GET', '/api/stats/reader').catch(() => null)]) : [{}, null];

  /** A text or number field in a row: saved when it changes. */
  const input = (key, { type = 'text', placeholder = '', def, min, max, wide = true, label }) => {
    const el = h('input', { class: 'input set-input' + (wide ? ' wide' : ''), type, name: key, value: stored[key] ?? '', placeholder, 'aria-label': label, ...(type === 'number' ? { inputmode: 'numeric', min, max } : noSpell) });
    el.addEventListener('change', async () => {
      const raw = el.value.trim(), v = type === 'number' ? (raw === '' ? null : Number(raw)) : raw;
      try { await put(key, v === def ? null : v); stored[key] = v === null ? undefined : v; el.classList.remove('invalid'); toast(t('common.saved'), { kind: 'ok' }); }
      catch (e) { if (!(e instanceof ApiError)) throw e; el.classList.add('invalid'); toast(e.fields && e.fields.value ? t('field.' + e.fields.value) || errorText(e) : errorText(e), { kind: 'danger' }); }
    });
    return el;
  };
  const toggle = (key, { on, label }) => {
    const sw = switchField({ label: '', name: key, checked: on(stored[key]), onchange: async (e) => {
      const checked = e.currentTarget.checked;
      try { await put(key, checked === (key === 'stats.enabled') ? null : checked); stored[key] = checked; toast(t('common.saved'), { kind: 'ok' }); } catch (err) { e.currentTarget.checked = !checked; toast(errorText(err), { kind: 'danger' }); }
    } });
    sw.querySelector('input').setAttribute('aria-label', label); sw.classList.add('set-switch');
    return sw;
  };
  const labelled = (text, control) => h('label', { class: 'set-field' }, h('span', { text }), control);

  /** One row. fold: a function that makes the folded part on first opening. control: what sits at the right of the row. */
  const row = ({ ic, name, line, control, fold }) => {
    const text = h('span', { class: 'set-text' }, h('b', { text: name }), h('span', { text: line }));
    const mark = h('span', { class: 'set-icon' }, icon(ic));
    const body = h('div', { class: 'set-body', hidden: true });
    const head = h('div', { class: 'set-head' });
    if (fold) {
      let built = false;
      const btn = h('button', { class: 'set-toggle', type: 'button', 'aria-expanded': 'false', onclick: () => {
        const on = btn.getAttribute('aria-expanded') !== 'true';
        if (on && !built) { built = true; body.append(fold()); }
        btn.setAttribute('aria-expanded', String(on)); body.hidden = !on; el.classList.toggle('open', on);
      } }, mark, text, icon('down'));
      head.append(btn);
    } else head.append(h('div', { class: 'set-toggle plain' }, mark, text));
    if (control) head.append(h('div', { class: 'set-ctl' }, control));
    const el = h('li', { class: 'set-row' }, head, body);
    return el;
  };
  const group = (title, rows) => h('section', { class: 'set-group' }, h('h2', { class: 'set-title', text: title }), h('ul', { class: 'panel set-list' }, rows));

  /* ----- Für dich ----- */
  const scheme = segmented({ name: 'scheme', label: t('settings.scheme'), value: theme.get(), options: [['auto', t('settings.schemeAuto')], ['light', t('settings.schemeLight')], ['dark', t('settings.schemeDark')]],
    onchange: (v) => { theme.set(v); prefs.set('scheme', v).catch((e) => toast(errorText(e), { kind: 'danger' })); } });
  const lang = dropdown({ name: 'lang', value: getPref(), options: LANG_CHOICES, label: t('settings.language'), search: false, onchange: async (v) => { setPref(v); try { await prefs.set('lang', v); } catch { /* kept locally */ } location.reload(); } });
  lang.classList.add('set-lang');
  const you = group(t('set.g.you'), [
    row({ ic: 'sun', name: t('settings.appearance'), line: t('set.appearance.line'), control: h('div', { class: 'set-pair' }, scheme, lang) }),
    row({ ic: 'lock', name: t('account.security'), line: t('set.security.line'), fold: () => securityCard(me) }),
    row({ ic: 'phone', name: t('set.devices'), line: t('set.devices.line'), fold: () => devicesCard() }),
    row({ ic: 'clock', name: t('set.history'), line: t('set.history.line'), fold: () => historyCard() }),
  ]);

  /* ----- Proxy ----- */
  const numberFold = (key, label, def, min, max) => labelled(label, input(key, { type: 'number', def, min, max, wide: false, label }));
  const proxy = admin ? group(t('set.g.proxy'), [
    row({ ic: 'shield', name: t('set.certs'), line: t('set.certs.line'), control: input('acme.email', { type: 'email', placeholder: t('set.acmeEmail.ph'), label: t('set.acmeEmail') }),
      fold: () => h('div', { class: 'set-fields' }, numberFold('cert.warnDays', t('set.cert.warnDays'), 21, 2, 90), numberFold('cert.criticalDays', t('set.cert.criticalDays'), 7, 1, 60),
        h('div', { class: 'set-field' }, toggle('acme.staging', { on: (v) => v === true, label: t('set.acmeStaging') }), h('span', { class: 'set-hint', text: t('set.acmeStagingHint') }))) }),
    row({ ic: 'globe', name: t('set.gate'), line: t('set.gate.line'), control: input('gate.appUrl', { placeholder: 'https://caddy.example.com', label: t('set.gateAppUrl') }),
      fold: () => h('div', { class: 'set-fields' }, numberFold('gate.publicPort', t('set.gatePublicPort'), 443, 1, 65535), h('p', { class: 'set-hint', text: t('set.gatePublicPortHint') })) }),
    row({ ic: 'activity', name: t('nav.stats'), line: t('set.stats.line'), control: (() => {
      const max = stored['stats.maxMegabytes'] ?? 4096, opts = [...new Set([...CEILINGS, max])].sort((a, b) => a - b).map((v) => [String(v), sizeText(v)]);
      const dd = dropdown({ name: 'stats.maxMegabytes', value: String(max), options: opts, label: t('set.stats.maxMegabytes'), search: false, onchange: async (v) => { try { await put('stats.maxMegabytes', Number(v) === 4096 ? null : Number(v)); stored['stats.maxMegabytes'] = Number(v); toast(t('common.saved'), { kind: 'ok' }); } catch (e) { toast(errorText(e), { kind: 'danger' }); } } });
      dd.classList.add('set-ceiling');
      return h('div', { class: 'set-pair' }, h('span', { class: 'set-value', text: t('set.stats.of', { used: reader ? sizeText(Math.round(reader.sizes.total / 1048576)) : '–' }) }), dd, toggle('stats.enabled', { on: (v) => v !== false, label: t('set.statsEnabled') }));
    })() }),
    row({ ic: 'refresh', name: t('set.probe'), line: t('set.probe.line'), control: input('proxy.probeAddress', { placeholder: 'caddy:443', label: t('set.probeAddress') }) }),
  ]) : null;

  /* ----- System ----- */
  const system = group(t('set.g.system'), [
    ...(admin ? [row({ ic: 'user', name: t('set.people'), line: t('set.people.line'), fold: () => peopleCard(me) }), row({ ic: 'key', name: t('set.hub'), line: t('set.hub.line'), fold: () => hubCard(me) }),
      row({ ic: 'download', name: t('set.import'), line: t('set.import.line'), fold: () => importPanel(() => { location.hash = '#/routes'; }) }),
      row({ ic: 'database', name: t('set.install'), line: t('set.install.line'), fold: () => installationCard() })] : []),
    row({ ic: 'info', name: t('set.about'), line: t('set.about.line'), fold: () => h('div', { class: 'stack s' }, aboutCard(me), h('p', { class: 'sh-small' }, t('sh.about') + ' ', dbipCredit())) }),
  ]);
  return { title: '', body: h('div', { class: 'page set-page stack l' }, you, proxy, system) };
}
