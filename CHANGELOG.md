# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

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

