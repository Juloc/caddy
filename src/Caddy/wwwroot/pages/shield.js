/* Sperrlisten und Länder (ARCHITECTURE, section 12): two cards on the protection page. The lists (Spamhaus DROP, FireHOL Level 1) are fetched by the app once a day; the country rule
 * turns the chosen countries into networks the proxy refuses (or, as "only these", the only ones it lets in). Both go live with the next apply, except new DATA of a list, which the app applies itself. */
import { t, fmtAgo, fmtNumber, hasKey } from '/base/i18n.js';
import { h, icon, api, switchField, segmented, dropdown, toast, errorText, notice } from '/base/base.js';
import { chips } from '/base/parts.js';
import { flagOf, countryName } from './common.js';

const put = (key, value) => (value === null || value === undefined || value === '' ? api('DELETE', '/api/instance-settings/' + key) : api('PUT', '/api/instance-settings/' + key, { value }));
const errText = (code) => (code && hasKey('sh.err.' + code) ? t('sh.err.' + code) : code || '');

/** "DB-IP" credit (CC BY 4.0): next to every country feature and in "Über Caddy". */
export const dbipCredit = () => h('a', { class: 'sh-credit', href: 'https://db-ip.com', target: '_blank', rel: 'noopener', text: t('sh.credit') });

