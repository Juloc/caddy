-- Review of milestone 3 (notes): the history row is written before the send, in state 'sending', so that a crash in the middle leaves a trace.
alter table dns_changes drop constraint dns_changes_result_check;
alter table dns_changes add constraint dns_changes_result_check check (result in ('applied', 'partial', 'failed', 'refused', 'unknown', 'sending'));
