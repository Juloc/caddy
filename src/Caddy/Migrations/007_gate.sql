-- Milestone 2: access protection for routes (ARCHITECTURE.md, section 4). A protected route asks the app's gate before anything reaches its upstream.
-- Groups stay in the data model for later; in 1.0 "allowed" means an active administrator.
create table access_groups (
  id         uuid primary key,
  name       text not null unique,
  created_at timestamptz not null default now()
);
create table access_group_members (
  group_id uuid not null references access_groups (id) on delete cascade,
  user_id  uuid not null references users (id) on delete cascade,
  primary key (group_id, user_id)
);

alter table routes add column protected boolean not null default false;
alter table routes add constraint routes_access_group_fk foreign key (access_group_id) references access_groups (id) on delete restrict;

-- the secret of the gate: only the proxy and the app know it. Stored encrypted (SecretBox); the proxy reads it from a file next to the DNS secrets.
create table gate_secret (
  id         integer primary key check (id = 1),
  secret_box bytea not null
);

-- one row per device that passed a protected host. Only the SHA-256 of the cookie is kept. The row goes when the base session goes
-- (sign-out, "sign out everywhere", a blocked or deleted person, the hub's back-channel logout).
create table gate_sessions (
  token_hash      bytea primary key,
  user_id         uuid not null references users (id) on delete cascade,
  base_session_id uuid not null references sessions (id) on delete cascade,
  host            text not null,
  created_at      timestamptz not null default now(),
  expires_at      timestamptz not null,
  last_seen_at    timestamptz not null default now()
);
create index gate_sessions_base_idx on gate_sessions (base_session_id);

-- the hand-off from the app's address to the protected host: 256 bit, once, 60 seconds, bound to the person, the base session, the host and the nonce
create table gate_handoffs (
  token_hash      bytea primary key,
  user_id         uuid not null references users (id) on delete cascade,
  base_session_id uuid not null references sessions (id) on delete cascade,
  host            text not null,
  return_path     text not null,
  nonce_hash      bytea not null,
  expires_at      timestamptz not null,
  used_at         timestamptz
);
