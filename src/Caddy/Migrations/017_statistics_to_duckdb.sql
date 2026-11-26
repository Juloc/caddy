-- The statistics live in a DuckDB file now (ARCHITECTURE.md, section 6). The app moves the old rows into it before this script runs (StatsMover, in Program.cs), then these tables go.
-- The guard's events (security_events) stay here: the protection logic reads and joins them.
drop table if exists stat_request;
drop table if exists stat_hourly;
drop table if exists stat_daily_top;
drop table if exists stat_daily;
drop table if exists stat_dict;
drop table if exists stat_meta;
delete from log_checkpoints where source = 'access';
