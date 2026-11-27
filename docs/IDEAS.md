# Ideas

New ideas land here, not in code. One line each, with the date. The owner decides what moves into [SCOPE.md](SCOPE.md).

- 2026-11-24: `pages`, an app of its own for mini-sites: a site is a name plus a folder of files (upload, edit, preview), served by `pages` itself; creating a site asks `caddy` for the host name and gets route and certificate without a further step; opened through the hub with the one sign-in, files also reachable in the hub's Files app. Its own scope page before any code.
- 2026-11-24: DNS provider secrets on a tmpfs volume that the app rewrites at its start (stronger than a named volume; cost: if Caddy restarts while the app is down, renewal waits for the app).
- 2026-11-24: a small beacon script for real page views and client-side navigation (statistics 1.0 uses only what Caddy's log has).

## Wishes for the base (the owner, 2026-11-26)

Done in base 0.4.0 and in use here: the floating bottom pill, the main actions at the lower edge, and the bright accent (cyan, `--accent-color: #00e5ff`).
