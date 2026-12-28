-- What the administrator chose for the access of an app's route (docs/ARCHITECTURE.md, section 11). The choice belongs to the address (host and path), not to the route's row: it stays when an app deletes its route and
-- enters it again, or another app takes the same host. It goes when the administrator deletes the route himself. No row = not chosen, the app's word counts.
create table app_access_choices (
  host        text not null,                        -- full name, lower case
  path_prefix text not null default '/',
  protected   boolean not null,                     -- true = with the sign-in
  primary key (host, path_prefix)
);
