-- Review of milestone 4, point 4: the guard says how long it blocks a client for ("retry_after"); kept so the page can list the addresses the limiter blocks now.
alter table security_events add column retry_after int;
