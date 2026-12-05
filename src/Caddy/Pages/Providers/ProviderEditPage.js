/* "Edit provider" is a page, not a dialog: Escape leaves it the way the back button does (unless a list of a field is open). Without script the back button and "Cancel" are links. */
const back = document.querySelector('.page-back a');
if (back) document.addEventListener('keydown', (e) => {
  if (e.key !== 'Escape' || e.defaultPrevented || e.isComposing) return;
  if (document.querySelector('[aria-expanded="true"]')) return;
  location.href = back.href;
});
