-- Review of milestone 3, point 3: a change the provider took whose read-back failed is "unknown" (it is not known what the provider holds), not "failed".
alter table dns_changes drop constraint dns_changes_result_check;
alter table dns_changes add constraint dns_changes_result_check check (result in ('applied', 'partial', 'failed', 'refused', 'unknown'));
