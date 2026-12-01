-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1 (one statement: a script with several would not run with a parameter).
-- Made-up data only (SEC-06). Every list of the app should have 10 000 rows here, so a page that asks in a loop or draws everything is red.
-- Pages of the pilot so far: the providers (10 000 accounts, three calls each), the routes (30 domains with 2 010 routes: hosts, paths under hosts that have no route of their own, some switched off, some that wait for an apply) and the history
-- (300 revisions, one of them live), the apps (300 with their domains, routes and calls). The lists of the other pages are added with their pages.
with p as (
  insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box)
  select gen_random_uuid(), 'netcup', 'Provider ' || g, (100000 + g)::text, '', '\x00'::bytea
  from generate_series(1, 10000) g where $1::uuid is not null
  returning id),
calls as (
  insert into dns_provider_calls (provider_id, at, what, domain_name, ok, error_code, duration_ms)
  select p.id, now() - c * interval '1 hour', case c % 3 when 0 then 'records.read' when 1 then 'records.write' else 'login.failed' end,
         'example' || c || '.test', c % 3 <> 2, case when c % 3 = 2 then 'dns.login_failed' end, 20 + c
  from p cross join generate_series(1, 3) c
  returning 1),
gate as (
  -- a protected route needs the address of the app (the gate): without it no plan can be built
  insert into instance_settings (key, value) select 'gate.appUrl', '"https://caddy.example.com"'::jsonb where $1::uuid is not null on conflict (key) do nothing
  returning 1),
dm as (
  insert into domains (id, name, cert_plan, cover_apex, challenge, enabled)
  select gen_random_uuid(), 'bulk' || lpad(g::text, 2, '0') || '.example.com', 'single', true, 'http', g % 10 <> 0 from generate_series(1, 30) g where $1::uuid is not null
  returning id, name),
rt as (
  insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, redirect_target, redirect_permanent, answer_status, answer_body, enabled, protected, note)
  select gen_random_uuid(), dm.id, case when n = 0 then '' else 'svc' || n end, case when n > 0 and n % 5 = 0 then '/p' || n else '/' end,
         case when n % 11 = 3 then 'redirect' when n % 13 = 4 then 'answer' else 'proxy' end,
         case when n % 11 = 3 or n % 13 = 4 then null else 'host' || n end, case when n % 11 = 3 or n % 13 = 4 then null else 8000 + n end,
         case when n % 11 = 3 then 'https://elsewhere.example.net/' end, n % 22 = 3, case when n % 13 = 4 then 200 end, case when n % 13 = 4 then 'ok' end,
         n % 9 <> 0, n % 7 = 0, ''
  from dm cross join generate_series(0, 66) n
  returning id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, redirect_target, redirect_permanent, answer_status, answer_body, enabled, protected),
live as (
  -- the live revision holds every second route as it is, and every fourth one with another port: the others wait for an apply
  insert into revisions (id, actor_name, reason, kind, data, digest, state, applied_at)
  select gen_random_uuid(), 'Test Admin', 'Seed', 'apply',
         jsonb_build_object('providers', '[]'::jsonb, 'domains', '[]'::jsonb, 'routes', coalesce(jsonb_agg(jsonb_build_object(
           'id', rt.id, 'domainId', rt.domain_id, 'label', rt.label, 'pathPrefix', rt.path_prefix, 'kind', rt.kind, 'position', 0, 'enabled', rt.enabled, 'certSource', 'inherit',
           'upstreamHost', rt.upstream_host, 'upstreamPort', case when rt.upstream_port % 4 = 0 then rt.upstream_port + 1 else rt.upstream_port end, 'upstreamTls', false, 'upstreamTlsSkipVerify', false, 'preserveHost', false,
           'redirectTarget', rt.redirect_target, 'redirectPermanent', rt.redirect_permanent, 'customText', null, 'customAdapted', null, 'answerStatus', rt.answer_status, 'answerBody', rt.answer_body,
           'note', '', 'protected', rt.protected, 'accessGroupId', null, 'madeBy', null)) filter (where (abs(hashtext(rt.id::text)) % 2) = 0), '[]'::jsonb)),
         'seed-live', 'applied', now()
  from rt where $1::uuid is not null
  returning id),
st as (
  update proxy_state set live_revision_id = (select id from live), live_digest = 'seed-live', checked_at = now() where id = 1 and exists (select 1 from live)
  returning 1),
