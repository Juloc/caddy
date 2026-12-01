-- 1.0: the DNS changes that wait for "preview and apply". 0.x kept them in the browser (a map per domain); a page of 1.0 holds nothing, so they live here, per person and domain (DATA-03).
-- A change that waits is one row: what it is about (the provider's id of the record, null for a new one), its kind and the operations it will send. Nothing is sent from here: the preview reads the live zone and the apply checks its digest.
-- A row lives 24 hours (the same time an applied change can be undone): reads ignore older rows and every change of the list removes them.
create table dns_staged (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  domain_id   uuid not null references domains (id) on delete cascade,
  record_id   text,
  kind        text not null check (kind in ('create', 'update', 'delete')),
  ops         jsonb not null,
  created_at  timestamptz not null default now()
);
create index dns_staged_person_idx on dns_staged (user_id, domain_id, created_at);
create index dns_staged_age_idx on dns_staged (created_at);

-- A change whose result was not confirmed is shown on the record until somebody looks at it; "forget" (a localStorage list of the browser in 0.x) is a flag of the installation now.
alter table dns_changes add column dismissed boolean not null default false;
