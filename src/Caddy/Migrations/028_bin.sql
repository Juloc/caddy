-- The bin of Caddy (30 days, "Rückgängig" in the message after a delete). STOPGAP (C-14, CODE-07): base's Bin (decision 484) moves a row of a person in its own table with
-- deleted_at and user_id; Caddy's routes and app grants are shared data with unique keys and foreign keys that every read would have to skip, so a deleted row is kept here
-- as a snapshot (the whole row as json) and put back by its batch. Base is told; when its Bin can keep a shared table's rows, Caddy switches and drops this table.
create table bin_items (
  id          uuid primary key default gen_random_uuid(),
  batch       uuid not null,                      -- what was deleted together (one delete, or the chosen rows of a list): one "Rückgängig" takes the batch back
  kind        text not null check (kind in ('route', 'app_grant')),
  payload     jsonb not null,                     -- the row
  extra       jsonb,                              -- what belonged to it (an app's domains)
  deleted_at  timestamptz not null default now()
);
create index bin_items_batch on bin_items (batch);
create index bin_items_at on bin_items (deleted_at);
