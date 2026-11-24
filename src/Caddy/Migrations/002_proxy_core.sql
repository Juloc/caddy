-- Milestone 1: who can answer a DNS challenge, the domains with their certificate plan, and the routes (ARCHITECTURE.md, section 1).
-- Everything here belongs to the installation, not to one person (DATA-03): who may change what is decided at the endpoint (SEC-03).
create table dns_providers (
  id              uuid primary key,
  kind            text not null check (kind in ('netcup')),
  label           text not null unique,
  customer_number text not null,
  endpoint        text not null default '',           -- empty = the module's default; set in development to a fake provider
  secret_box      bytea not null,                      -- SecretBox: {"api_key": "...", "api_password": "..."}, never returned by an endpoint
  created_at      timestamptz not null default now()
);

create table domains (
  id              uuid primary key,
  name            text not null unique check (name = lower(name)),
  cert_plan       text not null check (cert_plan in ('wildcard', 'single')),
  cover_apex      boolean not null default true,       -- a wildcard plan also covers the bare domain
  challenge       text not null default 'http' check (challenge in ('http', 'dns')),
  dns_provider_id uuid references dns_providers (id) on delete restrict,
  enabled         boolean not null default true,
  created_at      timestamptz not null default now(),
  check (cert_plan <> 'wildcard' or (challenge = 'dns' and dns_provider_id is not null)),
  check (challenge <> 'dns' or dns_provider_id is not null)
);

create table routes (
  id              uuid primary key,
  domain_id       uuid not null references domains (id) on delete restrict,
  label           text not null default '',            -- '' = the domain itself; 'app', '*', '*.os' (a wildcard is a whole leading label only)
  path_prefix     text not null default '/',
  kind            text not null check (kind in ('proxy', 'redirect', 'answer', 'custom')),
  position        integer not null default 0,
  enabled         boolean not null default true,
  cert_source     text not null default 'inherit' check (cert_source in ('inherit', 'wildcard', 'own')),
  upstream_host   text,
  upstream_port   integer check (upstream_port between 1 and 65535),
  upstream_tls    boolean not null default false,
  upstream_tls_skip_verify boolean not null default false,
  preserve_host   boolean not null default false,
  redirect_target text,
  redirect_permanent boolean not null default false,
  custom_text     text check (length(custom_text) <= 16384),
  custom_adapted  jsonb,                               -- the routes Caddy's adapter made of the text at the last successful check
  answer_status   integer check (answer_status between 100 and 599),
  answer_body     text,
  access_group_id uuid,                                -- milestone 2 adds the reference
  made_by         text,                                -- milestone 7
  note            text not null default '',
  created_at      timestamptz not null default now(),
  updated_at      timestamptz not null default now(),
  check (kind <> 'proxy' or (upstream_host is not null and upstream_port is not null)),
  check (kind <> 'redirect' or redirect_target is not null),
  check (kind <> 'answer' or answer_status is not null),
  check (kind <> 'custom' or (custom_text is not null and custom_adapted is not null))
);
-- one live route per host and prefix
create unique index routes_target_uq on routes (domain_id, label, path_prefix) where enabled;
