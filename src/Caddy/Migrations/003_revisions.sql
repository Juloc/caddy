-- What was applied, or tried (ARCHITECTURE.md, section 2). History survives the deletion of a person: the name is kept next to the id.
create table revisions (
  id              uuid primary key,                    -- version 7: sorts by time
  created_at      timestamptz not null default now(),
  actor_id        uuid references users (id) on delete set null,
  actor_name      text not null,
  reason          text not null default '',
  kind            text not null check (kind in ('apply', 'back_to', 'adopt')),
  restored_from   uuid references revisions (id),
  data            jsonb not null,                      -- the wanted state at that moment (no secrets)
  config          jsonb,                               -- the exact JSON sent to Caddy (null after the 100 newest)
  digest          text not null,                       -- SHA-256 of the canonical config
  state           text not null check (state in ('applying', 'applied', 'rejected', 'rolled_back', 'failed', 'unknown')),
  error_code      text,
  error_detail    text,
  applied_at      timestamptz
);

create table revision_steps (
  revision_id     uuid not null references revisions (id) on delete cascade,
  seq             integer not null,
  name            text not null,
  state           text not null check (state in ('ok', 'failed', 'skipped')),
  detail          jsonb not null default '{}',
  at              timestamptz not null default now(),
  primary key (revision_id, seq)
);

-- exactly one row: which revision is live
create table proxy_state (
  id               integer primary key check (id = 1),
  live_revision_id uuid references revisions (id),
  live_digest      text,
  checked_at       timestamptz
);
insert into proxy_state (id) values (1);