export function shieldPane({ onChanged } = {}) {
  const root = h('div', { class: 'stack sh-pane' });
  let S = null;
  const reload = async () => { S = await api('GET', '/api/shield'); draw(); };
  const saved = async () => { toast(t('sh.saved'), { kind: 'ok' }); await reload(); if (onChanged) onChanged(); };
  const safely = (fn) => async (...a) => { try { await fn(...a); } catch (e) { toast(errorText(e), { kind: 'danger' }); await reload().catch(() => {}); } };

  /* ----- the lists ----- */
  const listCard = () => {
    const rows = S.lists.map((l) => {
      const sw = switchField({ label: l.name, checked: l.enabled, name: 'shield.' + l.id, onchange: safely(async (e) => { await put('shield.' + l.id + '.enabled', e.target.checked ? null : false); await saved(); }) });
      const state = !l.enabled ? h('span', { class: 'dm-chip idle', text: t('sh.state.off') })
        : l.state === 'never' ? h('span', { class: 'dm-chip warn', text: t('sh.state.never') })
        : h('span', { class: 'dm-chip ' + (l.live ? 'ok' : 'warn'), text: l.live ? t('sh.state.live') : t('sh.state.waits') });
      const facts = [l.state !== 'never' ? t('sh.count', { n: fmtNumber(l.count) }) : null, l.fetchedAt ? t('sh.fetched', { ago: fmtAgo(l.fetchedAt) }) : null].filter(Boolean).join(' · ');
      return h('li', { class: 'sh-row' },
        h('div', { class: 'sh-row-main' }, sw, h('span', { class: 'sh-facts', text: facts }), l.note ? h('span', { class: 'sh-note', text: l.note }) : null,
          l.error ? h('span', { class: 'sh-err' }, icon('alert'), t('sh.failed', { why: errText(l.error) }) + (l.state === 'ok' ? ' ' + t('sh.keptList') : '')) : null),
        h('div', { class: 'sh-row-end' }, state, h('a', { class: 'btn mini quiet', href: l.home, target: '_blank', rel: 'noopener' }, icon('external'), t('sh.source'))));
    });
    const refresh = h('button', { class: 'btn mini', type: 'button', onclick: safely(async (e) => {
      e.currentTarget.disabled = true;
      try { S = await api('POST', '/api/shield/refresh'); draw(); toast(t('sh.refreshed'), { kind: 'ok' }); } finally { e.currentTarget.disabled = false; }
    }) }, icon('refresh'), t('sh.refresh'));
    return h('section', { class: 'panel sh-card' }, h('div', { class: 'sh-head' }, h('h3', { class: 'section-title', text: t('sh.lists.title') }), refresh),
      h('p', { class: 'pr-note', text: t('sh.lists.note') }), h('ul', { class: 'sh-list' }, rows),
      h('p', { class: 'sh-small', text: t('sh.lists.when') }));
  };

  /* ----- the countries ----- */
  const countryCard = () => {
    const c = S.country;
    const lang = document.documentElement.lang || 'de';
    const collator = new Intl.Collator(lang);
    const nameOf = (code) => countryName(code);
    const chosen = c.countries;
    const mode = segmented({ name: 'sh-mode', label: t('sh.country.mode'), value: c.mode, options: [['off', t('sh.mode.off')], ['block', t('sh.mode.block')], ['allow', t('sh.mode.allow')]],
      onchange: safely(async (v) => { await put('shield.country.mode', v === 'off' ? null : v); await saved(); }) });
    const catalog = S.catalog.filter((x) => !chosen.includes(x.code)).map((x) => ({ code: x.code, name: nameOf(x.code) })).sort((a, b) => collator.compare(a.name, b.name))
      .map((x) => [x.code, `${flagOf(x.code)}  ${x.name} (${x.code})`]);
    const add = dropdown({ name: 'sh-add', value: '', options: catalog, label: t('sh.country.add'), placeholder: t('sh.country.add'), search: true,
      onchange: safely(async (v) => { if (!v) return; await put('shield.country.codes', [...chosen, v].sort()); await saved(); }) });
    add.classList.add('sh-add');
    const chosenChips = chosen.length
      ? chips({ label: t('sh.country.chosen'), multiple: true, value: chosen, items: chosen.map((code) => ({ value: code, label: `${flagOf(code)} ${nameOf(code)}` })),
        onchange: safely(async (now) => { await put('shield.country.codes', now.length ? [...now].sort() : null); await saved(); }) })
      : h('p', { class: 'sh-small', text: t('sh.country.none') });
    const continents = chips({ label: t('sh.country.continents'), multiple: true, value: c.continents, items: S.continents.map((k) => ({ value: k, label: t('sh.cont.' + k) })),
      onchange: safely(async (now) => { await put('shield.country.continents', now.length ? [...now].sort() : null); await saved(); }) });

    const on = c.mode !== 'off' && (chosen.length > 0 || c.continents.length > 0);
    const facts = [];
    if (!c.dataReady) facts.push(notice(t(c.state === 'error' ? 'sh.data.failed' : 'sh.data.none', { why: errText(c.error) }), c.mode === 'allow' ? 'danger' : 'warn'));
    else {
      facts.push(h('p', { class: 'sh-facts', text: [t('sh.data.line', { version: c.version || '', rows: fmtNumber(c.rows) }), c.fetchedAt ? t('sh.fetched', { ago: fmtAgo(c.fetchedAt) }) : null].filter(Boolean).join(' · ') }));
      if (c.error) facts.push(h('p', { class: 'sh-err' }, icon('alert'), t('sh.failed', { why: errText(c.error) }) + ' ' + t('sh.keptData')));
    }
    if (on) {
      const over = c.ranges > c.maxRanges;
      facts.push(h('p', { class: 'sh-range' + (over ? ' over' : ''), text: t('sh.ranges', { n: fmtNumber(c.ranges), max: fmtNumber(c.maxRanges) }) }));
      if (over) facts.push(notice(t('sh.tooLarge', { max: fmtNumber(c.maxRanges) }), 'danger'));
      facts.push(h('span', { class: 'dm-chip ' + (c.live ? 'ok' : 'warn'), text: c.live ? t('sh.state.live') : t('sh.state.waits') }));
    }
    return h('section', { class: 'panel sh-card' }, h('div', { class: 'sh-head' }, h('h3', { class: 'section-title', text: t('sh.country.title') })),
      h('p', { class: 'pr-note', text: t('sh.country.note') }),
      mode, c.mode === 'allow' ? h('p', { class: 'sh-small', text: t('sh.allow.warn') }) : null,
      h('div', { class: 'sh-pick' }, h('span', { class: 'field-label', text: t('sh.country.chosen') }), chosenChips, add),
      h('div', { class: 'sh-pick' }, h('span', { class: 'field-label', text: t('sh.country.continents') }), continents),
      ...facts,
      h('p', { class: 'sh-small', text: t('sh.never') }), dbipCredit());
  };

  function draw() {
    if (!S) return;
    const focus = root.contains(document.activeElement) ? document.activeElement : null;
    root.replaceChildren(...[S.applyBlocked ? notice(t('sh.applyBlocked'), 'warn') : null, listCard(), countryCard()].filter(Boolean));
    if (focus && focus.name) { const again = root.querySelector(`[name="${focus.name}"]`); if (again && again.focus) again.focus(); }
  }

  return { el: root, reload };
}
