-- Rows for the walkthrough (base/tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06): example.com names, customer numbers that belong to nobody, a secret box that holds nothing (the walkthrough never calls a provider).
-- The providers page is walked with accounts in every state: one that was never tried, one that works, one whose login is refused, a name long enough to wrap on a phone, and domains that use them.
insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values
  ('00000000-0000-7000-8000-0000000000b1', 'netcup', 'Main account', '100001', '', '\x00'),
  ('00000000-0000-7000-8000-0000000000b2', 'netcup', 'Old account of the association with a name that has to wrap on a phone', '100002', '', '\x00'),
  ('00000000-0000-7000-8000-0000000000b3', 'netcup', 'Spare account', '100003', '', '\x00');

insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled) values
  ('00000000-0000-7000-8000-0000000000c1', 'example.com', 'wildcard', true, 'dns', '00000000-0000-7000-8000-0000000000b1', true),
  ('00000000-0000-7000-8000-0000000000c2', 'example.org', 'single', true, 'dns', '00000000-0000-7000-8000-0000000000b1', true);

insert into dns_provider_calls (provider_id, at, what, domain_name, ok, error_code, duration_ms)
select '00000000-0000-7000-8000-0000000000b1', now() - n * interval '3 hours', (array['records.read', 'records.zone', 'records.write', 'login.check', 'ddns.check'])[1 + n % 5], 'example.com', true, null, 120 + n * 7
from generate_series(1, 9) n;
insert into dns_provider_calls (provider_id, at, what, domain_name, ok, error_code, duration_ms) values
  ('00000000-0000-7000-8000-0000000000b2', now() - interval '2 days', 'login.failed', null, false, 'dns.login_failed', 310),
  ('00000000-0000-7000-8000-0000000000b2', now() - interval '2 days 1 hour', 'records.read', 'example.org', true, null, 180);

-- Domains and the DNS tab (pilot group A): more domains in their states (no provider, off, a certificate that runs out, one that is gone), routes, certificate checks, DDNS jobs in several states, the history of DNS changes and two changes that wait for the test person.
-- The provider's keys of this file hold nothing, so the records of a zone are not read here (the part of the DNS tab shows the notice); the rest of the tab is walked as it is.
insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards) values
  ('00000000-0000-7000-8000-0000000000c3', 'lab.example.net', 'single', true, 'http', null, true, '{}'),
  ('00000000-0000-7000-8000-0000000000c4', 'old-projects-of-the-association-with-a-long-name.example.com', 'single', true, 'http', null, false, '{}');
update domains set extra_wildcards = '{os}' where id = '00000000-0000-7000-8000-0000000000c1';

-- (the routes of example.com are those of the routes pages below)
insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, redirect_target, answer_status, answer_body) values
  ('00000000-0000-7000-8000-0000000000f3', '00000000-0000-7000-8000-0000000000c2', 'status', 'answer', null, null, null, 200, 'ok'),
  ('00000000-0000-7000-8000-0000000000f4', '00000000-0000-7000-8000-0000000000c3', '', 'proxy', 'lab-server', 3000, null, null, null);

insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at) values
  ('*.example.com', 'caddy-probe.example.com', 'CN=Made-up CA', now() - interval '30 days', now() + interval '60 days', '{*.example.com,example.com}', now()),
  ('example.com', 'example.com', 'CN=Made-up CA', now() - interval '75 days', now() + interval '15 days', '{example.com}', now()),
  ('example.org', 'example.org', 'CN=Made-up CA', now() - interval '93 days', now() - interval '3 days', '{example.org}', now());

insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, enabled, state, state_detail, last_value, last_run_at) values
  ('00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-0000000000b1', 'home', 'A', 300, true, 'ok', null, '198.51.100.7', now() - interval '4 minutes'),
  ('00000000-0000-7000-8000-0000000000d2', '00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-0000000000b1', 'office', 'AAAA', 900, true, 'changed_elsewhere', 'ddns.found 2001:db8::9', '2001:db8::7', now() - interval '20 minutes'),
  ('00000000-0000-7000-8000-0000000000d3', '00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-0000000000b1', 'nas', 'A', 3600, false, 'error', 'dns.unreachable', null, now() - interval '2 days');

