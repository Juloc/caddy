-- Extra wildcards of a domain (ARCHITECTURE.md, section 1): labels X for which a domain with the wildcard plan and the DNS challenge also gets *.X.<domain>.
-- Routes "a.X" are ordinary routes of the domain, covered by that certificate. Validated by ProxyValidator (labels, no duplicates, at most 10).
alter table domains add column extra_wildcards text[] not null default '{}';
