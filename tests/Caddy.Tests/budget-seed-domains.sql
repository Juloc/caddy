-- Rows for the budget test of the domain and DNS pages (DomainPageBudgetTests): run once before the pages are asked. Made-up data only (SEC-06): example.com names, a secret box that holds nothing, documentation addresses.
-- 300 domains with 6 000 routes, a certificate check each, DDNS jobs (200 under the first domain), 5 000 DNS changes under the first domain; the records of its zone and the changes that wait are made by the test.
insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ('00000000-0000-7000-8000-0000000000b1', 'netcup', 'Budget provider', '100001', '', '\x00');

insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards)
select ('00000000-0000-7000-8000-' || lpad(to_hex(g), 12, '0'))::uuid, 'd' || lpad(g::text, 3, '0') || '.example.com',
       case when g % 3 = 0 then 'wildcard' else 'single' end, true,
       case when g % 3 = 0 or g % 3 = 1 then 'dns' else 'http' end,
       case when g % 3 = 0 or g % 3 = 1 then '00000000-0000-7000-8000-0000000000b1'::uuid end,
       g % 17 <> 0,
       case when g % 3 = 0 then '{os}'::text[] else '{}'::text[] end
from generate_series(1, 300) g;

insert into routes (id, domain_id, label, kind, answer_status, answer_body)
select gen_random_uuid(), d.id, 'r' || n, 'answer', 200, 'ok' from domains d cross join generate_series(1, 20) n;

insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at)
select d.name, d.name, 'CN=Test CA', now() - interval '20 days', now() + ((length(d.name) * 3) || ' days')::interval, array[d.name], now() from domains d;
insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at)
select '*.' || d.name, 'caddy-probe.' || d.name, 'CN=Test CA', now() - interval '20 days', now() + interval '60 days', array['*.' || d.name, d.name], now() from domains d where d.cert_plan = 'wildcard';

insert into ddns_jobs (id, domain_id, provider_id, name, record_type, state, last_value, last_run_at)
select gen_random_uuid(), d.id, d.dns_provider_id, 'home', 'A', 'ok', '198.51.100.7', now() from domains d where d.dns_provider_id is not null;
insert into ddns_jobs (id, domain_id, provider_id, name, record_type, state, last_value, last_run_at)
select ('00000000-0000-7000-8000-' || lpad(to_hex(1000 + n), 12, '0'))::uuid, '00000000-0000-7000-8000-000000000001', '00000000-0000-7000-8000-0000000000b1', 'j' || n, 'A', 'ok', '198.51.100.7', now() from generate_series(1, 200) n;

insert into dns_changes (id, at, actor_name, provider_id, domain_id, domain_name, kind, ops, before_digest, result)
select gen_random_uuid(), now() - n * interval '3 minutes', 'Test Admin', '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-000000000001', 'd001.example.com', 'change',
       ('[{"kind":"create","after":{"id":null,"name":"h' || n || '","type":"A","priority":null,"destination":"203.0.113.' || (n % 250) || '"}}]')::jsonb, 'abc', 'applied'
from generate_series(1, 5000) n;
