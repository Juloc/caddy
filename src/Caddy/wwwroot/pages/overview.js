/* Übersicht (REDESIGN): a head of fixed height with the state of the proxy, four tiles with equal upper parts (requests, protection, certificates, DDNS), the last changes.
 * Live: /api/live/overview sends only what changed; the numbers are changed in place, a list is drawn again only when its own data changed, and an event lights up where it happened. */
import { t, tp, fmtNumber, fmtDay, fmtAgo } from '/base/i18n.js';
import { h, icon, api, openDialog, toast, errorText } from '/base/base.js';
import { flash, spark } from '/base/parts.js';
import { getStatus, mainBar, fmtTime, hoursSoFar, revisionTitle } from './common.js';
import { onLive, liveState, whenLive, onPageEnd } from './live.js';
import { openApply } from './apply.js';
import { openRouteDialog } from './routes.js';

const NEEDS_YOU = new Set(['flapping', 'stopped', 'changed_elsewhere']);
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const setText = (el, v) => { if (el.textContent !== v) el.textContent = v; };

/** "noch 23 Min.": the time left until a date, in the smallest unit that says it. */
export function timeLeft(until, now = Date.now()) {
  if (new Date(until).getUTCFullYear() >= 9999) return t('pr.noEnd');   // a block for ever (BlockService.Forever)
  const min = Math.max(0, Math.round((new Date(until).getTime() - now) / 60000));
  if (min < 60) return t('ov.left', { v: t('dur.min', { n: min }) });
  if (min < 1440) return t('ov.left', { v: t('dur.hour', { n: Math.round(min / 60) }) });
  return t('ov.left', { v: t('dur.day', { n: Math.round(min / 1440) }) });
}

