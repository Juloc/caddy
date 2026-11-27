-- Milestone 7 review: a cap on the changes an app may make in a day (a change of protected, a delete, a new name), so that no key can make the proxy reload every minute for ever.
alter table app_grants add column changes_per_day integer not null default 100 check (changes_per_day between 1 and 5000);
