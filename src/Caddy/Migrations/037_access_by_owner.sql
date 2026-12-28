-- A route an app made: the administrator chose its access ("routes.protected") himself (docs/ARCHITECTURE.md, section 11). From then on a PUT of the app keeps his choice. NULL = not chosen: the app's word counts.
-- Nullable without a default, so a route kept in the bin from before comes back as not chosen.
alter table routes add column access_by_owner boolean;