insert into dns_changes (id, at, actor_name, provider_id, domain_id, domain_name, kind, ops, before_digest, result, error_code, undone_by) values
  ('00000000-0000-7000-8000-0000000000e4', now() - interval '2 hours', 'Test person', '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-0000000000c1', 'example.com', 'change',
   '[{"kind":"create","after":{"id":"101","name":"blog","type":"A","priority":null,"destination":"192.0.2.30"}}]', 'a1', 'applied', null, null),
  ('00000000-0000-7000-8000-0000000000e3', now() - interval '5 hours', 'Test person', '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-0000000000c1', 'example.com', 'change',
   '[{"kind":"delete","before":{"id":"7","name":"old","type":"A","priority":null,"destination":"192.0.2.99"}}]', 'a2', 'applied', null, null),
  ('00000000-0000-7000-8000-0000000000e2', now() - interval '1 day 3 hours', 'Test person', '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-0000000000c1', 'example.com', 'change',
   '[{"kind":"create","after":{"id":null,"name":"shop","type":"A","priority":null,"destination":"192.0.2.40"}}]', 'a3', 'unknown', 'dns.readback_failed', null),
  ('00000000-0000-7000-8000-0000000000e1', now() - interval '2 days', 'Test person', '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-0000000000c1', 'example.com', 'change',
   '[{"kind":"update","before":{"id":"2","name":"app","type":"A","priority":null,"destination":"192.0.2.20"},"after":{"id":"2","name":"app","type":"A","priority":null,"destination":"192.0.2.21"}}]', 'a4', 'failed', 'dns.provider_error', null);

insert into dns_staged (id, user_id, domain_id, record_id, kind, ops)
select '00000000-0000-7000-8000-0000000000a1', u.id, '00000000-0000-7000-8000-0000000000c1', '2', 'update',
       '[{"kind":"update","before":{"id":"2","name":"app","type":"A","priority":null,"destination":"192.0.2.20"},"after":{"id":"2","name":"app","type":"A","priority":null,"destination":"192.0.2.25"}}]'::jsonb from (select id from users limit 1) u;
insert into dns_staged (id, user_id, domain_id, record_id, kind, ops)
select '00000000-0000-7000-8000-0000000000a2', u.id, '00000000-0000-7000-8000-0000000000c1', null, 'create',
       '[{"kind":"create","after":{"id":null,"name":"wiki","type":"CNAME","priority":null,"destination":"app.example.com"}}]'::jsonb from (select id from users limit 1) u;
-- The routes pages (group B of the pilot): domains with trees of routes in every kind and state: a host with paths, a host that has only paths, a wildcard, a redirect, a fixed answer, a switched-off route, a protected one, a very long name that has to wrap on
-- a phone, a route an app made, a certificate that runs out; and the history of applies with one that is live, one that was rolled back and one that failed.
insert into instance_settings (key, value) values ('gate.appUrl', '"https://caddy.example.com"') on conflict (key) do nothing;   -- a protected route needs the address of the app
insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled) values
  ('00000000-0000-7000-8000-0000000000c9', 'example.net', 'single', true, 'http', null, false);
insert into app_grants (id, name, label, upstream_host, upstream_port, mode, key_id, key_hash, enabled) values
  ('00000000-0000-7000-8000-000000001a01', 'notes', 'Notes', 'notes-app', 8080, 'protected', 'wt01', '\x00', true);
insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, redirect_target, redirect_permanent, answer_status, answer_body, enabled, protected, made_by) values
  ('00000000-0000-7000-8000-000000001e01', '00000000-0000-7000-8000-0000000000c1', '', '/', 'proxy', 'site-server', 8080, null, false, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e02', '00000000-0000-7000-8000-0000000000c1', '', '/api', 'proxy', 'api-server', 9000, null, false, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e03', '00000000-0000-7000-8000-0000000000c1', 'www', '/', 'redirect', null, null, 'https://example.com{uri}', true, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e04', '00000000-0000-7000-8000-0000000000c1', 'app', '/', 'proxy', 'app-server', 3000, null, false, null, null, true, true, null),
  ('00000000-0000-7000-8000-000000001e05', '00000000-0000-7000-8000-0000000000c1', 'app', '/admin', 'proxy', 'app-admin', 3001, null, false, null, null, true, true, null),
  ('00000000-0000-7000-8000-000000001e06', '00000000-0000-7000-8000-0000000000c1', 'tools', '/grafana', 'proxy', 'grafana', 3000, null, false, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e07', '00000000-0000-7000-8000-0000000000c1', 'tools', '/prometheus', 'proxy', 'prometheus', 9090, null, false, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e08', '00000000-0000-7000-8000-0000000000c1', 'status', '/', 'answer', null, null, null, false, 200, 'ok', true, false, null),
  ('00000000-0000-7000-8000-000000001e09', '00000000-0000-7000-8000-0000000000c1', 'old', '/', 'proxy', 'old-server', 8000, null, false, null, null, false, false, null),
  ('00000000-0000-7000-8000-000000001e0a', '00000000-0000-7000-8000-0000000000c1', 'the-association-guest-wifi-and-visitor-information-portal', '/', 'proxy', 'portal-server-with-a-long-name', 8080, null, false, null, null, true, false, null),
  ('00000000-0000-7000-8000-000000001e0b', '00000000-0000-7000-8000-0000000000c1', 'notes', '/', 'proxy', 'notes-app', 8080, null, false, null, null, true, true, '00000000-0000-7000-8000-000000001a01'),
  ('00000000-0000-7000-8000-000000001e0c', '00000000-0000-7000-8000-0000000000c2', '*', '/', 'answer', null, null, null, false, 404, 'not here', true, false, null),
  ('00000000-0000-7000-8000-000000001e0d', '00000000-0000-7000-8000-0000000000c2', 'blog', '/', 'proxy', 'blog-server', 2368, null, false, null, null, true, false, null);
insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values
  ('app.example.com', 'app.example.com', 'Test CA', now() - interval '80 days', now() + interval '6 days', '{app.example.com}', null, now());
-- the history: the newest applied one is live; its twin of "old" and "tools" are what the saved state differs from, so rows wait for an apply
insert into revisions (id, created_at, actor_name, reason, kind, data, digest, state, error_code, error_detail, applied_at, changes) values
  ('00000000-0000-7000-8000-000000001f01', now() - interval '3 days', 'Test Admin', '', 'apply', '{"providers":[],"domains":[],"routes":[]}', 'wt-1', 'applied', null, null, now() - interval '3 days',
     '[{"code":"route.added","subject":"example.com","fields":[],"after":"site-server:8080"},{"code":"route.added","subject":"app.example.com","fields":[],"after":"app-server:3000"}]'),
  ('00000000-0000-7000-8000-000000001f02', now() - interval '2 days', 'Test Admin', 'Try the new tool', 'apply', '{"providers":[],"domains":[],"routes":[]}', 'wt-2', 'rolled_back', 'verify.canary', 'The proxy did not answer after the load.', null,
     '[{"code":"route.added","subject":"tools.example.com/grafana","fields":[],"after":"grafana:3000"}]'),
  ('00000000-0000-7000-8000-000000001f03', now() - interval '1 day', 'Test Admin', '', 'apply', '{"providers":[],"domains":[],"routes":[]}', 'wt-3', 'applied', null, null, now() - interval '1 day',
     '[{"code":"route.changed","subject":"example.com/api","fields":["upstreamPort"],"before":"api-server:8000","after":"api-server:9000"},{"code":"route.disabled","subject":"old.example.com","fields":[],"before":"old-server:8000"},{"code":"route.added","subject":"status.example.com","fields":[],"after":"200"}]'),
  ('00000000-0000-7000-8000-000000001f04', now() - interval '20 hours', 'Test Admin', '', 'back_to', '{"providers":[],"domains":[],"routes":[]}', 'wt-4', 'failed', 'rollback.failed', 'The check failed and the rollback could not be confirmed.', null, '[]');
insert into revision_steps (revision_id, seq, name, state, at) values
  ('00000000-0000-7000-8000-000000001f02', 1, 'lock', 'ok', now()), ('00000000-0000-7000-8000-000000001f02', 2, 'read_live', 'ok', now()), ('00000000-0000-7000-8000-000000001f02', 3, 'build', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f02', 4, 'secrets', 'ok', now()), ('00000000-0000-7000-8000-000000001f02', 5, 'record', 'ok', now()), ('00000000-0000-7000-8000-000000001f02', 6, 'load', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f02', 7, 'verify', 'failed', now()), ('00000000-0000-7000-8000-000000001f02', 8, 'rollback', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f03', 1, 'lock', 'ok', now()), ('00000000-0000-7000-8000-000000001f03', 2, 'read_live', 'ok', now()), ('00000000-0000-7000-8000-000000001f03', 3, 'build', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f03', 4, 'secrets', 'ok', now()), ('00000000-0000-7000-8000-000000001f03', 5, 'record', 'ok', now()), ('00000000-0000-7000-8000-000000001f03', 6, 'load', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f03', 7, 'verify', 'ok', now()), ('00000000-0000-7000-8000-000000001f03', 8, 'seal', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f04', 1, 'lock', 'ok', now()), ('00000000-0000-7000-8000-000000001f04', 2, 'read_live', 'ok', now()), ('00000000-0000-7000-8000-000000001f04', 3, 'build', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f04', 4, 'secrets', 'ok', now()), ('00000000-0000-7000-8000-000000001f04', 5, 'record', 'ok', now()), ('00000000-0000-7000-8000-000000001f04', 6, 'load', 'ok', now()),
  ('00000000-0000-7000-8000-000000001f04', 7, 'verify', 'failed', now()), ('00000000-0000-7000-8000-000000001f04', 8, 'rollback', 'failed', now());
update proxy_state set live_revision_id = '00000000-0000-7000-8000-000000001f03', live_digest = 'wt-3', checked_at = now() where id = 1;
-- Apps and the gate (pilot, group D; ids of this group end in 0d...): three apps of the family in their states (working, with a long name and the limit reached, switched off), the routes they hold (one that waits, one that is to be removed, one of the switched-off app),
-- the hosts they were refused and their last calls to the door.
insert into app_grants (id, name, label, upstream_host, upstream_port, upstream_tls, mode, patterns, any_name, max_routes, new_names_per_day, changes_per_day, enabled, key_id, key_hash, last_call_at) values
  ('00000000-0000-7000-8000-0000000d0001', 'pages', 'Pages', 'pages-app', 8081, false, 'public', '{preview,site-*}', false, 20, 20, 100, true, 'wt-d01', '\x00', now() - interval '5 minutes'),
  ('00000000-0000-7000-8000-0000000d0002', 'mini-sites-of-the-association', 'The mini-sites of the association, with a name that has to wrap on a phone', 'mini-sites-host-with-a-long-name', 8080, true, 'protected', '{}', true, 3, 5, 20, true, 'wt-d02', '\x00', now() - interval '2 days'),
  ('00000000-0000-7000-8000-0000000d0003', 'old-tool', 'Old tool', 'old-tool', 9000, false, 'public', '{tool}', false, 5, 5, 20, false, 'wt-d03', '\x00', null);
insert into app_grant_domains (grant_id, domain_id) values
  ('00000000-0000-7000-8000-0000000d0001', '00000000-0000-7000-8000-0000000000c1'), ('00000000-0000-7000-8000-0000000d0001', '00000000-0000-7000-8000-0000000000c2'),
  ('00000000-0000-7000-8000-0000000d0002', '00000000-0000-7000-8000-0000000000c1'), ('00000000-0000-7000-8000-0000000d0003', '00000000-0000-7000-8000-0000000000c2'),
  ('00000000-0000-7000-8000-000000001a01', '00000000-0000-7000-8000-0000000000c1');
insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, upstream_tls, enabled, protected, preserve_host, made_by, removal_asked) values
  ('00000000-0000-7000-8000-0000000d0101', '00000000-0000-7000-8000-0000000000c1', 'preview', '/', 'proxy', 'pages-app', 8081, false, true, false, true, '00000000-0000-7000-8000-0000000d0001', false),
  ('00000000-0000-7000-8000-0000000d0102', '00000000-0000-7000-8000-0000000000c2', 'site-x', '/', 'proxy', 'pages-app', 8081, false, true, false, true, '00000000-0000-7000-8000-0000000d0001', false),
  ('00000000-0000-7000-8000-0000000d0103', '00000000-0000-7000-8000-0000000000c1', 'minis', '/', 'proxy', 'mini-sites-host-with-a-long-name', 8080, true, true, true, true, '00000000-0000-7000-8000-0000000d0002', true),
  ('00000000-0000-7000-8000-0000000d0104', '00000000-0000-7000-8000-0000000000c2', 'tool', '/', 'proxy', 'old-tool', 9000, false, false, false, true, '00000000-0000-7000-8000-0000000d0003', false);
-- Addresses for installed apps (ids of this group: 0e...): the installation (the Docker app) with its routes, one for the home network only and one for the internet, so the routes list shows the mark, the filter and the app's page the reach.
insert into app_grants (id, name, label, upstream_host, upstream_port, mode, patterns, any_name, max_routes, enabled, key_id, key_hash, kind, last_call_at) values
  ('00000000-0000-7000-8000-0000000e0001', 'installer', 'Installation', null, null, 'any', '{}', true, 20, true, 'wt-e01', '\x00', 'installer', now() - interval '1 hour');
insert into app_grant_domains (grant_id, domain_id) values ('00000000-0000-7000-8000-0000000e0001', '00000000-0000-7000-8000-0000000000c1');
insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port, enabled, protected, preserve_host, made_by, home_only) values
  ('00000000-0000-7000-8000-0000000e0101', '00000000-0000-7000-8000-0000000000c1', 'todo', '/', 'proxy', 'todo', 8080, true, false, true, '00000000-0000-7000-8000-0000000e0001', true),
  ('00000000-0000-7000-8000-0000000e0102', '00000000-0000-7000-8000-0000000000c1', 'notes-2', '/', 'proxy', 'notes', 8080, true, true, true, '00000000-0000-7000-8000-0000000e0001', false);
