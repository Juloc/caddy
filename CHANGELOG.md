# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Protection: block lists (Spamhaus DROP, FireHOL Level 1; fetched daily and put into use by themselves from the live state) and country rules (DB-IP data; block or allow only chosen countries and continents; at most 100,000 networks), with flags next to addresses. Page: Schutz, tab "Listen & Länder".

## 0.2.0 (2026-11-27)

- Milestone 7: apps of the family ask for their own routes. The owner connects an app on the new page "Apps" (domains, names, public or protected, limits, a key shown once); the app calls `/api/apps/v1` on the internal network; its routes are applied from the live state only, never with the owner's unapplied work, and show as "von <app>" in Routen. Independent security review, its 17 findings fixed.
- Domains: "Weitere Wildcards" (*.X.<domain>) on a wildcard domain, routes like `preview.pages` covered by them.
- DDNS can keep a wildcard record (`*`) on the address; a domain inside another domain's zone says so instead of failing.

## 0.1.3 (2026-11-27)

- Proxy routes keep open WebSockets and streams for up to an hour after an apply (`stream_close_delay`); before, every apply cut all terminals and remote desktops going through the proxy.

## 0.1.2 (2026-11-27)

- Overview: no stray "null" when the head has no button.
- Import: the notes on protected routes and access groups say what happens now (protected routes arrive with "Needs sign-in", switched off).

## 0.1.1 (2026-11-27)

- Netcup: the DNS challenge waits 10 minutes for the TXT record and checks for up to 15 (Caddy's default 2 minutes failed every certificate order on the real installation).

## 0.1.0 (2026-11-27)

- Made from base 0.2.1 with `new-app.sh`.
- Statistics live in a DuckDB file (`stats.duckdb` in the data folder) instead of PostgreSQL; the old rows are moved at the first start (migration 017 drops the old tables).
- Live streams that send only changes: `/api/live/overview`, `/api/live/protection`, `/api/live/stats`.

