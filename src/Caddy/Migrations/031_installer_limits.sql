-- An installer grant (the Docker app) holds one route per store app (about 15 today, more later) and moves an address without the move counting as a new name
-- (docs/ARCHITECTURE.md, section 13). The grants made before this had the low numbers 5 routes and 5 new names a day (no code default: the owner typed them); the new defaults of an
-- installer are 100 routes, 30 new names and, at least, 60 changes a day. Only a grant that still has exactly the old pair is raised; any other value is the owner's choice and stays.
-- An app grant (kind 'app') is never touched.
update app_grants
set max_routes = 100, new_names_per_day = 30, changes_per_day = greatest(changes_per_day, 60), updated_at = now()
where kind = 'installer' and max_routes = 5 and new_names_per_day = 5;
