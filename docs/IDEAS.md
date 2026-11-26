# Ideas

New ideas land here, not in code. One line each, with the date. The owner decides what moves into [SCOPE.md](SCOPE.md).

- 2026-11-24: `pages`, an app of its own for mini-sites: a site is a name plus a folder of files (upload, edit, preview), served by `pages` itself; creating a site asks `caddy` for the host name and gets route and certificate without a further step; opened through the hub with the one sign-in, files also reachable in the hub's Files app. Its own scope page before any code.
- 2026-11-24: DNS provider secrets on a tmpfs volume that the app rewrites at its start (stronger than a named volume; cost: if Caddy restarts while the app is down, renewal waits for the app).
- 2026-11-24: a small beacon script for real page views and client-side navigation (statistics 1.0 uses only what Caddy's log has).

## Wishes for the base (the owner, 2026-11-26; `base/` is not edited here, CODE-07)

Not an app change: these go into the base repository and come back with `scripts/sync-base.sh`.

1. **Bottom bar as a floating pill.** `shell-tabs` is a full-width glass strip. The owner wants the big floating pill of JulOS (rounded, detached from the edge, the place you are in as a filled pill inside it).
2. **Main actions at the bottom edge.** The primary action of a page (new, save) as floating buttons at the lower edge, like the admin tables of Jularr, not in the page head. Needs a kit part (a floating action button or a bottom action bar) and its entry in the catalogue (KIT-02).
3. **A bright, fresh accent.** With `--accent-hue: 112` the kit tokens give a dark olive (accent lightness 0.483 in light mode). The owner wants a light, almost neon green. The tokens fix lightness and chroma per role for contrast; they need a lighter accent step (for example lightness near 0.88, chroma near 0.2, with dark text on it, as tried in a preview on 2026-11-26) that keeps the contrast rules.

Until then the app keeps hue 112 and uses the kit as it is. The period and host pill of the statistics page (`.stats-pill` in `app.css`) is the app's own stand-in for the floating bar; it can go once the base has the parts.
