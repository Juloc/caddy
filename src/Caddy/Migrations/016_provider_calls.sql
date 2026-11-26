-- The last calls to each DNS provider account (at most 200 per account, the oldest are dropped when a new one is written). No secret, session id or record value is ever stored here.
create table dns_provider_calls (
  id          bigint generated always as identity primary key,
  provider_id uuid not null references dns_providers (id) on delete cascade,
  at          timestamptz not null default now(),
  what        text not null,
  domain_name text,
  ok          boolean not null,
  error_code  text,
  duration_ms int not null
);
create index dns_provider_calls_by_provider on dns_provider_calls (provider_id, id desc);
