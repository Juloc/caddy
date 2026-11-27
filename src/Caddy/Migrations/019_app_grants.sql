-- Milestone 7: routes asked for by an app of the family (ARCHITECTURE.md, section 11, "As built").
-- One grant per app (what the owner allowed, with its one key), the routes an app made point to it, and every call of the door is written down.

create table app_grants (
  id                 uuid primary key,
  name               text not null unique check (name ~ '^[a-z0-9][a-z0-9-]{0,39}$'),   -- the app's id, e.g. 'pages'
  label              text not null,                                                      -- shown name
  upstream_host      text not null,
  upstream_port      integer not null check (upstream_port between 1 and 65535),
  upstream_tls       boolean not null default false,
  mode               text not null check (mode in ('public', 'protected')),              -- one of the two, never "either"
  patterns           text[] not null default '{}',                                       -- an exact label or one with a single '*', never a dot
  any_name           boolean not null default false,                                     -- the bare '*', ticked knowingly
  max_routes         integer not null default 20 check (max_routes between 1 and 1000),
  new_names_per_day  integer not null default 20 check (new_names_per_day between 1 and 1000),
  enabled            boolean not null default true,
  key_id             text not null unique,                                               -- the visible part of the key: cdy_<key_id>_<secret>
  key_hash           bytea not null,                                                     -- SHA-256 of the whole key, never the key
  prev_key_hash      bytea,                                                              -- a rotated key still works for ten minutes
  prev_key_until     timestamptz,
  created_at         timestamptz not null default now(),
  updated_at         timestamptz not null default now(),
  last_call_at       timestamptz
);

create table app_grant_domains (
  grant_id   uuid not null references app_grants (id) on delete cascade,
  domain_id  uuid not null references domains (id) on delete restrict,   -- a domain a grant uses cannot be deleted until the grant lets go of it
  primary key (grant_id, domain_id)
);

-- null = made by hand. The column exists since 002 as an unused text; nothing ever wrote it.
alter table routes alter column made_by type uuid using null;
alter table routes add constraint routes_made_by_fk foreign key (made_by) references app_grants (id) on delete restrict;
-- the app asked to delete the route and the removal is not live yet: the row goes with the app's apply ("removing")
alter table routes add column removal_asked boolean not null default false;
create index routes_made_by_idx on routes (made_by) where made_by is not null;

-- a host an app asked for that is not (or no longer) a route of it: the owner deleted its route ('removed_by_owner') or the ask was refused or failed.
-- GET of that host answers "refused" with the reason until the app asks again (a new PUT clears the row).
create table app_removed (
  grant_id  uuid not null references app_grants (id) on delete cascade,
  host      text not null,
  reason    text not null default 'removed_by_owner',
  at        timestamptz not null default now(),
  primary key (grant_id, host)
);

-- every call of the door, also the refused ones and the ones with a wrong key; kept 90 days
create table app_audit (
  id        bigserial primary key,
  at        timestamptz not null,
  grant_id  uuid references app_grants (id) on delete set null,
  key_id    text not null default '',
  address   text not null default '',
  call      text not null,
  host      text,
  result    text not null
);
create index app_audit_grant_idx on app_audit (grant_id, at desc);
create index app_audit_at_idx on app_audit (at);

-- an apply caused by an app has its own kind; every new revision keeps the settings it was built with (null for the old ones)
alter table revisions drop constraint revisions_kind_check;
alter table revisions add constraint revisions_kind_check check (kind in ('apply', 'back_to', 'adopt', 'app'));
alter table revisions add column settings jsonb;
