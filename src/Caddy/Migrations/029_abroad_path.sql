-- One path of a route that is reachable from abroad (docs/ARCHITECTURE.md, section 12): for a signed webhook (a deploy hook called by GitHub's runners). Only a POST to exactly this path on the
-- route's host skips the country rule; the block list and everything else still apply. The rules of the value (exact path, no wildcard, no home-only route) are the app's, not the database's.
alter table routes add column abroad_path text;
