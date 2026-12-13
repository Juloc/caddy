# Review 13 Dec 2026: routes and the bin, statistics, live views (Fable, read-only)

Area: Logic/Routes, Service/Routes, Workers/Routes, Logic/Statistics, Logic/Live, Workers/Statistics. Findings before verification (paths under src/Caddy/):

1. High: AccessLogReader.cs:79-103: a failing statistics write (disk full, damaged DuckDB file, any non-OOM DuckDBException) or a non-JsonException in AccessLine.TryParse aborts the cycle before protection.Count, refusals, Activity and the live ring; the same batch is retried every 1-10 s forever, so protection counting and the live log stop.
2. Medium: StatsStore.cs:244-249,297: host cardinality is not bounded (any depth under an owned domain counts as its own host; daily rows kept forever; the ceiling trims only level 1; TodayCounters.Load has no MaxHosts cap).
3. Medium: AccessLogReader.cs:84-90 with LogTail.cs:~57: after halving to MinBatch 32 KiB, a 32-64 KiB line stalls the reader for good.
4. Medium: RouteToolServices.cs:227-238: RollbackToLastGood skips the 30 s gap and the 20-change cap of ApplyStaged and does not stamp; DataAsync(before) read twice.
5. Medium-low: StatsQuery.cs:98: for 30d/90d/365d/all with a host chosen, the clients list is not filtered by host.
6. Medium-low: StatsStore.cs:396-419: EnforceCeilingAsync deletes level-1 days before their daily top lists are made.
7. Low-medium: RouteServices.cs:153,177: ReadRouteFacts returns full live lines (client addresses, own requests) under proxy.read, while other readers need stats.read in the admin area.
8. Low-medium: RouteServices.cs:365-376: restore by jsonb_populate_record breaks after a migration adds a NOT NULL column (500); old bin rows are purged only by the next delete.
9. Low: RouteServices.cs:123: an unsigned cursor with a non-number gives a 500 (int.Parse on client text).
10. Low: dead code (TargetProbe.cs:15-17 constants; access_group_id always null; AccessLogReader summary says 8 MiB, MaxBatch is 2 MiB).

Below the cut: RevisionFeed.cs:72-83 can show a revision twice, `_told` without a lock; StatsStore.ReadAsync ignores cancellation and has no concurrency limit.

Checked and sound: SQL and DuckDB values as parameters, paths without query strings, live topics and own-request filtering.

Verification: see 2026-12-13-FIXES.md.
