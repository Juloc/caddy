-- A route reachable from every country (docs/ARCHITECTURE.md, section 12): the country rule does not apply to the route's host (so a search engine can read it); the block list and everything else still apply.
-- The rule that a home-only route cannot be marked is the app's, not the database's.
alter table routes add column world boolean not null default false;
