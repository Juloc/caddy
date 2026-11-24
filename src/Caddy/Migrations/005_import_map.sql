-- The import from the old app is idempotent: which old row became which new row (ARCHITECTURE.md, section 7).
create table import_map (
  old_table  text not null,
  old_id     uuid not null,
  new_id     uuid not null,
  imported_at timestamptz not null default now(),
  primary key (old_table, old_id)
);
