-- Milestone 8: block lists and country data (ARCHITECTURE.md, section 12).
-- One row per source: the two block lists (their networks, aggregated, are stored here) and the country data (the file itself lives in the data folder; here only what is known about it).
create table shield_lists (
  source        text primary key check (source in ('drop', 'firehol', 'dbip')),
  networks      text not null default '',            -- one CIDR per line, aggregated; empty for dbip
  network_count integer not null default 0,           -- networks of a list, rows of the country file
  skipped       integer not null default 0,           -- lines that were not taken (malformed, too wide, overlapping)
  note          text,                                 -- the source's own credit line
  version       text,                                 -- dbip: the month of the file ("2026-11")
  digest        text,                                 -- of the stored networks: a change of it is a change of the list
  fetched_at    timestamptz,                          -- when the data was last taken (the last good one)
  changed_at    timestamptz,                          -- when it last became different
  attempted_at  timestamptz,
  state         text not null default 'never' check (state in ('never', 'ok', 'error')),
  error         text                                  -- a code with a text (shield.err.*): the last failure; the data above is the last good one
);

-- The ranges of a revision's block lists and country rule, kept once under their digest: the revision's settings carry the digest only.
create table shield_sets (
  digest     text primary key,
  cidrs      text not null,
  created_at timestamptz not null default now()
);

-- the automatic apply of new list data has its own kind
alter table revisions drop constraint revisions_kind_check;
alter table revisions add constraint revisions_kind_check check (kind in ('apply', 'back_to', 'adopt', 'app', 'shield'));
