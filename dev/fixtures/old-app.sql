-- Development only: made-up rows shaped like the old app's PostgreSQL schema (schema caddy_ui, the tables the import reads).
-- Nothing here is real: example names and addresses only. Load it into a database of its own:
--   docker compose exec -T db psql -U app -c 'create database old_fixture'
--   docker compose exec -T db psql -U app -d old_fixture < dev/fixtures/old-app.sql
create schema caddy_ui;

create table caddy_ui.dns_providers (id uuid primary key, provider_type text not null, label text not null, config_json jsonb not null, created_at timestamptz not null default now(), updated_at timestamptz not null default now());
create table caddy_ui.managed_domains (id uuid primary key, name text not null, display_name text not null, enabled boolean not null default true, is_default boolean not null default false,
  default_certificate_mode text not null default 'wildcard', dns_provider_id uuid null, config_json jsonb not null default '{}', created_at timestamptz not null default now(), updated_at timestamptz not null default now());
create table caddy_ui.access_groups (id uuid primary key, name text not null, config_json jsonb not null default '{}', created_at timestamptz not null default now(), updated_at timestamptz not null default now());
create table caddy_ui.access_credentials (id uuid primary key, group_id uuid not null, username text not null, password_hash text not null, enabled boolean not null default true, created_at timestamptz not null default now(), updated_at timestamptz not null default now());
create table caddy_ui.managed_routes (id uuid primary key, name text not null, host text not null, kind text not null, enabled boolean not null default true, config_json jsonb not null,
  domain_id uuid null, subdomain text not null default '', certificate_mode text not null default 'inherit', access_group_id uuid null, sort_order integer not null default 0,
  created_at timestamptz not null default now(), updated_at timestamptz not null default now());
create table caddy_ui.ip_block_rules (id uuid primary key, address_or_network cidr not null, reason text not null, source text not null, enabled boolean not null default true, created_at timestamptz not null default now(), expires_at timestamptz null, released_at timestamptz null);

insert into caddy_ui.dns_providers (id, provider_type, label, config_json) values
  ('00000000-0000-7000-8000-00000000a001', 'netcup', 'main', '{"schema":"dns-provider-v1","settings":{"customer_number":"10001"},"secrets":{"api_key":"env:EXAMPLE_KEY","api_password":"env:EXAMPLE_PASS"}}');

insert into caddy_ui.managed_domains (id, name, display_name, is_default, default_certificate_mode, dns_provider_id, config_json) values
  ('00000000-0000-7000-8000-00000000b001', 'example.com', 'Example', true,  'wildcard',   '00000000-0000-7000-8000-00000000a001', '{"schema":"managed-domain-v1","certificatePlan":{"wildcard":true,"baseDomain":true}}'),
  ('00000000-0000-7000-8000-00000000b002', 'example.org', 'Example Org', false, 'individual', null, '{"schema":"managed-domain-v1","certificatePlan":{"wildcard":false,"baseDomain":true}}');

insert into caddy_ui.access_groups (id, name) values ('00000000-0000-7000-8000-00000000c001', 'family');
insert into caddy_ui.access_credentials (id, group_id, username, password_hash) values ('00000000-0000-7000-8000-00000000c101', '00000000-0000-7000-8000-00000000c001', 'someone', 'not-a-real-hash');

insert into caddy_ui.managed_routes (id, name, host, kind, domain_id, subdomain, certificate_mode, access_group_id, enabled, sort_order, config_json) values
  ('00000000-0000-7000-8000-00000000d001', 'app',     'app.example.com',     'proxy',           '00000000-0000-7000-8000-00000000b001', 'app',   'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"http://upstream-a:9000","preserveHost":false,"healthPath":"/health","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d002', 'app-api', 'app.example.com',     'proxy',           '00000000-0000-7000-8000-00000000b001', 'app',   'inherit', null, true, 1,
     '{"schema":"route-v1","pathPrefix":"/api","upstream":"upstream-b:9000","preserveHost":true,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d003', 'old',     'old.example.com',     'redirect',        '00000000-0000-7000-8000-00000000b001', 'old',   'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"https://example.net/new","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d004', 'hello',   'hello.example.com',   'static_response', '00000000-0000-7000-8000-00000000b001', 'hello', 'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"hello from the old app","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d005', 'private', 'private.example.com', 'proxy',           '00000000-0000-7000-8000-00000000b001', 'private', 'inherit', '00000000-0000-7000-8000-00000000c001', true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"upstream-a:9000","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d006', 'site',    'site.example.com',    'static_site',     '00000000-0000-7000-8000-00000000b001', 'site',  'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false,"staticSiteTitle":"A small site"}'),
  ('00000000-0000-7000-8000-00000000d007', 'snippet', 'snippet.example.com', 'custom',          '00000000-0000-7000-8000-00000000b001', 'snippet', 'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"header X-Fixture yes\nrespond \"from a snippet\" 200","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d008', 'orphan',  'orphan.example.com',  'proxy',           null, '', 'inherit', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"upstream-a:9000","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":false}'),
  ('00000000-0000-7000-8000-00000000d009', 'plain',   'plain.example.org',   'proxy',           '00000000-0000-7000-8000-00000000b002', 'plain', 'individual', null, true, 0,
     '{"schema":"route-v1","pathPrefix":"/","upstream":"https://upstream-a:9443","preserveHost":false,"healthPath":"","healthIntervalSeconds":30,"redirectTarget":"","redirectPermanent":true,"staticStatusCode":200,"staticBody":"","customSnippet":"","skipUpstreamTlsVerification":true}');

insert into caddy_ui.ip_block_rules (id, address_or_network, reason, source, expires_at) values
  ('00000000-0000-7000-8000-00000000e001', '192.0.2.10/32', 'fixture block', 'manual', now() + interval '10 days'),
  ('00000000-0000-7000-8000-00000000e002', '198.51.100.0/24', 'fixture network', 'manual', null);
