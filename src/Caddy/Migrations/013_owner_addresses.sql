-- Review of milestone 4, point 2: the addresses an administrator was seen at (IPv6 as its /64) are never blocked, whoever asks (a person, a rule, an import).
create table owner_addresses (
  key       text primary key,            -- an IPv4 address, or the /64 of an IPv6 address written as "2001:db8:0:1::/64"
  last_seen timestamptz not null
);
