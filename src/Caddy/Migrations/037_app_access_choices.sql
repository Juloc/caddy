-- What the administrator chose for the access of an app's route (docs/ARCHITECTURE.md, section 11). The choice belongs to the address (domain, name and path), not to the route's row: it stays when an app deletes its route
-- and enters it again, follows a renamed domain and goes with a deleted one. It goes when the administrator deletes the route himself. No row = not chosen, the app's word counts.
create table app_access_choices (
  domain_id   uuid not null references domains(id) on delete cascade,
  label       text not null,
  path_prefix text not null default '/',
  protected   boolean not null,                     -- true = with the sign-in, for whoever takes the address
  grant_id    uuid,                                 -- "Alle" counts only for the app it was chosen for; no key on app_grants: a deleted grant's row can come back from the bin
  primary key (domain_id, label, path_prefix)
);
