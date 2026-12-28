/* The table of countries: search, continent and "only chosen" hide rows. It changes nothing that is saved; without script every row is shown. */
const bar = document.querySelector('[data-countries]');
if (bar) {
  const table = bar.closest('b-table') ?? document;
  const q = bar.querySelector('[data-q]');
  const c = bar.querySelector('[data-c]');
  const only = bar.querySelector('[data-only]');
  const none = bar.querySelector('.pr-none');
  const rows = [...table.querySelectorAll('tr.t-row')].map(tr => ({ tr, name: tr.querySelector('[data-name]'), box: tr.querySelector('input[type=checkbox][name]') }));
  const apply = () => {
    const word = q.value.trim().toLowerCase();
    let shown = 0;
    for (const r of rows) {
      const hide = !!((word && !r.name.dataset.name.includes(word)) || (c.value && r.name.dataset.cont !== c.value) || (only.checked && !r.box.checked));
      r.tr.classList.toggle('pr-hide', hide);
      if (!hide) shown++;
    }
    none.hidden = shown > 0;
  };
  bar.hidden = false;
  q.addEventListener('input', apply);
  q.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
  c.addEventListener('change', apply);
  only.addEventListener('change', apply);
  apply();
}
