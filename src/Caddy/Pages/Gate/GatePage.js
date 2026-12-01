/* The gate page leads to another address (the protected host, with its ticket). Without script the button does it; with script the browser goes at once, and the page does not stay in the history. */
const go = document.querySelector('[data-gate-go]');
if (go) location.replace(go.href);
