-- What the proxy really serves, per name (found by a TLS handshake).
create table certificate_checks (
  subject      text primary key,                       -- 'example.com', '*.example.com', 'app.example.com'
  probed_host  text not null,                          -- the name sent as SNI
  issuer       text,
  not_before   timestamptz,
  not_after    timestamptz,
  names        text[] not null default '{}',
  error        text,
  checked_at   timestamptz not null
);
