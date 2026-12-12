/* Stopgap for base: rows that swipe sideways (tabs, chips, the span chooser) show a soft edge where there is more (the classes more-left and more-right of the base's .swipe) and open with the chosen tab fully in view, with its neighbour showing. */
const rows = document.querySelectorAll('.swipe, .tabbar, .capsule');
for (const row of rows) {
  const mark = () => {
    const max = row.scrollWidth - row.clientWidth;
    row.classList.toggle('more-left', row.scrollLeft > 2);
    row.classList.toggle('more-right', max > 2 && row.scrollLeft < max - 2);
  };
  const current = row.querySelector('[aria-current], [aria-selected="true"], .on');
  if (current && row.scrollWidth > row.clientWidth) {
    // the chosen one in the middle where the row allows it, so its neighbours show on both sides
    row.scrollLeft = current.offsetLeft - (row.clientWidth - current.offsetWidth) / 2;
  }
  mark();
  row.addEventListener('scroll', mark, { passive: true });
  addEventListener('resize', mark);
}