-- the apps of the family (pilot, group D): 300 apps of two domains each, five routes each (all asked for: the live revision holds none of them), twenty calls each
ap as (
  insert into app_grants (id, name, label, upstream_host, upstream_port, mode, patterns, max_routes, key_id, key_hash, enabled, last_call_at)
  select gen_random_uuid(), 'app' || g, 'App ' || lpad(g::text, 4, '0'), 'app' || g || '-host', 8000 + g % 1000, case when g % 3 = 0 then 'protected' else 'public' end, '{preview,site-*}', 20, 'bk' || g, '\x00'::bytea, g % 10 <> 0,
         case when g % 4 <> 0 then now() - g * interval '7 minutes' end
  from generate_series(1, 300) g where $1::uuid is not null
  returning id, name),
apd as (
  insert into app_grant_domains (grant_id, domain_id)
  select ap.id, d.id from ap cross join lateral (select dm.id from dm order by hashtext(ap.id::text || dm.id::text) limit 2) d
  returning 1),
apr as (
  insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, enabled, protected, preserve_host, made_by, removal_asked)
  select gen_random_uuid(), (select dm.id from dm order by hashtext(ap.id::text) limit 1), ap.name || '-' || k, '/', 'proxy', 'app-host', 8000, true, false, true, ap.id, k = 5
  from ap cross join generate_series(1, 5) k
  returning 1),
apa as (
  insert into app_audit (at, grant_id, key_id, address, call, host, result)
  select now() - c * interval '11 minutes', ap.id, 'bk', '192.0.2.50', case c % 3 when 0 then 'GET /routes' when 1 then 'PUT /routes/{host}' else 'GET /routes/{host}' end, 'x' || c || '.example.com', case when c % 5 = 0 then 'refused:name_not_allowed' else 'ok' end
  from ap cross join generate_series(1, 20) c
  returning 1),
-- the overview (pilot group C): 10 000 blocks (a few of them newer than a day), 10 000 events of the guard, 2 000 certificate checks and 300 DDNS jobs, so the counts and the lists of its tiles are read from tables that are not empty
bl as (
  insert into blocks (id, address, reason, source, expires_at, created_at)
  select gen_random_uuid(), ('198.51.' || (g / 250) || '.' || (g % 250 + 1))::inet, 'Seed block ' || g, case when g % 3 = 0 then 'auto' else 'manual' end, now() + g * interval '1 hour', now() - g * interval '7 minutes'
  from generate_series(1, 10000) g where $1::uuid is not null
  returning 1),
ev as (
  insert into security_events (at, kind, address, host, reason)
  select now() - (g % 1400) * interval '1 minute', case when g % 3 = 0 then 'blocked' when g % 3 = 1 then 'rate_limit' else 'list_block' end, ('203.0.113.' || (g % 250 + 1))::inet, 'bulk01.example.com', 'seed'
  from generate_series(1, 10000) g where $1::uuid is not null
  returning 1),
cc as (
  insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at)
  select 'svc' || g || '.example.org', 'svc' || g || '.example.org', 'Test CA', now() - interval '60 days', now() + (g % 90 - 5) * interval '1 day', array['svc' || g || '.example.org'], null, now()
  from generate_series(1, 2000) g where $1::uuid is not null
  returning 1),
dj as (
  insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, enabled, state, last_value, last_run_at)
  select gen_random_uuid(), dm.id, (select id from p limit 1), 'home' || n, 'A', 300, true, case when n = 3 then 'flapping' else 'ok' end, '203.0.113.' || (n + 1), now() - n * interval '1 minute'
  from dm cross join generate_series(1, 10) n
  returning 1)
insert into revisions (id, created_at, actor_name, reason, kind, data, digest, state, applied_at, error_code, changes)
select gen_random_uuid(), now() - g * interval '37 minutes', 'Test Admin', case when g % 5 = 0 then 'Change ' || g else '' end, 'apply',
       '{"providers":[],"domains":[],"routes":[]}'::jsonb, 'seed-' || g, case when g % 17 = 0 then 'rolled_back' when g % 23 = 0 then 'failed' else 'applied' end, now() - g * interval '37 minutes',
       case when g % 17 = 0 then 'verify.config_differs' end,
       jsonb_build_array(jsonb_build_object('code', 'route.added', 'subject', 'svc' || g || '.bulk01.example.com', 'fields', '[]'::jsonb, 'id', null, 'after', 'host' || g || ':8000'),
                         jsonb_build_object('code', 'route.changed', 'subject', 'svc' || (g + 1) || '.bulk02.example.com', 'fields', '["upstreamPort"]'::jsonb, 'id', null, 'before', 'host:8000', 'after', 'host:8001'))
from generate_series(1, 300) g where $1::uuid is not null;
