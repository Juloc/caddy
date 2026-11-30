# Ideas

New ideas land here, not in code. One line each, with the date. The owner decides what moves into [SCOPE.md](SCOPE.md).

- 2026-11-24: `pages`, an app of its own for mini-sites: a site is a name plus a folder of files (upload, edit, preview), served by `pages` itself; creating a site asks `caddy` for the host name and gets route and certificate without a further step; opened through the hub with the one sign-in, files also reachable in the hub's Files app. Its own scope page before any code.
- 2026-11-24: DNS provider secrets on a tmpfs volume that the app rewrites at its start (stronger than a named volume; cost: if Caddy restarts while the app is down, renewal waits for the app).
- 2026-11-24: a small beacon script for real page views and client-side navigation (statistics 1.0 uses only what Caddy's log has).

- 2026-11-29 (the owner, live on 0.3.0): **bug to check** — Schutz, blocking an address: the dialog comes, but afterwards the address does not show as blocked in the list.
- 2026-11-29 (the owner): ~~Schutz gets a choice of the time span like Statistik~~ (built 2026-11-30); afterwards a general look at feedback, changes, flags and protection in the statistics.
- 2026-11-29 (the owner, demo): an icon is too small, looks broken and is hard to make out (which one: to be asked).

## Wishes for the base (the owner, 2026-11-26)

Done in base 0.4.0 and in use here: the floating bottom pill, the main actions at the lower edge, and the bright accent (cyan, `--accent-color: #00e5ff`).
- 2026-11-28: a Caddy module (or a larger step in the guard) that matches a client against ranges with a prefix tree: the built-in `client_ip` compares with every range in turn, which is why a country selection is bounded at 100,000 networks (section 12). With it "only Europe" (300,000 networks) would cost microseconds. The guard module and netcp stay unchanged until the owner decides otherwise.
- 2026-11-28: for the allow mode, close small gaps between ranges of the allowed countries (they hold addresses without a country) to cut the networks to a third; a rule of how large a gap may be closed has to be chosen and its false allows measured.
- 2026-11-28: count what the list and country routes refuse (today they are 403s in the access log, so statistics count them, but the page does not show them apart).
