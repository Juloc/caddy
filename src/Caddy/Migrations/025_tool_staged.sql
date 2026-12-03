-- The route tools of the chief's AI (docs/ROUTE-TOOLS.md): which routes a tool staged (so "discard" never drops a change the owner made in the page), and when a key of the tool door last started an apply.
create table tool_staged (
  route_id text primary key,                          -- the id of a route that a tool created, changed, switched or deleted since the last apply
  at       timestamptz not null default now()
);
create table tool_apply_stamp (
  key_id   text primary key,                          -- the id of the token that asked
  at       timestamptz not null
);
