/* Stopgap for base (its LiveFeed rows carry only written text): the stream's rows hold the moment as ISO 8601 in UTC in .feed-time; this writes it as hours, minutes and seconds in the person's zone (data-zone of the aside), the way the first rows of the page and the proxy log are. */
const aside = document.querySelector('.st-aside[data-zone]');
if (aside) {
  const zone = aside.dataset.zone;
  let format;
  try { format = new Intl.DateTimeFormat(document.documentElement.lang || undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23', timeZone: zone }); }
  catch { format = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }); }
  const iso = /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/;
  const fix = (el) => { const t = el.textContent.trim(); if (iso.test(t)) el.textContent = format.format(new Date(t)); };
  const scan = (root) => { if (root.nodeType !== 1) return; if (root.matches('.feed-time')) fix(root); root.querySelectorAll('.feed-time').forEach(fix); };
  new MutationObserver((list) => { for (const m of list) m.addedNodes.forEach(scan); }).observe(aside, { childList: true, subtree: true });
  scan(aside);
}
