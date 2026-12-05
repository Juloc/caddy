-- The owner's fixed list of own addresses and the sign-ins from addresses that are not on it (docs/ARCHITECTURE.md, "Own addresses and unknown sign-ins").
create table fixed_addresses (
  key        text primary key,                        -- an address, or an IPv6 /64 as AddressRules.PrefixKey writes it
  note       text not null default '',
  created_at timestamptz not null default now()
);
create table seen_signins (
  host       text not null,                           -- the app's own host ("caddy") or the protected host the gate let the person in at
  key        text not null,                           -- the address as a key (IPv6 as its /64)
  address    text not null,                           -- the address as last seen
  first_seen timestamptz not null,
  last_seen  timestamptz not null,
  count      integer not null default 1,              -- windows of activity (one per ten minutes), not requests
  dismissed  boolean not null default false,
  primary key (host, key)
);
create index seen_signins_last_seen on seen_signins (last_seen);