insert into app_removed (grant_id, host, reason, at) values
  ('00000000-0000-7000-8000-0000000d0001', 'www.example.com', 'name_not_allowed', now() - interval '3 hours'),
  ('00000000-0000-7000-8000-0000000d0001', 'blog.example.org', 'name_unavailable', now() - interval '1 day');
insert into app_audit (at, grant_id, key_id, address, call, host, result) values
  (now() - interval '5 minutes', '00000000-0000-7000-8000-0000000d0001', 'wt-d01', '192.0.2.50', 'GET /routes/{host}', 'preview.example.com', 'ok'),
  (now() - interval '1 hour', '00000000-0000-7000-8000-0000000d0001', 'wt-d01', '192.0.2.50', 'PUT /routes/{host}', 'site-x.example.org', 'created'),
  (now() - interval '3 hours', '00000000-0000-7000-8000-0000000d0001', 'wt-d01', '192.0.2.50', 'PUT /routes/{host}', 'www.example.com', 'refused:name_not_allowed'),
  (now() - interval '4 hours', '00000000-0000-7000-8000-0000000d0001', 'wt-d01', '192.0.2.50', 'GET /routes', null, 'ok'),
  (now() - interval '5 hours', '00000000-0000-7000-8000-0000000d0001', 'wt-d01', '192.0.2.51', 'GET /grant', null, 'unauthorized'),
  (now() - interval '2 days', '00000000-0000-7000-8000-0000000d0002', 'wt-d02', '192.0.2.60', 'DELETE /routes/{host}', 'minis.example.com', 'removing');

