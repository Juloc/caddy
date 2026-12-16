-- First setup from JulOS (docs/ARCHITECTURE.md, section 16): a grant of kind 'setup' may call the setup door once, while the instance has no domain; after it the grant is an installer on that domain.
-- Like an installer it has no upstream of its own and the mode 'any'.
alter table app_grants drop constraint app_grants_kind_check;
alter table app_grants add constraint app_grants_kind_check check (kind in ('app', 'installer', 'setup'));
alter table app_grants drop constraint app_grants_upstream_check;
alter table app_grants add constraint app_grants_upstream_check check (kind <> 'app' or (upstream_host is not null and upstream_port is not null));
alter table app_grants drop constraint app_grants_mode_check;
alter table app_grants add constraint app_grants_mode_check check (mode in ('public', 'protected') or (kind in ('installer', 'setup') and mode = 'any'));

-- What the setup door was asked, one row per grant that did it (the primary key is the "once"): the domain, the mode, the names in the order they were sent, and how the apply ended.
create table app_setup (
  grant_id    uuid primary key references app_grants (id) on delete cascade,
  domain      text not null,
  domain_id   uuid references domains (id) on delete set null,
  mode        text not null check (mode in ('wildcard', 'names')),
  names       text[] not null,
  state       text not null default 'running' check (state in ('running', 'done', 'failed')),
  error_code  text,
  error_text  text,
  started_at  timestamptz not null default now()
);
