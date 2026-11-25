-- Milestone 5: statistics in three levels (ARCHITECTURE.md, section 6). No owner column: these are instance-wide numbers of the proxy.
-- Texts (hosts, paths, client addresses, methods) are stored once and referenced by number.
create table stat_dict (
  id    serial primary key,
  kind  smallint not null,          -- 1 host, 2 path, 3 client, 4 method
  value text not null,
  unique (kind, value)
);

-- Level 1: single requests, one partition per day (made by the app), kept 7 days or less.
create table stat_request (
  at      timestamptz not null,
  host    int not null,
  status  smallint not null,
  method  smallint not null,
  bytes   bigint not null,
  dur     int not null,
  path    int not null,
  client  int not null,
  uaclass smallint not null,        -- 0 other, 1 browser, 2 crawler, 3 tool
  page    boolean not null
) partition by range (at);
create index stat_request_host_at on stat_request (host, at);

-- Level 2: sums per host and hour, kept 90 days. l0..l11: the latency histogram (upper bounds in ms: 5 10 25 50 100 250 500 1000 2500 5000 10000 more).
create table stat_hourly (
  hour timestamptz not null, host int not null,
  requests int not null, page_views int not null, bytes bigint not null,
  s2 int not null, s3 int not null, s4 int not null, s5 int not null,
  l0 int not null default 0, l1 int not null default 0, l2 int not null default 0, l3 int not null default 0, l4 int not null default 0, l5 int not null default 0,
  l6 int not null default 0, l7 int not null default 0, l8 int not null default 0, l9 int not null default 0, l10 int not null default 0, l11 int not null default 0,
  primary key (hour, host)
);

-- Level 3: sums per day and host, forever. The top lists of a day: kind 1 busiest paths, 2 slowest requests (path, by time), 3 loudest clients.
create table stat_daily (
  day date not null, host int not null,
  requests int not null, page_views int not null, bytes bigint not null,
  s2 int not null, s3 int not null, s4 int not null, s5 int not null,
  l0 int not null default 0, l1 int not null default 0, l2 int not null default 0, l3 int not null default 0, l4 int not null default 0, l5 int not null default 0,
  l6 int not null default 0, l7 int not null default 0, l8 int not null default 0, l9 int not null default 0, l10 int not null default 0, l11 int not null default 0,
  primary key (day, host)
);
create table stat_daily_top (
  day date not null, kind smallint not null, rank smallint not null,
  key int not null, requests int not null, bytes bigint not null, millis int not null,
  primary key (day, kind, rank)
);

create table stat_meta (key text primary key, value text not null);   -- small facts of the maintenance (last fold, early condensing, lines skipped)
