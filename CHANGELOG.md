# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## 0.1.0

- Made from base 0.2.1 with `new-app.sh`.

## Unreleased

- Statistics live in a DuckDB file (`stats.duckdb` in the data folder) instead of PostgreSQL; the old rows are moved at the first start (migration 017 drops the old tables).
- Live streams that send only changes: `/api/live/overview`, `/api/live/protection`, `/api/live/stats`.