export async function overviewPage(pages) {
  const [revs, certs, ddns, status, live] = await Promise.all([api('GET', '/api/revisions?limit=3'), api('GET', '/api/certificates'), api('GET', '/api/ddns-jobs'), getStatus(), whenLive()]);
  const data = { certs: certs.items, ddns: ddns.items, revisions: revs.items };
  const view = { status: live.proxy ? live.proxy.status : status, routes: live.proxy ? live.proxy.routes : null, domains: live.proxy ? live.proxy.domains : null, appRoutes: live.proxy ? live.proxy.appRoutes || 0 : 0 };
  let faultSince = null;

  /* ---------- the head ---------- */
  const head = h('section', { class: 'ov-head', 'aria-live': 'polite' });
  let headSig = '';
  const recheck = async (e) => {
    const b = e.currentTarget; b.disabled = true;
    try { const s = await getStatus(); view.status = s; paintHead(); } catch (err) { toast(errorText(err), { kind: 'danger' }); } finally { b.disabled = false; }
  };
  const rollback = () => openApply({ title: t('ov.rollback'), previewUrl: `/api/revisions/${view.status.liveRevisionId}/preview`, applyUrl: `/api/revisions/${view.status.liveRevisionId}/back-to`, onDone: () => pages.refresh() });
  const btn = (label, run, kind = 'primary') => h('button', { class: 'btn ' + kind, type: 'button', onclick: run }, label);
  function headModel() {
    const s = view.status, c = s.certificates || {};
    const expiring = (c.warning || 0) + (c.critical || 0);
    const applied = s.appliedAt ? t('ov.applied', { time: fmtTime(s.appliedAt) }) : '';
    const counts = view.routes === null ? '' : [tp('ov.routes', view.routes), view.appRoutes ? t('ov.fromApps', { n: view.appRoutes }) : '', tp('ov.domains', view.domains)].filter(Boolean).join(' · ');
    if (!s.reachable || s.banner === 'failed' || s.banner === 'unknown') {
      const title = !s.reachable ? t('ov.fault') : s.banner === 'failed' ? t('ov.failed') : t('ov.unknown');
      const sub = [faultSince ? t('ov.since', { time: fmtTime(faultSince) }) : '', s.appliedAt ? t('ov.lastGood', { time: fmtTime(s.appliedAt) }) : ''].filter(Boolean).join(' · ');
      return { kind: 'fault', icon: 'alert', title, sub, buttons: [['ov.recheck', recheck, 'neutral'], ...(s.liveRevisionId ? [['ov.rollback', rollback, 'danger']] : [])] };
    }
    if (s.banner === 'empty') return { kind: 'fault', icon: 'alert', title: t('ov.empty'), sub: t('ov.empty.sub'), buttons: [['ov.restore', () => openApply({ title: t('ov.restore'), onDone: () => pages.refresh() }), 'primary']] };
    if (s.pendingChanges || s.drift) {
      const title = s.pendingChanges ? tp('ov.pending', s.pendingChanges) : t('ov.drift');
      return { kind: 'wait', icon: 'refresh', title, sub: expiring ? tp('ov.expiring', expiring) : [applied, counts].filter(Boolean).join(' · '), buttons: [['ov.apply', () => openApply({ onDone: () => pages.refresh() }), 'primary']] };
    }
    if (expiring) return { kind: 'wait', icon: 'clock', title: tp('ov.expiring', expiring), sub: [applied, counts].filter(Boolean).join(' · '), buttons: [['ov.certs', () => { location.hash = '#/domains'; }, 'primary']] };
    if (!s.liveRevisionId && !view.routes) return { kind: 'new', icon: 'spark', title: t('ov.ready'), sub: t('ov.noRoute'), buttons: [] };
    return { kind: 'ok', icon: 'check-circle', title: t('ov.ok'), sub: [applied, counts].filter(Boolean).join(' · '), buttons: [] };
  }
  function paintHead() {
    const m = headModel();
    const sig = JSON.stringify([m.kind, m.title, m.sub, m.buttons.map((b) => b[0])]);
    if (sig === headSig) return;
    headSig = sig;
    head.className = 'ov-head ' + m.kind;
    head.replaceChildren(h('span', { class: 'ov-head-mark' }, icon(m.icon)),
      h('div', { class: 'ov-head-text' }, h('b', { text: m.title }), h('span', { text: m.sub })),
      ...(m.buttons.length ? [h('div', { class: 'ov-head-actions' }, m.buttons.map(([k, run, kind]) => btn(t(k), run, kind)))] : []));   // replaceChildren writes a null as the text "null"; h() skips it, this call does not
  }

  /* ---------- tiles: the upper part has one height in all four, so the lists start on one line ---------- */
  const tile = (cls, href, titleKey, iconName, top, list) => h(href ? 'a' : 'section', { class: 'panel ov-tile ' + cls, href },
    h('div', { class: 'ov-top' }, h('div', { class: 'ov-title' }, h('span', { class: 'ov-title-icon' }, icon(iconName)), h('span', { text: t(titleKey) }), href ? icon('right') : null), top), list);

  // requests
  const reqN = h('b', { class: 'ov-n', text: '0' }), reqSub = h('span', { class: 'ov-sub' }), reqSpark = spark([]);
  const reqList = h('ul', { class: 'ov-list' });
  const reqTile = tile('req', '#/stats', 'ov.req.title', 'activity', h('div', { class: 'ov-figure' }, h('div', { class: 'ov-figure-text' }, reqN, reqSub), reqSpark.el), reqList);
  let reqSig = '';
  function paintReq() {
    const r = liveState().requests || { requests: 0, errorRate: 0, hours: [], hosts: [] };
    setText(reqN, fmtNumber(r.requests));
    setText(reqSub, r.requests ? t('ov.req.errors', { pct: fmtNumber(r.errorRate * 100, r.errorRate && r.errorRate < 0.1 ? 1 : 0) }) : t('ov.req.none'));
    reqSpark.update(hoursSoFar(r.hours));
    const sig = JSON.stringify(r.hosts);
    if (sig !== reqSig) { reqSig = sig; reqList.replaceChildren(...rows(r.hosts, (x) => h('li', { class: 'ov-row' }, h('span', { class: 'ov-row-main mono', text: x.host }), h('span', { class: 'ov-row-end', text: fmtNumber(x.requests) })), t('ov.req.noHosts'))); }
  }

  // protection
  const protN = h('b', { class: 'ov-n', text: '0' }), protSub = h('span', { class: 'ov-sub' }), protSpark = spark([], { tone: 'danger' });
  const protList = h('ul', { class: 'ov-list' });
  const protTile = tile('prot', '#/protection', 'ov.prot.title', 'shield', h('div', { class: 'ov-figure' }, h('div', { class: 'ov-figure-text' }, protN, protSub), protSpark.el), protList);
  let blockIds = null;
  function paintProt(snapshot) {
    const p = liveState().protection;
    if (!p) { setText(protN, '–'); setText(protSub, t('ov.prot.admin')); protList.replaceChildren(...rows([], null, t('ov.prot.admin'))); return; }
    setText(protN, fmtNumber(p.activeBlocks));
    setText(protSub, t('ov.prot.limited', { n: fmtNumber(p.limitedToday) }));
    protSpark.update(hoursSoFar(p.limitedHours));
    const ids = p.lastBlocks.map((b) => b.id);
    if (!same(ids, blockIds)) {
      const fresh = blockIds && !snapshot ? ids.filter((i) => !blockIds.includes(i)) : [];
      blockIds = ids;
      protList.replaceChildren(...rows(p.lastBlocks, (b) => h('li', { class: 'ov-row block', dataset: { id: b.id } }, h('span', { class: 'ov-row-main' }, h('span', { class: 'mono', text: b.address }), h('span', { class: 'ov-row-sub', text: b.reason })), h('span', { class: 'ov-row-end left', dataset: { until: b.expiresAt }, text: timeLeft(b.expiresAt) })), t('ov.prot.none')));
      for (const id of fresh) { const li = protList.querySelector(`[data-id="${CSS.escape(id)}"]`); if (li) { li.classList.add('slide'); flash(li); flash(protTile); } }
    }
  }

  // certificates
  const certN = h('b', { class: 'ov-n', text: '0' }), certSub = h('span', { class: 'ov-sub' });
  const certList = h('ul', { class: 'ov-list' });
  const certTile = tile('cert', '#/domains', 'ov.cert.title', 'lock', h('div', { class: 'ov-figure' }, h('div', { class: 'ov-figure-text' }, certN, certSub)), certList);
  function paintCerts() {
    const items = data.certs, valid = items.filter((c) => c.state === 'ok'), soon = items.filter((c) => c.state === 'warning' || c.state === 'critical' || c.state === 'expired'), missing = items.filter((c) => c.state === 'missing');
    setText(certN, fmtNumber(items.length - missing.length));
    certTile.classList.toggle('warn', soon.length > 0);
    setText(certSub, !items.length ? t('ov.cert.none') : soon.length ? t('ov.cert.expiring', { n: soon.length }) : missing.length ? t('ov.cert.missing', { n: missing.length }) : t('ov.cert.allValid'));
    const next = [...soon, ...valid.filter((c) => !soon.includes(c))].sort((a, b) => new Date(a.notAfter) - new Date(b.notAfter)).slice(0, 2);
    certList.replaceChildren(...rows(next, (c) => h('li', { class: 'ov-row' + (soon.includes(c) ? ' warn' : '') }, h('span', { class: 'ov-row-main mono', text: c.subject }), h('span', { class: 'ov-row-end', text: c.state === 'expired' ? t('ov.cert.expired') : t('ov.cert.until', { date: fmtDay(c.notAfter) }) })), items.length ? t('ov.cert.waiting') : t('ov.cert.none'))); 
  }

  // DDNS
  const ddnsN = h('b', { class: 'ov-state', text: '' }), ddnsSub = h('span', { class: 'ov-sub' });
  const ddnsList = h('ul', { class: 'ov-list' });
  const ddnsTile = tile('ddns', '#/domains', 'ov.ddns.title', 'refresh', h('div', { class: 'ov-figure' }, h('div', { class: 'ov-figure-text' }, ddnsN, ddnsSub)), ddnsList);
  let ddnsSig = null;
  function paintDdns() {
    const jobs = data.ddns, first = jobs[0];
    const bad = jobs.some((j) => NEEDS_YOU.has(j.state) || j.state === 'error');
    ddnsTile.classList.toggle('bad', bad);
    if (!first) { setText(ddnsN, t('ov.ddns.none')); setText(ddnsSub, t('ov.ddns.setup')); }
    else { setText(ddnsN, t('ddns.state.' + first.state)); setText(ddnsSub, [first.fullName, first.lastValue].filter(Boolean).join(' · ')); }
    const sig = JSON.stringify(jobs.map((j) => [j.id, j.state, j.lastValue, j.lastRunAt]));
    if (sig !== ddnsSig) {
      const changed = ddnsSig !== null;
      ddnsSig = sig;
      ddnsList.replaceChildren(...rows(jobs.slice(0, 3), (j) => h('li', { class: 'ov-row' + (NEEDS_YOU.has(j.state) || j.state === 'error' ? ' bad' : '') }, h('span', { class: 'ov-row-main' }, h('span', { class: 'mono', text: j.fullName }), h('span', { class: 'ov-row-sub', text: j.lastRunAt ? t('ov.ddns.checked', { ago: fmtAgo(j.lastRunAt) }) : t('ddns.notRun') })), h('span', { class: 'ov-row-end', text: j.lastValue || '–' })), t('ov.ddns.none')));
      if (changed) flash(ddnsTile);
    }
  }

  /* ---------- the last changes ---------- */
  const recentList = h('ul', { class: 'ov-recent' });
  const recent = h('section', { class: 'panel ov-recent-panel' }, h('div', { class: 'ov-recent-head' }, h('b', { text: t('ov.recent') }), h('a', { class: 'btn mini quiet', href: '#/routes/history' }, t('ov.recent.all'))), recentList);
  let recentSig = null;
  function paintRecent() {
    const sig = JSON.stringify(data.revisions.map((r) => r.id));
    if (sig === recentSig) return;
    const changed = recentSig !== null; recentSig = sig;
    recentList.replaceChildren(...(data.revisions.length ? data.revisions.map((r) => h('li', null, h('a', { class: 'ov-recent-row', href: '#/routes/history' },
      h('span', { class: 'ov-dot ' + ({ applied: 'ok', rolled_back: 'warn', rejected: 'bad', failed: 'bad', unknown: 'bad' }[r.state] || '') }),
      h('span', { class: 'ov-row-main', text: revisionTitle(r) }),
      h('span', { class: 'ov-row-end', text: fmtAgo(r.createdAt) })))) : [h('li', { class: 'ov-empty', text: t('history.empty') })]));
    if (changed) flash(recentList.firstElementChild);
  }

  function rows(list, make, emptyText) {
    const out = list.map(make);
    if (!out.length && emptyText) out.push(h('li', { class: 'ov-empty', text: emptyText }));
    return out;
  }

  /* ---------- the bar at the bottom, and the live updates ---------- */
  const bar = mainBar({ pending: view.status.pendingChanges, onRoute: () => openRouteDialog({ onDone: () => pages.refresh() }), onDone: () => pages.refresh() });
  paintHead(); paintReq(); paintProt(true); paintCerts(); paintDdns(); paintRecent();

  let lastLive = view.status.liveRevisionId, lastCerts = JSON.stringify(view.status.certificates), lastTrouble = view.status.ddnsTrouble;
  onLive((s, keys, snapshot) => {
    if (keys.includes('proxy') && s.proxy) {
      const was = view.status.reachable;
      view.status = s.proxy.status; view.routes = s.proxy.routes; view.domains = s.proxy.domains; view.appRoutes = s.proxy.appRoutes || 0;
      if (!view.status.reachable && was !== false && !faultSince) faultSince = new Date();
      if (view.status.reachable) faultSince = null;
      paintHead(); bar.update(view.status.pendingChanges);
      // what the stream does not carry is asked again only when its trigger changed
      if (view.status.liveRevisionId !== lastLive) { lastLive = view.status.liveRevisionId; api('GET', '/api/revisions?limit=3').then((r) => { data.revisions = r.items; paintRecent(); }).catch(() => {}); }
      const c = JSON.stringify(view.status.certificates);
      if (c !== lastCerts) { lastCerts = c; api('GET', '/api/certificates').then((r) => { data.certs = r.items; paintCerts(); }).catch(() => {}); }
      if (view.status.ddnsTrouble !== lastTrouble) { lastTrouble = view.status.ddnsTrouble; refreshDdns(); }
    }
    if (keys.includes('requests')) paintReq();
    if (keys.includes('protection')) paintProt(snapshot);
  });
  // DDNS runs on its own clock and the stream does not carry it: asked once a minute while the page is visible, and the times left in the list are kept right
  async function refreshDdns() { try { data.ddns = (await api('GET', '/api/ddns-jobs')).items; paintDdns(); } catch { /* the next time */ } }
  const timer = setInterval(() => {
    if (document.hidden) return;
    for (const el of protList.querySelectorAll('[data-until]')) setText(el, timeLeft(el.dataset.until));
    refreshDdns();
  }, 60000);
  onPageEnd(() => clearInterval(timer));

  const body = h('div', { class: 'page wide stack l ov' }, head, h('div', { class: 'ov-tiles' }, reqTile, protTile, certTile, ddnsTile), recent);
  return { title: '', body };
}
