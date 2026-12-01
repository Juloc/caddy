-- 1.0: what the proxy refused, and by which rule (ARCHITECTURE.md, sections 6 and 12). The guard's own refusals (rate, block) are rows of security_events; the block lists and the
-- country rules answer inside the proxy and leave only a marker in the access log, so the reader of the log counts them here: per UTC hour, per rule and per list or country.
-- Kept 90 days like security_events (the daily clean-up of BlockService); no address is stored, only counts.
create table refused_counts (
  hour     timestamptz not null,                                 -- the start of the UTC hour
  rule     text not null check (rule in ('list', 'country')),
  key      text not null,                                        -- list: the list id (drop, firehol); country: the ISO code, or '??' when the data knows none
  requests integer not null check (requests > 0),
  primary key (hour, rule, key)
);
