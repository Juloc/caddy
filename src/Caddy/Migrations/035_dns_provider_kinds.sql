-- More DNS providers (docs/ARCHITECTURE.md, section 9): besides netcup an account can be a Cloudflare, deSEC, Hetzner or IONOS account.
-- The kinds with one token keep it in the sealed secret (api_key); their customer_number stays empty.
alter table dns_providers drop constraint dns_providers_kind_check;
alter table dns_providers add constraint dns_providers_kind_check check (kind in ('netcup', 'cloudflare', 'desec', 'hetzner', 'ionos'));