-- The overview and the statistics (group C of the pilot): the blocks and the turned-away requests of today behind the tile of the protection, a block that has no end and one that runs out soon. Ids with the prefix 0c.. are this group's.
insert into blocks (id, address, reason, source, expires_at, created_at) values
  ('00000000-0000-7000-8000-000000000c01', '198.51.100.23', 'Too many requests from one address', 'auto', now() + interval '47 minutes', now() - interval '12 minutes'),
  ('00000000-0000-7000-8000-000000000c02', '203.0.113.77', 'Scanning for hidden files', 'manual', now() + interval '3 days', now() - interval '2 hours'),
  ('00000000-0000-7000-8000-000000000c03', '192.0.2.200', 'Kept out for good', 'manual', '9999-12-31', now() - interval '1 day');
insert into security_events (at, kind, address, host, reason)
select date_trunc('day', now()) + (g % 20) * interval '1 hour' + (g % 7) * interval '3 minutes', case when g % 3 = 0 then 'blocked' else 'rate_limit' end, ('198.51.100.' || (g % 40 + 1))::inet, 'app.example.com', 'made up'
from generate_series(1, 60) g where date_trunc('day', now()) + (g % 20) * interval '1 hour' <= now();


-- Protection and the block lists (pilot group E; ids of this part end in e0xx): blocks of every kind (by hand, by a rule, imported, one for ever, one nearly over, a long address), the limiter's own refusals, events of the guard, the never-block list,
-- the list in the settings, the block lists in two states and a country rule. The suggestions are in the memory of the rating, not in a table: that tab shows its empty state.
insert into blocks (id, address, reason, source, rule, rule_numbers, created_at, expires_at, actor_name) values
  ('00000000-0000-7000-8000-000000000e01', '198.51.100.23', 'Tried the login page for ten minutes', 'manual', null, '{}', now() - interval '25 minutes', now() + interval '35 minutes', 'Test Admin'),
  ('00000000-0000-7000-8000-000000000e02', '198.51.100.24', 'scanner', 'auto', 'scanner', '{7,0}', now() - interval '10 minutes', now() + interval '5 minutes', 'auto'),
  ('00000000-0000-7000-8000-000000000e03', '203.0.113.77', 'rate', 'auto', 'rate', '{412,3}', now() - interval '3 hours', now() + interval '21 hours', 'auto'),
  ('00000000-0000-7000-8000-000000000e04', '2001:db8:85a3:8d3:1319:8a2e:370:7344', 'Sent spam through the contact form of the association''s portal', 'manual', null, '{}', now() - interval '2 days', now() + interval '28 days', 'Test Admin'),
  ('00000000-0000-7000-8000-000000000e05', '192.0.2.99', 'Imported with the list of an old setup', 'import', null, '{}', now() - interval '6 days', now() + interval '1 day', 'Test Admin'),
  ('00000000-0000-7000-8000-000000000e06', '203.0.113.80', 'Attacked the mail server of a friend', 'manual', null, '{}', now() - interval '40 days', '9999-12-31', 'Test Admin'),
  ('00000000-0000-7000-8000-000000000e07', '203.0.113.81', 'errors', 'auto', 'errors', '{55,92}', now() - interval '50 minutes', now() + interval '10 minutes', 'auto'),
  ('00000000-0000-7000-8000-000000000e08', '203.0.113.82', 'agent', 'auto', 'agent', '{31,0}', now() - interval '1 hour', now() + interval '23 hours', 'auto'),
  ('00000000-0000-7000-8000-000000000e09', '203.0.113.90', 'released already', 'manual', null, '{}', now() - interval '3 hours', now() + interval '1 hour', 'Test Admin');
