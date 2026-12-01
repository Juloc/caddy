-- Rows for the budget test of the pages of protection (ProtectionPageBudgetTests): run once before the pages are asked, with the id of the test person as $1 (one statement). Made-up data only (SEC-06): documentation and private addresses, example.com names.
-- 20 000 events over 69 days (a few of them the limiter's own refusals that still run), 5 000 blocks (manual, automatic and imported; some released, some ended, some for ever), 500 addresses on the never-block list and 50 lines of the list in the settings.
with ev as (
  insert into security_events (at, kind, address, host, endpoint, reason, retry_after)
  select now() - g * interval '5 minutes', case g % 4 when 1 then 'blocked' when 2 then 'list_block' else 'rate_limit' end,
         ('198.51.' || (g % 200) || '.' || (g % 250 + 1))::inet, 'host' || (g % 40) || '.example.com', '/p' || (g % 90), 'seed', case when g % 4 = 1 and g < 200 then 3600 end
  from generate_series(1, 20000) g where $1::uuid is not null
  returning 1),
bl as (
  insert into blocks (id, address, reason, source, rule, rule_numbers, created_at, expires_at, released_at, actor_name)
  select gen_random_uuid(), ('203.' || (g / 250) || '.' || (g % 250) || '.9')::inet,
         case g % 3 when 0 then 'a reason of the seed ' || g when 1 then 'rule' else 'imported from a list' end,
         case g % 3 when 0 then 'manual' when 1 then 'auto' else 'import' end,
         case when g % 3 = 1 then (array['rate', 'errors', 'scanner', 'agent'])[1 + g % 4] end,
         case when g % 3 = 1 then array[400 + g % 50, 3] else '{}'::int[] end,
         now() - (g % 500) * interval '1 minute',
         case when g % 97 = 0 then '9999-12-31'::timestamptz when g % 13 = 0 then now() - interval '1 hour' else now() + (g % 3000 + 1) * interval '1 minute' end,
         case when g % 11 = 0 then now() - interval '2 minutes' end, 'Test Admin'
  from generate_series(1, 5000) g where $1::uuid is not null
  returning 1),
rc as (
  -- what the block lists and the countries refused: every hour of 90 days, two lists and three of forty countries
  insert into refused_counts (hour, rule, key, requests)
  select date_trunc('hour', now() - g * interval '1 hour'), 'list', (array['drop', 'firehol'])[1 + k], 1 + (g + k) % 50
  from generate_series(0, 2159) g, generate_series(0, 1) k where $1::uuid is not null
  union all
  select date_trunc('hour', now() - g * interval '1 hour'), 'country',
         (array['CN', 'RU', 'US', 'BR', 'IN', 'ID', 'VN', 'TR', 'IR', 'UA', 'PL', 'NL', 'FR', 'GB', 'JP', 'KR', 'TH', 'MX', 'AR', 'EG', 'ZA', 'NG', 'PK', 'BD', 'PH', 'CO', 'CL', 'PE', 'VE', 'KZ', 'RO', 'BG', 'HU', 'CZ', 'SE', 'NO', 'FI', 'DK', 'IT', 'ES'])[1 + (g + 13 * k) % 40], 1 + (g * 3 + k) % 90
  from generate_series(0, 2159) g, generate_series(0, 2) k where $1::uuid is not null
  returning 1),
tr as (
  insert into block_trusted (address, note, created_at)
  select ('192.0.' || (g / 250) || '.' || (g % 250 + 1))::inet, 'friend ' || g, now() - g * interval '1 hour' from generate_series(1, 500) g where $1::uuid is not null
  returning 1)
insert into instance_settings (key, value)
select 'protection.allowlist', jsonb_agg('10.' || g || '.0.0/16') from generate_series(1, 50) g where $1::uuid is not null
on conflict (key) do update set value = excluded.value;
