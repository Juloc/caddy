-- Milestone 4: protection (ARCHITECTURE.md, section 10). Addresses are personal data: blocks and events are kept 90 days after they end, then deleted.
create table blocks (
  id            uuid primary key,
  address       inet not null,
  reason        text not null,
  source        text not null check (source in ('manual', 'auto', 'import')),
  rule          text,                                   -- source auto: the rule that made it (rate, errors, scanner, agent)
  rule_numbers  integer[] not null default '{}',        -- what the rule saw, for the sentence on the page
  created_at    timestamptz not null default now(),
  expires_at    timestamptz not null,                   -- never null: a block always ends
  released_at   timestamptz,
  actor_id      uuid references users (id) on delete set null,
  actor_name    text
);
create index blocks_active_idx on blocks (address) where released_at is null;
create index blocks_created_idx on blocks (created_at desc);

-- "never block this address again": the app writes no block for it and its rating skips it (the limiter is not affected)
create table block_trusted (
  address    inet primary key,
  note       text not null default '',
  created_at timestamptz not null default now()
);

-- what the guard module logged (limited requests, blocked requests), read from its event file
create table security_events (
  id       bigserial primary key,
  at       timestamptz not null,
  kind     text not null,
  address  inet,
  host     text,
  endpoint text,
  reason   text
);
create index security_events_at_idx on security_events (at desc);

-- where the readers of log files stopped: the hash of the file's first bytes says whether it is still the same file
create table log_checkpoints (
  source      text primary key,
  head_hash   bytea not null,
  head_len    integer not null,
  byte_offset bigint not null,
  updated_at  timestamptz not null default now()
);