update blocks set released_at = now() - interval '1 hour' where id = '00000000-0000-7000-8000-000000000e09';
insert into security_events (at, kind, address, host, endpoint, reason, retry_after)
select now() - n * interval '7 minutes', (array['rate_limit', 'blocked', 'list_block', 'rate_limit'])[1 + n % 4], ('203.0.113.' || (10 + n % 9))::inet, (array['app.example.com', 'tools.example.com', 'the-association-guest-wifi-and-visitor-information-portal.example.com'])[1 + n % 3], '/x' || n, 'seed',
       case when n in (2, 5) then 1800 end
from generate_series(1, 40) n;
insert into security_events (at, kind, address, host, endpoint, reason) values (now() - interval '3 days', 'rate_limit', '198.51.100.5', 'app.example.com', '/old', 'seed'), (now() - interval '9 days', 'list_block', '198.51.100.6', 'app.example.com', '/old', 'seed');
insert into block_trusted (address, note, created_at) values ('198.51.100.60', 'My phone at home', now() - interval '3 days'), ('2001:db8:1::7', 'The office router', now() - interval '10 days'), ('203.0.113.200', '', now() - interval '20 days');
insert into instance_settings (key, value) values
  ('protection.allowlist', '["192.0.2.0/24", "198.51.100.128/25"]'),
  ('protection.scanner.action', '"block"'), ('protection.scanner.blockMinutes', '60'), ('protection.rate.perMinute', '250'), ('protection.agent.enabled', 'false'),
  ('shield.country.mode', '"block"'), ('shield.country.codes', '["CN", "RU"]'), ('shield.country.continents', '["AF"]');
