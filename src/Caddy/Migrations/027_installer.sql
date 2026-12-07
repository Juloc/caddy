-- Addresses for installed apps (docs/ARCHITECTURE.md, section 13): an installer grant (the Docker app) may ask for a proposal and make routes to any service, and a route can be
-- reachable from the home network only.

-- an installer has no fixed upstream (it sends one with every route) and takes both kinds of route (mode 'any'); an app grant is as it was
alter table app_grants add column kind text not null default 'app' check (kind in ('app', 'installer'));
alter table app_grants alter column upstream_host drop not null;
alter table app_grants alter column upstream_port drop not null;
alter table app_grants add constraint app_grants_upstream_check check (kind = 'installer' or (upstream_host is not null and upstream_port is not null));
alter table app_grants drop constraint app_grants_mode_check;
alter table app_grants add constraint app_grants_mode_check check (mode in ('public', 'protected') or (kind = 'installer' and mode = 'any'));

-- the route answers 403 to a client outside the home network (private ranges plus the owner's own addresses)
alter table routes add column home_only boolean not null default false;
