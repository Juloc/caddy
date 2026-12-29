-- Who made a change that waits for an apply (the apply window names them: a person, or an AI tool). One row per route and author; emptied when an apply runs (rows noted while it ran stay).
create table pending_by (
  route_id uuid not null,                       -- a route that was created, changed, switched or deleted since the last apply
  actor    text not null,                       -- the person's name, or the name of the tool's key
  tool     boolean not null,                    -- it came through the tool door, not through a page
  at       timestamptz not null default now(),
  primary key (route_id, actor, tool)
);
-- what waits during the update has an author too: the routes a tool staged
insert into pending_by (route_id, actor, tool, at) select route_id::uuid, 'AI', true, at from tool_staged;
