-- Protection: each rule chooses its own action ("suggest" or "block") and block length. The one switch and one length of before go into every rule, then they are removed.
insert into instance_settings (key, value)
select 'protection.' || r || '.action', '"block"'::jsonb
from unnest(array['rate', 'errors', 'scanner', 'agent']) r
where exists (select 1 from instance_settings where key = 'protection.auto.enabled' and value = 'true'::jsonb)
on conflict (key) do nothing;

insert into instance_settings (key, value)
select 'protection.' || r || '.blockMinutes', o.value
from unnest(array['rate', 'errors', 'scanner', 'agent']) r, instance_settings o
where o.key = 'protection.auto.minutes'
on conflict (key) do nothing;

delete from instance_settings where key in ('protection.auto.enabled', 'protection.auto.minutes');
