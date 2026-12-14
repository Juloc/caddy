-- What the notices have told already, so a restart never repeats a warning (docs/DECISIONS.md, the notices). One row per thing that is told about:
--   'down:<route id>'  a target that did not answer for five minutes: the row exists while that outage is open and is deleted when "answers again" was told
--   'cert:<subject>'   a certificate that is expired or runs out in under 14 days: told_on is the day (UTC) of the last notice, at most one per day
create table notify_told (
  key       text primary key,
  told_on   date not null,
  told_at   timestamptz not null
);