insert into shield_lists (source, networks, network_count, skipped, note, digest, fetched_at, changed_at, attempted_at, state, error) values
  ('firehol', '198.51.100.0/24', 4696, 3, 'FireHOL Level 1', 'wt-fh', now() - interval '5 hours', now() - interval '2 days', now() - interval '5 hours', 'ok', null),
  ('drop', '', 0, 0, null, null, null, null, now() - interval '1 hour', 'error', 'fetch_failed')
on conflict (source) do update set networks = excluded.networks, network_count = excluded.network_count, skipped = excluded.skipped, note = excluded.note, digest = excluded.digest, fetched_at = excluded.fetched_at, changed_at = excluded.changed_at,
  attempted_at = excluded.attempted_at, state = excluded.state, error = excluded.error;   -- the app's own loop may have fetched a list before the seed ran

-- What the block lists and the countries refused (made up): per hour over the last days, two lists and eight countries, one count of an unknown country.
insert into refused_counts (hour, rule, key, requests)
select date_trunc('hour', now() - g * interval '1 hour'), 'list', (array['drop', 'firehol'])[1 + k], 3 + (g * (k + 3)) % 41
from generate_series(0, 95) g, generate_series(0, 1) k;
insert into refused_counts (hour, rule, key, requests)
select date_trunc('hour', now() - g * interval '1 hour'), 'country', (array['CN', 'RU', 'US', 'BR', 'IN', 'VN', 'IR', '??'])[1 + (g + 3 * k) % 8], 2 + (g * 5 + k * 7) % 29
from generate_series(0, 95) g, generate_series(0, 2) k
on conflict (hour, rule, key) do nothing;

-- the tab "Unbekannte Anmeldungen" (the fixed list and the sign-ins from addresses that are not on it; made-up documentation addresses, keys of their own: nothing to collide with)
insert into fixed_addresses (key, note, created_at) values
  ('198.51.100.7', 'home', now() - interval '20 days'),
  ('2001:db8:0:1::/64', 'office', now() - interval '12 days')
on conflict (key) do nothing;
insert into seen_signins (host, key, address, first_seen, last_seen, count, dismissed) values
  ('caddy', '198.51.100.201', '198.51.100.201', now() - interval '3 days', now() - interval '2 hours', 14, false),
  ('app.example.com', '203.0.113.61', '203.0.113.61', now() - interval '1 day', now() - interval '5 hours', 3, false),
  ('caddy', '203.0.113.62', '203.0.113.62', now() - interval '9 days', now() - interval '8 days', 1, true)
on conflict (host, key) do nothing;
