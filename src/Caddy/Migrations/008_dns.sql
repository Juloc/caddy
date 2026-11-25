-- Milestone 3: DNS records and DDNS (ARCHITECTURE.md, section 9). The records themselves are never stored: they are read live from the provider.

-- every change set that was sent (or refused), without any secret; "undo" builds the reverse of the stored operations
create table dns_changes (
  id           uuid primary key,
  at           timestamptz not null default now(),
  actor_id     uuid references users (id) on delete set null,
  actor_name   text not null,
  provider_id  uuid references dns_providers (id) on delete set null,
  domain_id    uuid references domains (id) on delete set null,
  domain_name  text not null,
  kind         text not null check (kind in ('change', 'undo', 'ddns', 'test')),
  ops          jsonb not null,
  before_digest text,
  result       text not null check (result in ('applied', 'partial', 'failed', 'refused')),
  error_code   text,
  undone_by    uuid references dns_changes (id)
);
create index dns_changes_domain_idx on dns_changes (domain_id, id desc);

-- a job keeps one name (A or AAAA) on the current public address
create table ddns_jobs (
  id                  uuid primary key,
  domain_id           uuid not null references domains (id) on delete cascade,
  provider_id         uuid not null references dns_providers (id) on delete restrict,
  name                text not null,                                     -- "@" or the part before the domain
  record_type         text not null check (record_type in ('A', 'AAAA')),
  interval_seconds    integer not null default 300 check (interval_seconds >= 60),
  enabled             boolean not null default true,
  keep_on_my_address  boolean not null default false,                    -- may overwrite a value that was changed elsewhere
  state               text not null default 'new' check (state in ('new', 'ok', 'uncertain', 'flapping', 'stopped', 'changed_elsewhere', 'error')),
  state_detail        text,
  last_value          text,                                              -- what the job last set (or found right) at the provider
  last_seen_value     text,                                              -- a new address seen once: "seen twice" waits for the second sight
  last_seen_at        timestamptz,
  change_times        timestamptz[] not null default '{}',               -- the writes of the last hour
  consecutive_errors  integer not null default 0,
  last_run_at         timestamptz,
  last_verify_at      timestamptz,
  next_run_at         timestamptz not null default now(),
  created_at          timestamptz not null default now(),
  unique (domain_id, name, record_type)
);
