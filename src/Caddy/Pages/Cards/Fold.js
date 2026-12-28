/* Which folding cards are open (Cards/FoldItem.cs) is kept in a cookie per page, so the server writes them open again and nothing moves after the page is drawn. Without script the first card is open. */
document.addEventListener('toggle', (event) => {
  const set = event.target.dataset?.foldSet;
  if (!set) return;
  const open = [...document.querySelectorAll(`details[data-fold-set="${set}"][open]`)].map((d) => d.dataset.fold);
  document.cookie = `${set}=${open.slice(0, 40).join('.') || '-'}; Path=/; Max-Age=31536000; SameSite=Lax`;
}, true);
