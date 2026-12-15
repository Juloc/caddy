# Architecture

Status: **accepted by the orchestrator after read-through; corrections of 2026-11-24 worked in** (the owner is not asked to approve it; the open points at the end are decided, see there). Nothing in here is built. The repository and the base become public (MIT): everything here is written as if anyone reads it. It answers the eight points of [STATE.md](STATE.md) in that order, then lists milestone 1 in detail and the open questions.

How to read it:

- **"Read in its code"** marks a statement about the old app (the owner's repository `caddy-ui`, MIT, read as a shallow clone). Everything else is a proposal for this app.
- **"To confirm"** marks a statement about Caddy's behaviour that I know from its documentation and source but have not yet seen run. **"Confirmed on 2026-11-24"** marks one that `dev/confirm.sh` has proved on the test Caddy (Caddy v2.11.4, the image of `caddy/Dockerfile`); run the script again after any change of the Caddy version.
- Examples use `example.com`, documentation address ranges and made-up names only (SEC-06).

## 0. In one page

| | Old app (read in its code) | This app |
|---|---|---|
| Talks to Caddy by | a text fragment (a Caddyfile) on a shared volume plus the `caddy` program started inside the app's container (`validate`, `reload`); the admin port of Caddy open on the Docker network with allowed origins | **Caddy's admin API only**, on a unix socket in a volume shared with Caddy; the config is JSON built by typed code |
| Validate | `caddy validate` on a file, twice | our own checks, then Caddy's own validation inside `POST /load` (it provisions everything first; a failure leaves the running config untouched) |
| Rollback | restore the file, reload | load the stored previous JSON, verify again |
| Sign-in for a route | own portal, own accounts per group, cookie per group | the accounts of this app and the hub; one gate cookie per protected host |
| Statistics | every request into PostgreSQL (partitions, sessions, page loads, risk), polled every second | a bounded reader every 10 s; three levels: single requests briefly, sums per host and hour, sums per day forever, all under one adjustable storage ceiling |
| Pages | about 35 | six entries in the navigation |

Four principles that decide the rest:

1. **The database holds what the owner wants; Caddy holds what runs.** An edit changes the database only (a "draft"). Only an apply changes Caddy.
2. **One door to Caddy.** All writes go through one class (`ProxyGateway`) that owns the lock, the steps and the rollback. No page, no worker and no other code talks to Caddy.
3. **Caddy never depends on the app to keep serving.** It holds its config in memory and in its own autosave file (section 2).
4. **Failure is a state with a plain sentence**, not an exception: every step of an apply ends as a `Result` with an error code that has a German and an English text (CODE-04, I18N-02).

## 1. The data in plain SQL

PostgreSQL, numbered scripts in `src/Caddy/Migrations/` (DATA-02), ids are UUID v7 from `Ids.New()`. Everything here belongs to the installation, not to one person, so there is no `user_id` column (DATA-03 applies to rows that belong to a person). Who may change what is decided by the role at the endpoint (SEC-03): writes need `admin`, reads need any signed-in role. A row that remembers *who* did something keeps `actor_id uuid references users on delete set null` plus `actor_name text`, so history survives the deletion of a person (AUTH-12 is about rows that *belong* to a person).

Secrets (provider credentials) are stored with the base's `SecretBox` (AUTH-06's encryption, key outside the database) and are never returned by any endpoint.

### Milestone 1

```sql
create table dns_providers (               -- who can be asked to answer an ACME DNS challenge (and, in milestone 3, to list/change records)
  id uuid primary key,
  kind text not null check (kind in ('netcup')),   -- the one provider whose Caddy module exists today
  label text not null unique,
  customer_number text not null,                   -- not secret
  endpoint text not null default '',               -- empty = the module's default; set in tests to a fake provider
  secret_box bytea not null,                       -- SecretBox: {"api_key": "...", "api_password": "..."}
  created_at timestamptz not null default now()
);

create table domains (
  id uuid primary key,
  name text not null unique check (name = lower(name)),   -- 'example.com', validated as a DNS name
  cert_plan text not null check (cert_plan in ('wildcard','single')),
  cover_apex boolean not null default true,        -- wildcard plan: the same plan also covers 'example.com' itself
  challenge text not null default 'http' check (challenge in ('http','dns')),
  dns_provider_id uuid references dns_providers on delete restrict,
  extra_wildcards text[] not null default '{}',    -- migration 020: labels X; a wildcard plan with DNS also gets *.X.<name> (at most 10, each one lower-case DNS label, no duplicates)
  enabled boolean not null default true,
  created_at timestamptz not null default now(),
  check (cert_plan <> 'wildcard' or (challenge = 'dns' and dns_provider_id is not null)),   -- a wildcard can only be proven by DNS
  check (challenge <> 'dns' or dns_provider_id is not null)
);

create table routes (
  id uuid primary key,
  domain_id uuid not null references domains on delete restrict,
  label text not null default '',                  -- the part before the domain: '' = the domain itself, 'app', '*', '*.os' (a wildcard is a whole leading label only)
  path_prefix text not null default '/',           -- '/' or '/api'; no '..', no line breaks
  kind text not null check (kind in ('proxy','redirect','answer','custom')),
  position integer not null default 0,             -- order among routes of the same host (longest prefix wins anyway; position breaks ties)
  enabled boolean not null default true,
  cert_source text not null default 'inherit' check (cert_source in ('inherit','wildcard','own')),
  -- proxy
  upstream_host text, upstream_port integer check (upstream_port between 1 and 65535),
  upstream_tls boolean not null default false, upstream_tls_skip_verify boolean not null default false,
  preserve_host boolean not null default false,
  -- redirect
  redirect_target text, redirect_permanent boolean not null default false,
  -- custom: free Caddy text for this route only (administrator only; section 2, 'Custom routes')
  custom_text text check (length(custom_text) <= 16384),
  custom_adapted jsonb,                            -- what Caddy's adapter made of it at the last successful check (the handlers that are embedded)
  -- fixed answer
  answer_status integer check (answer_status between 100 and 599), answer_body text,
  access_group_id uuid,                            -- milestone 2: references access_groups on delete restrict (added by that migration)
  made_by uuid,                                    -- milestone 7: null = by hand, else the grant (references app_grants on delete restrict, added by that migration)
  note text not null default '',
  created_at timestamptz not null default now(), updated_at timestamptz not null default now(),
  check (kind <> 'proxy' or (upstream_host is not null and upstream_port is not null)),
  check (kind <> 'redirect' or redirect_target is not null),
  check (kind <> 'answer' or answer_status is not null),
  check (kind <> 'custom' or (custom_text is not null and custom_adapted is not null))
);
create unique index routes_target_uq on routes (domain_id, label, path_prefix) where enabled;   -- one live route per host and prefix

create table revisions (                           -- what was applied, or tried
  id uuid primary key,                             -- v7: sorts by time
  created_at timestamptz not null default now(),
  actor_id uuid references users on delete set null, actor_name text not null,
  reason text not null default '',
  kind text not null check (kind in ('apply','back_to','adopt')),   -- 'back_to' = restored an older revision, 'adopt' = first read of a running proxy
  restored_from uuid references revisions,
  data jsonb not null,                             -- the wanted state at that moment: providers (without secrets), domains, routes
  config jsonb,                                    -- the exact JSON sent to Caddy (null after the 100 newest: only the data remains)
  digest text not null,                            -- SHA-256 of the canonical config
  state text not null check (state in ('applying','applied','rejected','rolled_back','failed','unknown')),
  error_code text, error_detail text,
  applied_at timestamptz
);
create table revision_steps (                      -- the steps of one apply, in order
  revision_id uuid not null references revisions on delete cascade,
  seq integer not null, name text not null, state text not null check (state in ('ok','failed','skipped')),
  detail jsonb not null default '{}', at timestamptz not null default now(),
  primary key (revision_id, seq)
);
create table proxy_state (                         -- exactly one row: which revision is live
  id integer primary key check (id = 1),
  live_revision_id uuid references revisions, live_digest text, checked_at timestamptz
);

create table certificate_checks (                  -- what the proxy really serves, per name (section 8 of milestone 1)
  subject text primary key,                        -- 'example.com', '*.example.com', 'app.example.com'
  probed_host text not null,                       -- the name sent as SNI
  issuer text, not_before timestamptz, not_after timestamptz, names text[] not null default '{}',
  error text, checked_at timestamptz not null
);
```

Settings (OPS-03, each with a `SettingRule`, instance scope): `proxy.adminSocket` (path of the admin socket), `proxy.probeAddress` (where the proxy's HTTPS port is reached from the app, e.g. `caddy:443`), `proxy.canaryHost` (optional), `proxy.customHandlers` (extra allowed handler names), `acme.issuer` (`acme` or `internal`), `acme.email`, `acme.staging` (bool), `acme.directory` (development: a harmless local address that replaces the authority, so the DNS module is provisioned without any real contact), `proxy.secretDirectory`, `cert.warnDays` (21), `cert.criticalDays` (7).

### Later milestones (columns named now so the design is one design)

```sql
-- 2: access
create table access_groups (id uuid primary key, name text not null unique, created_at timestamptz not null default now());
create table access_group_members (group_id uuid references access_groups on delete cascade, user_id uuid references users on delete cascade, primary key (group_id, user_id));
create table gate_sessions (                       -- one row per device that passed a protected host
  token_hash bytea primary key,                    -- SHA-256 of the cookie value (AUTH-03 style)
  user_id uuid not null references users on delete cascade,
  base_session_id uuid not null references sessions on delete cascade,   -- sign-out of the app (or of the hub) ends this too
  host text not null, created_at timestamptz not null default now(), expires_at timestamptz not null, last_seen_at timestamptz not null
);
create table gate_handoffs (token_hash bytea primary key, user_id uuid not null references users on delete cascade, base_session_id uuid not null, host text not null, return_path text not null, expires_at timestamptz not null, used_at timestamptz);

-- 3: DNS and DDNS (records are not stored: they are read live from the provider, so there is nothing to keep in sync)
create table ddns_jobs (id uuid primary key, domain_id uuid not null references domains on delete cascade, provider_id uuid not null references dns_providers on delete restrict,
  label text not null, record_type text not null check (record_type in ('A','AAAA')), address_source text not null check (address_source in ('public','static')), static_value text,
  interval_seconds integer not null default 300 check (interval_seconds >= 60), enabled boolean not null default true,
  last_value text, last_run_at timestamptz, last_status text, last_error text);

-- 4: protection
create table blocks (id uuid primary key, address inet not null, reason text not null, source text not null check (source in ('manual','auto','import')),
  created_at timestamptz not null default now(), expires_at timestamptz not null, released_at timestamptz, actor_id uuid references users on delete set null, actor_name text);
create table security_events (id bigserial primary key, at timestamptz not null, kind text not null, address inet, host text, reason text);   -- read from the guard's event log, 90 days

-- 5: statistics (section 6): three levels. Since phase 5 they are NOT in PostgreSQL but in the DuckDB file stats.duckdb (tables requests, hourly, daily, daily_top, meta, checkpoint,
--    created by the app at start); migration 017 dropped the old stat_* tables after StatsMover had moved them. Only log_checkpoints stays here, for the guard's event file.
create table log_checkpoints (source text primary key, head_hash bytea not null, byte_offset bigint not null, updated_at timestamptz not null);

-- 7: apps of the family (first: pages): ONE table, one grant per app, one key per grant (section 11 is the contract; the two sections say the same)
create table app_grants (id uuid primary key, app text not null unique, key_id text not null unique, key_hash bytea not null,
  previous_key_hash bytea, previous_key_until timestamptz,           -- a rotated key still works for ten minutes
  domain_ids uuid[] not null, name_patterns text[] not null, bare_star boolean not null default false,
  upstream_host text not null, upstream_port integer not null, upstream_tls boolean not null default false,   -- the only address the app may point a route to: its own
  public boolean not null,                          -- a grant is public OR protected, never "either"
  access_group_id uuid, max_routes integer not null default 50, new_names_per_day integer not null default 20,
  enabled boolean not null default true, created_at timestamptz not null default now(), revoked_at timestamptz, last_used_at timestamptz);
create table app_audit (id bigserial primary key, at timestamptz not null default now(), grant_id uuid not null, key_id text not null, call text not null, host text, result text not null);   -- every call of the door
```

## 2. Building, showing, applying, verifying and rolling back

### The pure part: data to config

`ConfigBuilder.Build(snapshot) -> Result<ProxyConfig>` is a pure function (no clock, no database, no network). It returns the canonical JSON (keys sorted, arrays in a fixed order) and its SHA-256. Same data, same bytes, always. This is the part with unit tests (TEST-01).

Why JSON and not a Caddyfile (the old app wrote a Caddyfile with a 860-line string builder, read in its code): values are put into typed JSON nodes, so there is no quoting to get wrong and no line injection to defend against; the order of routes is ours and not decided by Caddy's directive order; what is live can be read back and compared byte for byte. The price: the preview shows JSON, which is harder to read than a Caddyfile. The preview therefore leads with a plain-words change list (derived from the data: "route `app.example.com` added", "certificate of `example.com` changes from single to wildcard") and keeps the JSON diff behind "details".

The document has these parts (the exact keys are fixed against the test Caddy while milestone 1 is built, by loading the result and, for the shapes I am unsure of, comparing with `POST /adapt` of the equivalent Caddyfile, which the test Caddy answers):

- `admin.listen` = the socket. **It must always be in the document**: **confirmed on 2026-11-24:** with `CADDY_ADMIN` set, a config without the block keeps the socket (the default comes from the environment) and `GET /config/admin` then answers `null`; without that variable a config without the block would move the admin address to `localhost:2019` and lock the app out. The builder therefore always writes the block (belt and braces).
- `apps.http.servers.main`: listens on `:443` (and `:80`, where Caddy's automatic redirect to HTTPS stays on); `routes` = first one route without a matcher that holds the guard module (milestone 4; one shared limiter instead of one per route), then one route per live app route, `terminal: true`, matched by `host` and, if the prefix is not `/`, `path`. Kind `proxy` = `reverse_proxy`, `redirect` = `static_response` with `Location`, `answer` = `static_response`, `custom` = the handlers of its adapted text (see "Custom routes" below). Last, a route that answers 404 for hosts nobody owns. Routes with a group get the gate first (section 4).
- `apps.tls`: `certificates.automate` lists the names the domain plans need (`*.example.com`, with `cover_apex` also `example.com`, and for every **extra wildcard** X of the domain `*.X.example.com`; the extra names are in the domain's DNS policy `subjects` like the others); `automation.policies` carry the issuer (ACME, the email and the staging flag from the settings) and, for DNS challenges, `challenges.dns.provider` = the `netcup` module (section 5); every `reverse_proxy` of a proxy route carries `stream_close_delay` 1 hour, so an apply does not cut open WebSockets (terminals, remote desktops) at once, with `propagation_delay` 10 minutes and `propagation_timeout` 15 minutes (Netcup's name servers are slow; the default 2 minutes failed every order on the real installation, 2026-11-27; not with a development authority). **Confirmed on 2026-11-24 (internal issuer; the coverage logic is Caddy's own and does not depend on the issuer): a name that the automated wildcard covers gets no certificate of its own, so no `skip_certificates` is written.** A route with `cert_source = 'own'` gets its own automation policy with its own `subjects`.
- `logging`: the access log as JSON to a file with rotation, wrapped in a filter that deletes `Authorization`, `Cookie`, `Set-Cookie` and the gate cookie **before** the line is written (the old app cleaned afterwards, read in its code). A second log `proxy` (2026-12-11) writes everything the proxy says about itself except the requests (`exclude: ["http.log.access"]`, level INFO, JSON) to `proxy.json` in the folder of the access log (0640, roll 10 MB, keep 3); no log named `default` is defined, so stderr stays as it was. The app reads it with `ProxyLogReader` (a ring of 500 lines, the last certificate attempt per name, `ICertificateEvents`) and shows it on the Protokoll tab of the statistics.

Certificate rule per route, so the builder has no guesswork: `inherit` = the plan of the domain decides (wildcard plan: covered by the wildcard; single plan: its own certificate for that host). `wildcard` = must be covered by the domain's wildcard; refused at validation when the plan is `single`. `own` = a single certificate for exactly that host. **Extra wildcards (migration 020).** The owner does not want `os.example.com` or `pages.example.com` as domains of their own just to get a wildcard for them. A domain with the wildcard plan and the DNS challenge lists labels X (`domains.extra_wildcards`); for each, the proxy also obtains `*.X.example.com`. Coverage: a route label `a.X` (exactly one dot, X in the list, `a` a normal label, not `*`) is covered like a one-label name of the plan (`cert_source` `inherit` and `wildcard` both fine); any other label with a dot stays `cert.not_covered`. The route `X` itself (`os.example.com`) stays an ordinary route covered by `*.example.com`. Only for plan wildcard with challenge dns (`domain.extra_needs_wildcard`), each entry one label of `[a-z0-9-]` (1 to 63, no hyphen at the ends: `invalid`), no duplicates (`domain.extra_duplicate`), at most 10 (`too_long`). A change of the list is a `domain.changed` (field `extraWildcards`); a new name shows `cert.new`; a disabled domain adds nothing. The certificate list shows the extra names like the others. DNS: the challenge records below X (`_acme-challenge.X`) are hidden by the existing prefix rule of `DnsRules.IsHidden`. A wildcard route label such as `*.os` makes the name `*.os.example.com`, and a plan wildcard of `example.com` does not cover it (one label only; read in the old app's wildcard notes), so it needs `own`.

### Custom routes: free Caddy text that cannot reach outside its route

The owner's decision: a fourth kind, free Caddy text per route, administrator only (`.RequireRole("admin")`), checked with the whole configuration before anything is applied, visible in the diff. The old app had the same idea, off by default and pasted as lines into a site block (read in its code: `AllowCustomRoutes`, `CustomSnippet`); that is what I do **not** keep, because text pasted into a block can close the block.

**How the text is embedded.** The text is Caddyfile syntax (what a person knows). It is never pasted into the final document. Instead:

1. **Wrap** it in a one-site mini Caddyfile that the app writes itself: `https://route.invalid { route { <text> } }` (fixed host, no global options block, no other site).
2. **Adapt** it with the admin API's `POST /adapt` (a read-only call that converts and changes nothing; the only use of `/adapt` in production). Syntax errors come back here with Caddy's own message and line.
3. **Before `/adapt` is called, refuse by text:** `import` (**confirmed:** adapt reads the file inside the proxy's container and even puts its content into the error text), `{$` (**confirmed:** replaced by the proxy's environment while adapting) (the adapter replaces `{$NAME}` and `{$NAME:default}` with the proxy's environment, and the value would then show up in the diff), `{env.` and `{file.` (they would read the environment or files at run time; the DNS secrets are files, section 5). When in doubt, refuse.
4. **Check the envelope by allow-list, not by a list of forbidden parts** (shape and the comparison **confirmed on 2026-11-24:** the wrap adapts to `servers.srv0.routes[0]` = `subroute` → `routes[0].handle[0]` = `subroute`, whose `routes` is absent for an empty text and holds the text's handlers otherwise; a text that adds a second site differs from the empty result outside that one list; the builder compares the documents with exactly that path blanked, not every `subroute`). The app adapts the wrap with an **empty** text once (at start and cached by Caddy version) and requires that the real result **equals that empty result everywhere except inside the inner handler list** of the one route. Any other difference rejects with "the text reaches outside its route": a server `logs`, `tls_connection_policies`, `automatic_https`, a second listener, a second route or server, any app other than `http`, `admin`, `storage`, PKI and so on, which is every key the author might add and that nobody thought of.
5. **Check the handlers at every depth** against an **allow-list** of module names: `reverse_proxy`, `static_response`, `headers`, `rewrite`, `encode`, `request_body`, `subroute`, `vars`, `error`. The check walks the whole tree: routes inside `subroute`, `handle_response` of `reverse_proxy`, error routes, and so on; one handler off the list anywhere rejects. `file_server`, `templates` and anything exec-like are rejected unless the owner adds the name in a setting (`proxy.customHandlers`, administrator only, with a visible warning). **Matchers have their own small allow-list** (`path`, `path_regexp`, `method`, `header`, `header_regexp`, `query`, `host`, `protocol`, `remote_ip`, `client_ip`, `not`); the `file` matcher is refused. A `reverse_proxy` transport can only be `http`. **Upstreams that are unix sockets are refused**, here and in normal proxy routes (the validator): a route to the admin socket would publish the admin API.
5b. **After `/adapt`,** the strings of the adapted JSON are checked again for `{env.` and `{file.` (a text built from pieces must not slip through step 3).
6. **Embed** the adapted `handle` array into the route of the real document **as data**. The route keeps its own `match` on host and prefix, made by the builder, and `terminal: true`; the text's own matchers can only narrow what the route already matches, never widen it, because the outer match comes first. The adapted array is stored in `routes.custom_adapted`, so the diff shows the text *and* what Caddy made of it, and the builder stays a pure function (the adapt call happens when the route is saved or re-checked, not inside `Build`).
7. **The whole check** is the apply itself: step 3 loads the complete config, Caddy provisions every module in it, and a custom route that passed 1 to 6 but fails there is `rejected` with nothing changed.

**What this catches:** broken syntax; a text that tries to leave its route (extra blocks, global options, a second site, `import`); modules that are not installed or not on the list; wrong module options; reading the environment or secret files by placeholder; a text that would not load together with everything else.
**What it does not catch:** a valid text that does something unwise inside its own route: `reverse_proxy` to an internal address the owner did not mean (a request from the proxy's network), an answer that hides a real site, a redirect loop, an expensive setting, a rewrite to another path of the same route, a slow upstream. The diff and the plain-words list show the text, the adapted result and a "custom route" warning; the rest is the administrator's responsibility, which is why this kind is administrator only.

### Draft, preview, apply

Editing a domain or route writes the tables and bumps nothing else: the app shows "3 changes not applied" and the Overview shows the same. **Preview** builds the config from the current data and shows (1) the plain-words list, (2) warnings (a certificate that will be ordered, a route to a name outside any domain, a protected route without members), (3) the JSON diff against the **live** config as read from Caddy, not against the database. **Apply** is one button that runs the steps below. There is no separate "validate" click: validation is the first thing the apply does, and a failed validation changes nothing. (The old app had write modes `disabled`, `shadow`, `active`, read in its code; here the only way to not touch a proxy is not to point the app at one.)

### The steps of an apply

One apply at a time: a PostgreSQL advisory lock (so also with two app processes) plus an in-process lock. Every step is a row in `revision_steps`. "Nothing changed" means the running proxy still serves what it served before.

| # | Step | What can fail | What happens then |
|---|---|---|---|
| 0 | **Lock and read live.** Take the lock; `GET /config/` from the admin socket; compare its digest with `proxy_state.live_digest`. | lock taken: "another apply is running". Socket unreachable: "the proxy does not answer". Live differs from the last applied revision (someone changed Caddy by hand, or an earlier DB write was lost). | Nothing changed. The first two stop with their message. A difference shows a warning with the diff and asks once ("apply over it?"); on a yes the difference is recorded in the step. |
| 1 | **Build.** `ConfigBuilder.Build` from the data, with our own validation: host and path syntax, unique targets, upstream host and port, redirect target is an `http(s)` address or a local path, wildcard rules, DNS provider present for a DNS plan, secret present, no two routes with the same host and prefix, a group with at least one member for a protected route. | any rule. | Nothing changed; the error names the route and the field, all at once (FORM-02). The revision is recorded as `rejected`. |
| 1b | **Secrets.** Write the provider secret files for the DNS module (by temp file and rename). A changed secret does not change the document, so it makes the load **forced** (and an apply with an unchanged document but a rewritten secret is not "no changes"). | the folder cannot be written; a secret cannot be decrypted. | Nothing changed; the revision is recorded as `rejected`. |
| 2 | **Record.** Insert the revision (`applying`, data, config, digest). | database down. | Nothing changed; the apply stops. |
| 3 | **Load.** `POST /load` with the JSON. Caddy decodes and provisions every module (the DNS module reads its secret files, the guard its limits) *before* it stops the running config; if anything fails, the running config stays (**confirmed on 2026-11-24**: a DNS provider whose secret file is missing answers HTTP 400 with `loading config: … open /run/caddy/secrets/MISSING_KEY: no such file`, `GET /config/` and the served answer stay as before; the load-bearing claim of the design). | Caddy answers 4xx/5xx: the message is read (Caddy's error text is kept in `error_detail`, and mapped to a code when it is a known case such as "missing secret file"). | Nothing changed; state `rejected`. |
| 3b | **Unknown outcome.** The call timed out (30 s) or the socket dropped. | | Read `GET /config/` again for up to 30 s. If it equals the candidate, go on to step 4; if it equals the old one, `rejected`; if it cannot be read, state `unknown`, the Overview shows a red banner "the live configuration is not known", and the next apply starts with step 0. The app never assumes. |
| 4 | **Verify.** (a) `GET /config/` equals the candidate digest. (b) The **canary**: the builder always adds a tiny **internal server** (its own port, never published, one fixed answer, no route to anything else); verify asks that one through the admin-independent path (the app's address on that port). The app's own host (`/api/health` through the proxy) is asked **as well only when a setting names it** (`proxy.canaryHost`), because before such a route exists it cannot be the canary. (c) For up to 20 changed routes: a TLS handshake to the proxy's port with the route's host as SNI succeeds (a certificate that is still being ordered is *not* a failure: the route is shown "pending", so TLS alone never causes a rollback); `redirect` and `answer` routes also check status and `Location` with a plain request. Proxy routes are **not** checked for the upstream's answer: a stopped upstream is not a configuration error and must not undo the change. | **Rollback reasons are exactly:** (a) the live config is not the candidate, (b) the canary does not answer, (c) a wrong status or `Location` of a `redirect` or `answer` route **when a handshake was possible**. | Step 6. |
| 5 | **Seal.** One transaction: revision `applied`, `proxy_state` updated. Then trigger a certificate check of all names (section 8 of milestone 1). | database down after a successful load. | The proxy is right and the record is behind: at the next start and at the next step 0 the app reads the live config and, if its digest matches a revision in `applying`, marks that one `applied`. |
| 6 | **Rollback.** `POST /load` with the stored config of the last applied revision, then verify (a) and (b) again. | the rollback load fails, or its verify fails. | The first case: state `rolled_back`, plain message with what failed. The second: state `failed`, a red banner stays on every page, and nothing else is applied until someone looks. Caddy anyway runs *one* complete config, never a half one: that is what the load does. |

What the owner sees after an apply: "Applied" (green), "Applied, certificate pending for 2 names" (amber), "Not applied: Caddy said …" (nothing changed), "Rolled back: the proxy did not answer for `app.example.com`" (back to the previous state), or the red banner. Every one of them is one row of the history with its steps.

**The list of what was applied** is `revisions`, newest first (LIST-01). **Back to this one** loads that revision's `data` as the new wanted state (one transaction replacing the tables; secrets stay as they are, they are not in the snapshot) and runs a normal apply as a new revision with `kind = 'back_to'`. The history only grows; the database and the proxy agree afterwards. Its stored `config` is not replayed blindly, because the builder may have changed since: the data is rebuilt, and the preview shows the difference between the stored and the rebuilt config when they differ. Bodies of revisions beyond the newest 100 are dropped (`config` set to null); their data and steps stay.

**First start against an existing proxy** (the test Caddy at first, the real one at the switch): the app reads `GET /config/` and stores it as revision `adopt` with the state `applied`, so that the first diff is against something real. Importing the old app's routes (section 7) then creates the data; the first apply shows what changes compared with what the old app had generated.

### What Caddy keeps serving when the app is down

Everything it was serving. Caddy keeps its config in memory and, with `persist` on (its default) and started with `caddy run --resume` and a persistent config volume (section 3), in its own autosave file, so it also survives its own restart. Certificate renewal is Caddy's job and needs only the provider secret files (section 5), not the app. Only two things stop while the app is down: statistics (they continue from the saved position when it is back; Caddy's log rotation keeps 10 files of 100 MB so a short outage loses nothing) and **protected routes, which fail closed** (the gate cannot be asked, so nobody passes; this is intended). Unprotected routes are unaffected.

## 3. How the app talks to Caddy

**The admin API, over a unix socket in a folder shared with Caddy, and nothing else.** The app and the proxy share ONE volume, `shared`, mounted at `/run/caddy` in both containers (milestone 8, OPS-02): `admin/` (the socket), `secrets/` (the files Caddy reads: gate secret, DNS provider secrets), `logs/` (the access log, written by Caddy, read by the app) and `guard/` (the block list the app writes and the guard's event file Caddy writes). The paths are the defaults of `ProxySettings` (`Model.cs`) and the two `netcp`/`guard` modules; the config the builder makes uses the same ones (`{file./run/caddy/secrets/GATE_SECRET}`, `unix//run/caddy/admin/admin.sock|0660`).

**How Caddy is started (exact).** A Caddy started without any config listens on `localhost:2019`, not on the socket, so the app could never do its first load. Therefore the proxy image sets `CADDY_ADMIN=unix//run/caddy/admin/admin.sock|0660` itself (**confirmed on 2026-11-24:** a Caddy with no config then listens on the socket, mode 660, owner and group 1900; a user outside the group cannot reach it, a member of the group can) and starts with `run --resume`. Its own volume, `caddy`, holds both Caddy directories: `XDG_DATA_HOME=/data` (certificates, ACME account, internal CA) and `XDG_CONFIG_HOME=/data/config` (the autosave file; without it `--resume` means nothing after the container is recreated). The binary carries `cap_net_bind_service` (`setcap` in the image), so the non-root user binds 80 and 443 and the Compose file needs no sysctl.

**Users and permissions (fixed numbers).** The app runs as a non-root user and cannot `chown`. So: Caddy runs as the fixed non-root user `caddy` (uid 1900); a shared group `caddyshare` (gid 1900) owns the socket (mode 0660, group set by Caddy's process group) and the secret files (mode 0440, written by the app so owned by the app's user, group `caddyshare`, nobody else). **Both images make `/run/caddy` and its four folders the same way** (`chown 1900:1900`, `chmod 2770`, setgid so new files keep the group): a new named volume takes the owner of whichever image mounts it first, so both must agree, and no init container is needed. The app's user joins the group 1900 in the app's image (`usermod -aG`), so the Compose file has no `group_add`. The app writes files as its own user with `umask 007` and the setgid directory gives them the group. The app's HTTP client connects to the socket (`SocketsHttpHandler.ConnectCallback`, a platform class, no package). The proxy image's health check is `test -S` on the socket (the image has no tool that speaks to a unix socket).

Why this and not the alternatives:

- *Files plus reload* (the old way, read in its code): needs a writable config file in both containers, the `caddy` program inside the app's container to validate and reload, and trust that the root Caddyfile imports the fragment (the old app checks this text before every apply). Three moving parts that must agree; reload by exec is exactly "a shell" in spirit.
- *Admin on TCP in the Docker network* (what the old setup uses with allowed origins, read in its script): anything on that network can rewrite the proxy. A socket with file permissions needs no origin list and cannot be reached from a container that does not mount the volume.
- *Docker socket*: forbidden by the scope.

What the app needs from the API: `GET /config/` (what runs), `POST /load` (apply and rollback; validation happens inside it), and `POST /adapt` (read-only: in development to learn the right JSON, in production only to check a custom route). It never uses `/stop`, `/config/...` partial edits or `/id/...`.

**A load of identical JSON is a no-op** in Caddy (it compares with the running config and does nothing), unless the request carries `Cache-Control: must-revalidate` (**confirmed on 2026-11-24:** the identical load answers 200 and Caddy logs `config is unchanged`; with the header there is no such line and the config is reloaded). The gateway therefore has one flag, `force`, that sets that header. It is used where the config did not change but something Caddy reads while loading did: **a provider secret changed** (the DNS module reads its secret files at `Provision` only, that is, at every load and never in between; read in its code: `readRuntimeSecret` called from `Provision`), and the owner's explicit "reload". Normal applies never force.

Two facts about the setup the owner must know: (1) **after the switch the whole Caddy config is this app's**: a hand-written site in Caddy's config that this app does not know would be removed by the next apply (the first apply shows it as a difference; step 0's drift warning exists for that). (2) The real proxy must be started with the shared volume (docs/MIGRATE-STACK.md), `--resume` and the two modules: that is a change to the production Compose file and is done once, at the switch, by the orchestrator with the owner's yes (milestone 6).

## 4. A protected route asks for a sign-in

A person can already be signed in to the app (own account with second factor, or the hub); a protected host `H` must not hold a second login system (the old portal had its own accounts per group and a cookie per group, read in its code, which is the "own sign-in" complaint). So: **the sign-in always happens at the app's own address `A`; `H` only gets a ticket.**

Per protected route the config puts, before the handler: a request to the app's gate (`reverse_proxy` to `app:8080`, the shape the Caddyfile directive `forward_auth` produces; **confirmed on 2026-11-24 with `/adapt`:** a `reverse_proxy` with a `rewrite` (method GET, the check URI), request headers `X-Forwarded-Method`, `X-Forwarded-Uri` and the added ones, and a `handle_response` for status class 2 that first deletes the client's `Remote-User` and then sets it from the answer's header; `/adapt` of a real wrap is the reference when the builder is written) with the headers `X-Gate-Secret`, `X-Forwarded-Host`, `X-Forwarded-Uri` and the route id. A 2xx answer lets the request continue (and carries `Remote-User` to the upstream); anything else (a redirect, a 401) is passed to the browser instead.

**The flow**

1. Browser asks `https://H/path`. Caddy calls `GET /api/gate/check?route=<id>` on the app with the secret header and the browser's `Cookie`.
2. The app finds the cookie `__Host-gate` (a random 256-bit value; the table holds only its SHA-256), joins `gate_sessions` with `users` and the route's group, and checks in one query: not expired, the person is active, the person is an administrator (later: a member of the route's group), and for the host `H`. Yes: `200` with `Remote-User`. This is all the proxy checks on every request: one indexed lookup, no cache in 1.0 (measure in milestone 2, the budget is under 2 ms).
3. No valid cookie: the app answers `302` to `https://A/gate/sign-in?host=H&return=/path`. (`return` must start with `/` and not with `//` or contain `\`; read in the old code as `SafeReturnTo`, kept.)
4. At `A` the person is signed in or signs in: the page offers "Sign in with the hub" and the own form with second factor, both the base's flows (AUTH-01…14). If `A` already has a session, there is no form.
5. Signed in: the app checks `H` is a protected host of this installation and the person is allowed (an administrator in 1.0; otherwise a page "you are not allowed here", no ticket). It creates a one-time hand-off (256 bits, hash stored, 60 seconds, once, bound to the person, the base session and `H`) and redirects to `https://H/__gate/accept?t=<token>&return=/path`.
6. Caddy routes `H/__gate/*` to the app (`GET /api/gate/accept`). The app consumes the hand-off, creates the `gate_sessions` row (12 hours absolute like the old portal, read in its code; and never longer than the base session) and answers `302` to the return path with `Set-Cookie: __Host-gate=…; HttpOnly; Secure; SameSite=Lax; Path=/`. Host-only, so one protected host cannot read another's cookie.
7. The browser repeats step 1 with the cookie and passes.

**Ending a session.** `gate_sessions.base_session_id` references the base's `sessions` with `on delete cascade`: signing out of the app, "sign out everywhere", blocking or deleting the person, and the hub's back-channel logout (AUTH-14) all end the gate sessions in the same moment. Removing a person from a group takes effect at the next request (the join in step 2). `H/__gate/out` ends the one session.

**Headers and the hand-off (added after review).** A `Remote-User` header sent by the client, and the gate cookie itself, **never reach the upstream**: the route deletes the client's `Remote-User` before the gate call and sets it only from the gate's answer (`copy_headers` of the forward-auth shape: confirmed on 2026-11-24 that it deletes the client's value in the 2xx branch before setting the one from the gate), and the cookie is removed from the request that goes on. The hand-off is bound to a **nonce cookie set on the protected host in step 3** (a short-lived `__Host-gate-nonce`, whose hash is stored with the hand-off): `accept` demands both, so nobody can plant their own ticket in someone else's browser.

**Safe by default.** `/api/gate/*` is a list of public paths declared once (`BaseAppOptions.PublicPaths`; SEC-03) and each door protects itself: `check` needs `X-Gate-Secret` (a random value made at first start, stored encrypted, written into the config; compared in constant time), `accept` needs the hand-off. The route that serves `A` itself puts a rule *before* its proxy that answers 404 for `/api/gate/check`, so the secret is the second line, not the only one. Failed hand-offs are counted per address (limit as AUTH-05). **If the app is down, the gate cannot answer and the route stays closed.**

**Built as follows (milestone 2):** the check carries the route id, the host with its port (`X-Gate-Host`) and the client address (`X-Gate-Client`), the proxy proves itself with the gate secret from a file; the sign-in page is a page of the app (`#/gate/<host, path, nonce>`), the ticket is asked by the signed-in administrator at `POST /api/access/ticket`; the gate session ends with the base session by a cascade, and the check also asks the base session's own idle and age limits. See `DECISIONS.md` for the door, the cookie and the nonce.

**Two deviations to write into `DECISIONS.md` when built:** the gate cookie is `SameSite=Lax`, not `Strict` as AUTH-02 asks for the session cookie, because a link from another site must still reach a protected page (with `Strict` the cookie would be withheld on exactly that first request and every such visit would loop through the sign-in); it is not the app's session cookie and authorises one host only. And a person coming from a link on another site may be asked to sign in at `A` once more, because `A`'s own `Strict` session cookie is not sent in a chain that started cross-site.

**Who counts as a person here.** In 1.0 there is one person, the owner, an administrator (own account or the hub). A protected route is protected for him: the gate's check in step 2 is "an active administrator", so signing in is the whole group check. The tables `access_groups` and `access_group_members` exist from the first migration of milestone 2 and the gate request already carries the route's group id, so more people can be added later with one more role and an interface; 1.0 builds no page for groups beyond what is needed, and there is no viewer or guest role.

## 5. The two Caddy modules

Both are Go code in the old repository (MIT, read in its code), built into one custom Caddy (`cmd/caddy/main.go` imports the standard modules plus these two; Caddy v2.11.4). **They stay as they are: same code, same options.** What changes is only where they live and how they are configured.

**`caddy_ui_guard`** (module id `http.handlers.caddy_ui_guard`, ~470 lines, read in its code). A request handler. Options: `requests` (default 300) per `window` (default `1m`), `burst`, `block` (how long a client that keeps hitting the limit is blocked, default `15m`), `blocklist_file`, `event_log`, `trusted_proxy[]` (networks whose `X-Forwarded-For` is believed), `allowlist[]` (networks never limited). It keeps a token bucket per client address in memory, answers 429 with `Retry-After` when it is empty and after repeated violations blocks the address for `block`. It re-reads `blocklist_file` when its modification time changes; each line is `address|expiry as RFC 3339|reason`, **exact addresses only** (a network cannot be written there, so the old app never tried; read in its code). It writes a JSON line per event (`blocked`, `rate_limit`) to `event_log`, at most one per address and kind per cooldown. *Important for milestone 4:* the guard is only the limiter and the block list. Bot detection and the risk rating of the old app were **not** in the module: they were .NET code reading ingested requests (`ClientRiskEngine`, versioned rules `risk-v1`, read in its code). Here that part is a small pure function over the per-client counters of section 6 (user agent, request rate, scanner paths, share of 404/401/403) writing `blocks` with source `auto`; it is designed in milestone 4, not now.
How the app configures it: one `http.handlers.caddy_ui_guard` object at the start of the server's routes, values from settings (`guard.requests`, `guard.window`, `guard.burst`, `guard.block`, `guard.trustedProxy`, `guard.allowlist`), `blocklist_file` and `event_log` in the shared state and log volumes. The app writes the block list (a temporary file, fsync, atomic rename, parse it back; the old app does exactly this, read in its code, and I keep the idea) whenever `blocks` changes; it needs **no apply**, because the module re-reads the file itself.

**`caddynetcp`** (`dns.providers.netcup`, ~400 lines, read in its code). A DNS provider for Caddy's ACME DNS challenge (libdns interface), talking to the provider's HTTP API (login, `infoDnsRecords`, `updateDnsRecords`, logout). It implements **only what ACME needs: add and delete TXT records**; it cannot list or change other records. Options: `customer_number`, `api_key`, `api_password`, `endpoint` (default the provider's), `secret_directory` (default `/run/caddy/secrets`). A value of the form `{env.NAME}` is not taken from the environment but **read from the file `NAME` in `secret_directory`**, which is how the secrets stay out of the config that Caddy keeps in its autosave and returns from the admin API.
How the app configures it: `challenges.dns.provider = {"name":"netcup","customer_number":"…","api_key":"{env.DNSP_<id>_KEY}","api_password":"{env.DNSP_<id>_PASS}"}`. When a provider is saved, the app decrypts its secret and writes the two files (mode 0440, **owner: the app's user** (it writes them), **group `caddyshare`** (the setgid folder gives it; Caddy reads through the group), see section 3 for the fixed numbers) into the shared secrets volume, by write-to-temp and rename, then runs a **forced** load (a changed secret does not change the config, and the module reads the files only at load). **This file is the one place a secret exists unencrypted**; it is mounted read-only into Caddy and not at all anywhere else, and the old app does the same (read in its code: "protected runtime secret directory"). It is an accepted exception to "encrypted at rest" for as long as Caddy has to read the secret by itself to renew; it goes into `DECISIONS.md`. Question 3 offers a tmpfs volume as the stronger variant.
Milestone 3 (list and change records, DDNS) is **not** done through the module: it calls the provider's API from the app (the old app has a separate .NET adapter for exactly this, read in its code, because the module cannot list), with the same stored secret. A "test connection" button calls login/logout and, for a domain, `infoDnsRecords`.

**Packaging.** The Go source of both modules is copied into this repository under `caddy/` with the MIT notice of the old repository (a `NOTICE` file) and built with `xcaddy` in a `caddy/Dockerfile` (one image, the standard modules plus the two). The old repository is not referenced at build time: it will go away. Go is not part of the app and CODE-02 (packages of the .NET app) does not apply to it; the Go files get their own `go.mod`.

## 6. Statistics: what is read, how it is bounded, the budget

**Where the load came from in the old app (read in its code):** every request became rows in PostgreSQL: raw requests in monthly partitions, navigations, page views, page loads, sessions, anonymous clients, four aggregate tables, plus risk assessments and a lookup of every public address at an outside service; a worker polled the log every second and whenever a batch of 500 was full it came back after 100 ms; the live log polled the database for as long as the page was open; maintenance created partitions and deleted per row. On a busy proxy that is a constant write load for numbers nobody looks at.

**Here: three levels under one ceiling, in one DuckDB file (phase 5; milestone 5 had them in PostgreSQL).** The owner's decision (2026-11-24, evening): no time limit, but a storage ceiling above which the data is condensed instead of lost. The owner's decision (2026-11-26): everything read from the access log lives in an embedded column store (DuckDB, `DuckDB.NET.Data.Full`, CODE-02 allows it for logs and statistics), in **one file, `stats.duckdb`, in the app's data folder (`BASE_DATA`)**, next to the key file. Nothing runs while idle; the app's own data stays in PostgreSQL. The texts are no longer kept in a dictionary table: the column store compresses repeated texts itself.

| Level | What | Kept | Table |
|---|---|---|---|
| 1 | **single requests**, compact: time, host, status, method, bytes, duration, shortened path, client, user-agent class, page-view flag | **7 days**, shorter when the ceiling asks for it (below) | `requests` (one table, rows in time order) |
| 2 | **sums per host and hour**: requests, page views, bytes, status classes, a 12-bucket latency histogram | **90 days** | `hourly` |
| 3 | **sums per day and host**, the same columns, plus the 20 busiest paths (with host), the 20 slowest requests (with host) and the 20 loudest clients per day, each list once over all requests and once without the owner's | **forever** (client addresses in the top lists: 90 days; they are personal data) | `daily`, `daily_top` |
| | the reader's position (hash of the file's head, its length, the byte offset) and small facts (last fold, "condensed early", a gap) | | `checkpoint`, `meta` |

*One writer, one transaction.* The reader is the only writer. One cycle is **one DuckDB transaction**: the single requests (the DuckDB appender, the bulk path), the hour sums (an upsert per host and hour) and the checkpoint, so a restart neither loses nor repeats a line (tested: a cycle that fails half way leaves neither rows nor a moved position). Every write, also the maintenance's, goes through one gate and one connection; queries open connections of their own and DuckDB serves them from a snapshot while the writer works (tested). DuckDB is told to use at most 128 MB of memory and 2 threads (its defaults are 80 % of the machine and every core).

*Dropping old days.* Level 1 is **one table in time order, a day is dropped with `delete ... where ts < cut` followed by a `checkpoint`**: a whole day is whole row groups, so the delete is cheap and the checkpoint frees their blocks for reuse (the file does not have to shrink). One table per day was the alternative: it makes the drop a `drop table`, but every query then has to name seven tables and the top lists, the host filter and the size estimate become dynamic SQL. The single table keeps the queries plain.

*Guard events* (`security_events`) **stay in PostgreSQL**: they are a few rows an hour (not one per request), the protection logic reads and counts them, stores their `inet` addresses and joins them to blocks, and their ingest has its own checkpoint (`log_checkpoints`, `guard-events`); in a column file they would only be harder to query.

*The move from milestone 5.* At the first start of this version, before migration 017 runs, `StatsMover` copies every row of the old `stat_*` tables (with the texts of the dictionary put back in) and the reader's checkpoint into the file, in one DuckDB transaction with a marker; then migration 017 drops the old tables. A crash before the commit repeats the move, one after it finds the marker. A failure stops the start (the container restarts), it never drops what it did not move.

*The ceiling.* One setting, `stats.maxMegabytes`, **default 4096** (4 GiB), checked every hour from the file's used blocks plus its write-ahead log (`pragma database_size`). A column store does not report a size per table, so level 1 is the file's size minus the sum tables, which are estimated at 120 bytes a row (`StatsStore.SumRowBytes`). Why 4 GiB: it is a small part of a typical server disk and leaves the raw level adjustable downwards without touching the rest. Rules, in this order:

1. Level 1 may use at most **70 %** of the ceiling. When it is over its share, the oldest days are deleted (a day's size is its share of the rows) until it is at 60 %, then a checkpoint (a day is already summed in level 2, so nothing but the single requests is lost). The 7 days are a maximum, not a promise; never today's day.
2. Level 2 older than 90 days is folded into level 3 once a day, regardless of the ceiling.
3. If all three levels together are still over the ceiling after step 1 (cannot happen with realistic data), level 2 is folded after 30 days instead of 90 and the Overview shows "statistics are condensed early". Nothing is ever sampled or estimated in levels 2 and 3: they are exact counts, only coarser. (The last resort "level 1 off" is not built.)

*The load of condensing.* Level 2 is updated **at ingest**, so condensing level 1 is deleting rows of whole days. Folding hour to day is one `insert ... select ... group by` and one `delete` in one transaction, run at 03:00. The hourly size check is two small queries. None of it runs per request.

*The reader* (one background service, one reader per file, `LogReader`):

| What | Number |
|---|---|
| Wake-up | every **10 s**. It first compares the file's length with the saved position; no new bytes: nothing else happens (no read, no database call). |
| Bytes per cycle | at most **8 MiB**. If the limit was reached it continues after **1 s**, never in a tight loop, so catching up uses a bounded share of one core. |
| Buffer and line | one pooled 64 KiB buffer; a line longer than **64 KiB** is skipped and counted (Caddy's lines are about 1 KB; the old limit was 4 MiB). Only complete lines are used; a partial last line waits for the next cycle. |
| Parsing | `Utf8JsonReader` on the bytes, reading only: time, host, status, size, duration, method, path, client address, user agent, content type. No document tree per line. |
| Memory | the per-cycle counters live in dictionaries capped at **10,000 keys**; beyond that new keys go into an "other" bucket; today's in-memory counters hold at most **200 hosts**. Working set of the reader stays under **16 MiB**; it does not depend on file size or backlog. |
| Writes | **one DuckDB transaction per cycle**: the appender for the level-1 rows (at most 8 MiB of log ≈ 8,000 to 17,000 rows), the level-2 upserts and the checkpoint row **in the same transaction**, so a restart never counts a line twice or loses one. |
| Path | shortened to its first two segments before it is stored (`/item/8f3…` would otherwise create endless keys). |
| Page views | a request counts as one when the method is GET, the status is 2xx or 304, and the response content type is `text/html`. Assets and API calls are only requests. (A simplification of the old rule with its six evidences, read in its code; a single-page app's client-side navigation is invisible, as it was there.) |
| Rotation | the checkpoint holds the hash of the file's first 4 KiB plus the byte offset. A shorter file or another hash means rotation: the reader finds the rotated file whose first-4-KiB hash matches, reads it from the offset to its end, then starts the new file at 0. If the rotated file is gone, the gap is counted and shown ("some lines were not counted"), never invented. (The old app uses device and inode through its own system call, read in its code; the hash needs no platform call.) |

*Live log.* Opened only while the page is visible (a server-sent stream; the page closes it when hidden, as the old page did). **As built (milestone 5): it does not read the file itself** (there is one reader of the file, never two, so the orchestrator's condition holds): the reader keeps the last 200 parsed lines in a ring in memory, the stream serves from it, and while a stream is open the reader wakes every second instead of every 10. At most **20 lines per second**, at most **10 streams** at once (the page streams count too), each ends after 10 minutes. It never queries the database, so a closed page costs nothing and an open page costs the reader's second-by-second look.

*Live streams (phase 5).* One server-sent stream per open, visible page, three kinds; the page closes it when hidden. A stream sends the whole state once (`event: snapshot`), then at most once a second an `event: change` that holds **only the values that differ from what that stream sent before** (compared by their JSON text, key by key). Nothing in a tick asks a database: the values come from memory, and the pieces that need a query to be built are rebuilt **only when something told them it changed** and are then cached. Limits as for the live log: at most **10 streams** at once (the live log counts too), one event a second, **10 minutes** a stream (then `event: end`; a visible page opens a new one), a comment line (`: keep`) every **25 seconds** when nothing changed; the stream ends when the client goes. A session is needed on all three; the overview is open to every role (numbers only; an administrator also gets the key `protection`), the other two are for the administrator (addresses, per-host numbers). Too many streams: `409 stats.live_busy`.

| Stream | Keys (each is one value of its own; shapes in JSON) | Fed from |
|---|---|---|
| `GET /api/live/overview` | `requests`: `{requests, errorRate, hours[24], hosts[{host, requests, errors}] (top 3)}` of today (UTC) · `proxy`: `{status: {reachable, liveRevisionId, appliedAt, pendingChanges, drift, banner, changes[], certificates{warning, critical, missing}, ddnsTrouble}, routes, domains, applying}` (the `status` is the one of `GET /api/proxy/status`) · admin only: `protection`: `{activeBlocks, limitedToday, limiterBlocksToday, limitedHours[24], lastBlocks[{id, address, reason, source, createdAt, expiresAt}] (3)}` | `requests`: the reader's `TodayCounters` · `proxy`: `ProxyLive` (rebuilt when the engine's own counter moved, after any successful write under `/api`, and once in 5 minutes as the net under hand edits and DDNS trouble) · `protection`: `ProtectionService.LiveAsync` |
| `GET /api/protection/span?period=7d\|30d\|90d` (admin) | `{period, blocked, limited, days[{day, blocked, rate}]}`: refused requests per UTC day, today included, counted like `blockedToday` and `limitedToday`; an unknown span is `protection.period` (the events are kept 90 days, so there is no longer one) | `ProtectionService.SpanAsync`: one query per call; the page reads it again at most every 20 s while the stream says today's numbers moved |
| `GET /api/live/protection` (admin) | `counts`: `{activeBlocks, limitedToday, limiterBlocksToday, clientsLimitedToday, blockedToday, overflow, fileError, limitedHours[24], rateHours[24], blockedHours[24]}` (rateHours: refused over the rate limit, 429; blockedHours: refused because blocked, 403) · `ruleActions[{rule, action, blockMinutes}]` · `events[{at, kind, address, host, reason}]` (last 15) · `suggestions[{address, hits[]}]` · `limiterBlocks[{address, until}]` · `lastBlocks[BlockView]` | `ProtectionService.LiveAsync`: cached; rebuilt (the queries of the page) when events were stored, when the rating's suggestions differ from the last ones, when a block changed (`BlockService.Changed`) or the day turned |
| `GET /api/live/stats?host=` (admin) | `today`: `{requests, pageViews, bytes, s2, s3, s4, s5, errorRate, p50Ms, p95Ms, hours[24]}` of today for all hosts or the one named · `reader`: `{lines, rows, offset, gaps, skipped, statsOn}` · `ring`: `{last}` (the live log's last sequence number, so the page knows lines wait) | the reader's `TodayCounters` (started from today's hour sums in the file at the first cycle or the first stream, then raised by every cycle after it was written) and its meters |

The page keeps what it got: a `change` holds only some keys, a missing key means "unchanged". An `end` or a lost connection is answered with a new stream while the page is visible. The live log's lines stay in `GET /api/stats/live` (one `data:` line per request, as before).

**CPU budget (the numbers to be measured in milestone 5, with a generator that appends realistic lines to a test log):**

1. **Interface closed, no new log lines: under 0.1 % of one core** averaged over 10 minutes (one `stat` call every 10 s).
2. **Interface closed, 100 requests per second sustained** (level 1 included): **under 3 % of one core**, memory under 16 MiB above the idle value.
3. **Backlog of 1 million lines (about 1 GB):** processed without exceeding 50 % of one core, memory flat; finishes in the time the byte limit implies (8 MiB per 1 s step ≈ 2 minutes per GB).
4. **Condensing:** the 03:00 fold and the hourly size check together under **1 s** of CPU per day; dropping a partition under 100 ms.
5. **Storage per million requests** (level 1: about 120 MB) and per host-year (levels 2 and 3: about 4.4 MB) are measured and written next to the estimates above.
6. **Live log open: under 5 % of one core** at 100 requests per second.

*How it is measured.* The reader keeps its own meters (lines, bytes, busy milliseconds, cycles, last offset, lines skipped) and an admin-only `GET /api/stats/reader` shows them; the process's CPU time is read from `/proc/self/stat` twice. The check script runs the generator for a fixed time and prints the CPU share and peak memory (`docker stats` as a second witness). Milestone 5 is not done until these numbers above are on record in `docs/STATE.md`. An administrator can switch the reader off in settings (`stats.enabled`), so the budget has an exit.

### What was refused, and by which rule (the owner's decision of 2026-11-30, before 1.0)

*The marker.* Every refusal of the proxy carries the response header **`X-Caddy-Refused`** with one of four words: `rate` (the guard module's limiter, 429), `block` (the guard's block file or its temporary block after repeated violations, 403 or 429), `list` (a block-list route, 403) and `country` (a country route, 403). The guard sets it in `writeBlocked` (`caddy/guard/guard.go`, tested in `guard_test.go`); the two routes of `ConfigBuilder.ShieldRoutes` set it in their `static_response` (`Refusal.List`, `Refusal.Country`). The access log keeps `resp_headers`, `AccessLine` reads the one header into `AccessEvent.Refused` (`Refusal.Known`: only the four words count, so an upstream cannot make up a refusal that is not one of them; a long line that was cut is read from its end, where the response headers stand).

*Only the proxy's own refusals carry the marker.* `ConfigBuilder.StripMarker` adds `headers.response.delete: ["X-Caddy-Refused"]` to every `reverse_proxy` of the document (routes, the gate's call to this app, and the handlers of custom routes at any depth), so an upstream cannot make a request look refused. The overview's tile "refused today" counts the same as Protection's two numbers added: the guard's events (rate, block, block file) plus `refused_counts` of today.

*In the statistics file* (DuckDB; the shape changed once more, `StatsStore.UpgradeBlocked`, one transaction, after the change for "own"): `requests` gets `refused` (the marker, empty for none); `hourly` and `daily` get `blocked` in their primary key, like `own`: a request with any marker goes into the rows with `blocked = true`, so an hour has up to four rows per host; `daily_top` gets `no_blocked` in its key, so each finished day gets **four** lists (all, without own, without blocked, without both). The read (`StatsQuery.Source`) moves the client errors of a blocked row out of `s4` into one more column `sb`: **blocked is a type of its own and the types add up** (answered + redirects + client errors + server errors + blocked = requests). The error rate and the host list's error column leave the blocked out (a scanner that is turned away is not an error of the app). "Hide blocked requests" is `and not blocked` on the sums and `coalesce(refused, '') = ''` / `no_blocked` on the lists, exactly like "hide my requests", on every level. What was counted before the change is "not blocked" (nothing was marked then); the meta key `blocked_since` says when the telling apart began and the page says so above the numbers. The state of the switch is in the address (`hideblocked=1`), default off. The in-memory counters of today (`TodayCounters`, the overview) and the live log are not told apart: they count a refusal as a client error and show it.

*Counting what lists and countries refused* (section 12, "What was refused"): the one reader of the access log hands each cycle's events to `RefusalCounter`, which adds them to the table `refused_counts` (migration 024: `hour`, `rule` (`list` or `country`), `key` (the list id or the country code, `??` when the data knows none), `requests`; primary key `(hour, rule, key)`; no address is stored) with one upsert. The rows are deleted after 90 days by the same daily clean-up as `security_events` (`BlockService.CleanupAsync`). Rate and block stay counted from `security_events`. The counts are written after the statistics file and the checkpoint: a crash in between loses one cycle's counts, which is the better error than counting twice.

## 7. The import from the old app

**What is read.** The old app's PostgreSQL schema (`caddy_ui`, read in its migrations), **read-only**: the import connects with a role that has `SELECT` on the tables below and nothing else, takes the connection string from the administrator in a dialog, **never stores it**, and always starts as a **dry run** that prints what it would create, update or skip. It writes only into this app's tables, in one transaction, idempotent through a table `import_map(old_table, old_id, new_id)` (so a second run updates instead of duplicating). Reading the real installation needs the owner's yes first; until then the import is built and tested against a fixture file of made-up rows (`example.com` names) shaped like the old schema.

| Old (read in its code) | New | Notes |
|---|---|---|
| `managed_domains` (`name`, `enabled`, `default_certificate_mode`, `dns_provider_id`, `config_json`: request wildcard / base certificate) | `domains` | `wildcard` mode becomes `cert_plan = wildcard`, `challenge = dns`; `cover_apex` from "request base certificate". A domain with a wildcard mode but no provider is imported as `single` and listed in the report. |
| `dns_providers` (`provider_type`, `label`, `config_json`: settings and secret references) | `dns_providers` | Customer number and label only. **Secrets are not taken**: the old ones are encrypted with the old app's data-protection keys or are references to its environment. The new app asks for them again, once, and tests the provider at once. |
| `managed_routes` (`domain_id`, `subdomain`, `host`, `kind`, `enabled`, `sort_order`, `certificate_mode`, `access_group_id`, `config_json`) | `routes` | `kind` `proxy`/`redirect`/`static_response` map to `proxy`/`redirect`/`answer`; `config_json` gives path prefix, upstream, preserve-host, skip-TLS-verify, redirect target and permanence, status and body. `certificate_mode` `inherit`/`wildcard`/`individual` become `inherit`/`wildcard`/`own`. **Not taken, listed in the report:** `static_site` (they become `pages`, scope question 1); `custom` snippets are imported as `custom` routes, **disabled**, and go through the full custom check (section 2) one by one when the owner enables them, the old per-route health path and interval (health checks are out of scope), routes without a domain (the old app also refused to apply those, read in its contract). |
| `access_groups` (`name`, `config_json`: look of the old login page) | `access_groups` | Name only; the look is dropped. |
| `access_credentials` (`group_id`, `username`, `password_hash`, `enabled`) | nothing | **Passwords are not taken.** The old logins belong to a different sign-in; people get accounts of this app (or the hub). The report lists every username per group as "to invite", and groups are filled in as people sign in. |
| `ip_block_rules` (`address_or_network`, `reason`, `source`, `enabled`, `expires_at`, `released_at`) | `blocks` | Only active, unreleased, unexpired rows with an exact address (the guard cannot take networks); an old row without an expiry gets 30 days. Networks are listed as "not supported". |
| `ddns_targets` (`domain_id`, `provider_id`, `name`, `record_type`, `interval_seconds`, `address_source`, `static_value`) | `ddns_jobs` | Milestone 3. The old `managed_dns_records` (a cache of what is at the provider) is not taken: records are read live. |
| `route_revisions`, `apply_operations`, `caddy_snapshots`, all analytics tables, `client_assessments`, `ip_intelligence_*`, `security_events`, users, sessions, notifications, health, jobs, backups, the very old SQLite import tables | nothing | Statistics start fresh (scope question 4). The old history stays readable in the old app. |

**Decided while building (milestone 1):** (1) A route that was behind a sign-in is imported **switched off** with a note: access protection is not built here yet, and an import must never make a protected route public. (2) A DNS provider comes in with an **empty secret** (the apply refuses with "secret missing" until the owner enters it; the provider list shows the badge). (3) A custom snippet comes in switched off with a placeholder list of adapted routes; it is checked by Caddy and the allow-lists when the owner switches it on (every save re-adapts). (4) A domain that already exists is kept as it is and the routes attach to it. (5) The reader opens the old database with `set transaction read only` and rolls back at the end; the connection string lives for one call. (6) Address blocks and groups are counted in the report ("later"); logins are counted and never taken.

**"Looks the same afterwards"** is checked by the comparison in section 8, not by eye.

## 8. The test Caddy

**A development-only Compose service next to the app.** `docker-compose.yml` stays what OPS-01 and OPS-02 demand (one app, one database, no variables, nothing but image or build, restart, ports, environment, volumes, depends_on). The test setup is a second file, `dev/test-caddy.yml`, used as `docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build`, and never shipped. It adds:

- `caddy-test`: built from `caddy/Dockerfile` (standard modules plus the two), run as `caddy run --resume`, with the volume `shared` (admin socket, secrets, logs, guard files) mounted at `/run/caddy` in both containers, the HTTPS port published **to 127.0.0.1 only** on a high port (`127.0.0.1:18443`), and, through the setting `acme.issuer = internal` (Caddy's own test CA), as the issuer in the development settings, so nothing in development ever talks to a real certificate authority or a real DNS provider.
- `fake-dns-provider`: a ~30-line program (a second small Go file in `dev/`) that answers the provider's login and logout calls, with the module's `endpoint` option pointed at it. **With the internal issuer no ACME order runs, so the TXT calls are never made**: milestone 1 uses it only for "test connection" and to let the module provision (read its secret files). The DNS challenge itself is **not** exercised in development and is not claimed to be; it is what the first apply at the switch shows (the one thing milestone 1 cannot verify on this machine, listed under "Not verified"). A setting `acme.issuer` (`acme` or `internal`) chooses the issuer; the dev settings use `internal`.
- `stub-upstream`: one tiny HTTP server that answers with its own host name and the request path, standing behind every upstream name the tests use (Docker network aliases), so a proxy route has something to answer.

The app is pointed at it only through settings (`proxy.adminSocket`, `proxy.probeAddress`); the real proxy has no entry anywhere in this repository.

**"The same hosts answer the same way" (script built in milestone 1 and run on the fixture; the real reference comes in milestone 6).** A script `scripts/compare-routes.sh` starts two throw-away Caddy containers on the same network as the stub upstream: **reference** = loaded with the old app's own generated Caddyfile (the one the old app has written for the real proxy; reading it needs the owner's yes, and it is read, never changed) and **candidate** = loaded with the JSON this app builds from the imported data. For every enabled route and for the paths `/`, `<prefix>/x` and an unmatched host it sends the same request to both with the right SNI and `Host` (`curl --resolve` against `127.0.0.1`) and compares status, `Location`, response body and a fixed set of headers (never `Date` or `Server`). Differences are printed per host; the milestone is done when the list is empty or every difference is written down and accepted by the owner. Upstream names from the data are made aliases of the stub by a generated Compose override. Protected routes are compared on the redirect to sign-in (old portal vs gate) and are listed as an *expected* difference, not an error.

## Milestone 1 in detail

Done when (SCOPE): a domain with a certificate plan; a list of all certificates with expiry and a warning; routes of four kinds (reverse proxy, redirect, fixed answer, custom); the certificate per route; preview with diff, apply in one step, verify, rollback, a list of what was applied with "back to this one"; the old app's routes and domains read in and looking the same.

### Milestone 8: the host of a path, and "hide my requests" (owner's decisions of 2026-11-28)

*The host of a path.* The top lists of paths and of slow requests are per **host and path** (`notes.example.com/api/x`): level 1 groups by `host, path`; `daily_top` got a column `host` (empty for clients). A click on the host of such a line filters the page to that host. Over more than 7 days the lists come from `daily_top`, which keeps only the 20 busiest (host, path) pairs of each day: a host asked alone sees what was among them, and the page says so ("Über mehr als 7 Tage ...").

*Own requests.* The reader tells each line apart when it reads it (`StatsStore.ClassifyAsync`, before the write): a client is **own** when its address (IPv4 as it is, IPv6 as its /64) is one the protection knows as the owner's (`OwnerAddresses`: an administrator seen in the last 30 days, the DDNS addresses) or the address of a session (`sessions.ip`, the signed-in devices); the set is read from PostgreSQL at most once a minute. The flag is stored, so every level can leave it out afterwards:

| Level | How "own" is kept | Hide my requests |
|---|---|---|
| 1 `requests` | column `own` | exact (also the client list) |
| 2/3 `hourly`, `daily` | `own` is part of the primary key, so an hour has up to two rows per host | exact, every number and the chart |
| `daily_top` | `no_own` is part of the key: each finished day gets **two** lists, one over every request, one without the owner's | exact for days made from now on |
| live feed | `own` in each line of the ring | hidden in the page |

*What is not exact.* Telling apart happens at reading time with the addresses known then (a device that signs in a minute after its first request is counted as foreign for that minute; an address that stops being the owner's keeps its old flags). **What was counted before the change is "not own"** (it could not be told apart): the file records when the telling apart began (`meta.own_since`), and the page shows a notice when the chosen period reaches back before it. Old top lists count for both views. The switch is a person setting (`stats.hideOwn`, on by default, follows the person to every device); the API takes `hideOwn=true|false`.

*The change of the file's shape* is made once when the file is opened (`StatsStore.Upgrade`, one transaction): `requests` gets the column; `hourly`, `daily` and `daily_top` are made again with the new key and filled from the old ones (a column of a primary key cannot be added in place). A file of the new shape is left alone; tested with a file of the old one.

### Pages (the six entries of the navigation; only these four have content in milestone 1)

The base's look is being reworked; the pages below are described by content and by the parts of the catalogue (`shell()`, `field()`, `openDialog()`, `toast()`, `emptyState()`, `icon()`), and drawn only after the sync of the new base.

| Entry | Content in milestone 1 |
|---|---|
| **Overview** | One status line: proxy answers or not, the live revision and when it was applied, "N changes not applied" with a button to the preview, the red banner for an unknown or failed state, the certificates that need attention (warning/critical), the last 5 history rows. Phone: one column of cards. |
| **Routes** | A capsule group filter (All / Protected / Off) and a floating action bar ("2 changes · Apply") from the new kit. The list grouped by domain, as tile rows with chips: host + path, kind icon and one-line target, certificate state chip, enabled switch, "pending" mark on rows that differ from live. Add/edit in a dialog (a sheet on the phone): domain, label, path prefix, kind with its fields, certificate source. The **preview and apply** page is reached from here and from the Overview: plain-words changes, warnings, JSON diff under "details", one **Apply** button, then the result with its steps. |
| **Domains and certificates** | Domains with plan, challenge and provider; add/edit in a dialog; DNS provider add/test inside the same page (a dialog). Below: **the one list of all certificates**: name, covers, issuer, expires (date and "in 19 days"), state chip (ok, warning at 21 days, critical at 7, missing, error), the live probe's time. A banner on every page when any certificate is warning or critical. "Check now" button. |
| **History** (not an entry of its own) | A section at the bottom of Routes, "Applied changes", with "Back to this one" per row and a detail dialog (steps, error, diff). |
| Access, Protection, Statistics | **Left out of the navigation until their milestone**, so it never shows a page that does nothing (SCOPE rule 6). |
| Person menu | settings (the proxy address settings, ACME email, staging, warning days), the base's own entries. |
| Import | a dialog on the Routes page (administrator): connection string, dry run result, "Import". Removed from the interface after the switch. |

### Endpoints (all under `/api`, behind the guard, SEC-03/04; reads for any role, writes `.RequireRole("admin")`)

```
GET    /api/domains                      POST /api/domains                 PUT|DELETE /api/domains/{id}
GET    /api/dns-providers                POST /api/dns-providers           PUT|DELETE /api/dns-providers/{id}      POST /api/dns-providers/{id}/test
GET    /api/routes?domain=&cursor=       POST /api/routes                  PUT|DELETE /api/routes/{id}
GET    /api/proxy/status                 (live revision, draft count, banner state)
POST   /api/proxy/preview                (builds, no side effect; returns changes, warnings, diff)
POST   /api/proxy/apply                  (the steps of section 2; returns the revision with its steps)
GET    /api/revisions?cursor=            GET /api/revisions/{id}           POST /api/revisions/{id}/back-to
GET    /api/certificates                 POST /api/certificates/check
POST   /api/import/preview               POST /api/import/run
```

Lists come in pages by cursor (LIST-01); every body goes through a `Validator` (FORM-02); every failure is a `Result`/`Error` with a code, each with a German and an English text (I18N-02). `apply` has no body: it applies what the preview showed (`preview` returns the digest, `apply` takes it as `expect`, and refuses with `changed_since_preview` when the data moved in between).

### Migrations

`002_proxy_core.sql` (providers, domains, routes), `003_revisions.sql` (revisions, steps, proxy_state), `004_certificate_checks.sql`, `005_import_map.sql`. The example's `001_items.sql` stays applied history; the example feature in `src/Caddy/Items/` is removed with its own migration `006_drop_items.sql` (an applied script is never edited, DATA-02). Settings via `SettingRule`s listed in section 1.

### Tests: only what protects or is pure logic (TEST-01)

0. **Custom check** (pure parts, Caddy's adapter replaced by recorded answers): a text that closes the block, opens a second site, sets global options or any other key outside the inner handler list (server `logs`, `tls_connection_policies`, `automatic_https`, a second listener), uses `import`, `{$X}`, `{$X:default}`, `{env.X}` or `{file.X}`, names a module or a matcher off the list at any depth (inside `subroute`, `handle_response`), uses a unix-socket upstream or a transport other than `http`, is refused; a plain `reverse_proxy` and `header` text passes and embeds as data; the embedded handlers cannot change the route's own match.
1. `ConfigBuilder`: same data gives the same bytes and digest; each route kind; path prefix; each certificate rule (inherit/wildcard/own, apex, nested wildcard label); a name the data does not own is refused; the `admin` block is always present; no value from a field can leave its JSON node (a host with quotes, braces or a newline is refused by the validator and cannot change the structure); secrets never appear in the config or in the revision data.
2. The validator rules of section 2 step 1 (host, path, upstream, redirect target, wildcard label, unique target), each with its error code.
3. `LineDiff`/plain-words change list on small inputs.
4. **The apply state machine** against a fake gateway that can fail at each step: rejected load leaves live untouched; verify failure rolls back; rollback failure ends `failed`; unknown outcome ends `unknown` and the next apply re-reads; two applies at once run one (advisory lock); a stale preview digest is refused; drift is detected.
5. Certificate state from `not_after` and the thresholds (pure).
6. The secrets: stored only encrypted, never returned, never in a log line, the written secret file has mode 0440 in the shared group and appears by rename; a changed secret leads to a forced load.
7. HTTP: every new endpoint needs a session and the role it declares (the existing `Every endpoint … declares the role it needs` pattern).
8. The import mapping on the fixture (each row type, idempotent second run, skipped kinds in the report, no secrets read).

No test for how a page looks.

### How it is verified by running (TEST-02)

`docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build`, then in the browser pane at 375 px and wide, light and dark:

1. Fresh setup, sign in. Add a DNS provider (pointed at the fake provider), test it. Add a domain `example.com` with the wildcard plan; preview shows the plain-words list and the JSON; apply; the revision shows all steps green and "certificate pending" turns to ok (issued by the internal CA).
2. Add one route of each kind with `stub-upstream`; apply; `curl --resolve` against `127.0.0.1:18443` shows the stub's answer, the redirect with its `Location`, the fixed answer.
3. **Break it on purpose, three ways:** a route to a port the validator accepts but a module config Caddy refuses (a deleted secret file): "not applied, Caddy said …", the old routes still answer. A route whose TLS probe cannot succeed (the test Caddy's listener is made to refuse the new host by a test hook): rolled back, old routes still answer, history says why. Stop the app mid-apply (kill after load): Caddy still serves; on start the app reconciles from `GET /config/`.
4. Change a route, apply, go "back to this one", check the proxy follows.
5. Certificates page: the warning thresholds are checked by making the internal CA issue a short-lived certificate (a test setting of the dev CA) and looking at the banner.
6. Import: the fixture, dry run, run, second run changes nothing, `compare-routes.sh` shows no differences on the fixture.
7. `docker compose down` of the app only: the test Caddy keeps answering.

**Not verified by this setup** (to be said at every milestone-1 hand-over): a real certificate order at a real authority with a real DNS provider; behaviour of the real proxy's existing hand-written config; the real hub's sign-in (not used in milestone 1).

## What is taken from the old app, and what is left

**Taken (ideas):** routes as data with an immutable revision and a history; preview and diff before apply; one apply at a time; the old rule that a wildcard covers one label only and that a nested wildcard route needs its own plan (its wildcard notes); safe return paths for the sign-in redirect; the block list file written atomically and parsed back; the idea that the proxy fails closed for protected routes; the log reader's good parts (a persisted byte position written in the same transaction as the data, complete lines only, a pooled buffer, a line-length cap, rotation detection by the head of the file); secrets for the DNS module as files named by `{env.NAME}`; an import that is idempotent and starts as a dry run.

**Taken (code), only where clearly better to keep:** the two Go modules unchanged (MIT notice kept in `NOTICE`); nothing of the .NET code, which is Razor Pages, EF Core and a different base, and which the owner's complaints are about. Small pieces I may re-type rather than copy (the safe return path check, the TXT-record matching of the module are already Go and kept).

**Left behind, and why (the owner's four complaints):**

| Complaint | Left behind | Instead |
|---|---|---|
| Look and phone | Razor Pages UI, its own design system and about 35 pages | the base's shell and look, phone first, six entries |
| Own sign-in | its own users, per-group portal accounts and cookies, own second factor, own login protection | the base's accounts and hub sign-in; one gate cookie per host with a ticket from `A` |
| Too much | write modes (disabled/shadow/active), custom text pasted into a block (kept as a route kind, but embedded as checked data), static-site route kind, health checks and their pages, notifications and channels, jobs page, backup page, cut-over page, performance page, setup wizard, a "migration" project for a still older SQLite database | not built (the scope's out-of-scope list); mini-sites go to `pages` |
| Load and reliability | every request as rows, partitions, sessions and page loads; a worker every second; outside address lookups; a live log polling the database; an apply by text file plus `caddy` exec plus reload plus validate three times; a rollback that restores a file | counters per hour, a bounded reader every 10 s, live log from the file only; one admin API call that validates itself, a verify with a canary, a stored config to roll back to |

## 9. Milestone 3: DNS records and DDNS (design; nothing built)

Status: written while milestone 3 waits for the go. Marked **[unconfirmed]** is everything about the provider's API that I know from the module's code in the old repository (read in its code) or from memory of its documentation, and have **not** seen answer. The provider's documentation could not be read from here; it is confirmed against the fake provider first and, with the owner's yes, against the real account (a read-only call) before the milestone is called done.

### What the app does itself (the module cannot)

Caddy's DNS module only appends and deletes the TXT records of an ACME challenge (section 5). Listing and changing other records is the app's own HTTP client (`DnsProviderClient`, one class, the only code that talks to a provider). The calls, as the old app's adapter and the module use them (read in their code):

| Call | Use | Notes |
|---|---|---|
| `login` (customer number, API key, API password) | one session per operation | returns a session id; the secret comes from `SecretBox`, never from a log or an answer |
| `infoDnsZone` | the zone's TTL and serial **[unconfirmed: that it returns the TTL, the field names]** | needed to show TTL and to refuse a record that the provider would rewrite |
| `infoDnsRecords` | **list**: id, hostname (`@` = apex), type, priority, destination | the live state; nothing is stored |
| `updateDnsRecords` (a record set) | **change**: a record with its `id` is changed, a record without is created, `deleterecord=true` deletes | **[unconfirmed: that one call is atomic or in what order its parts apply; whether it returns the whole new set]** |
| `logout` | always, also after an error | |

Rules for every call: `https` only, no redirects, a 10 s timeout, answers read up to 1 MiB, one operation per provider at a time (a lock in the app, shared with the DDNS jobs), the session never reused across operations (no session state to lose). A `status` other than success is an error with the provider's short message kept out of the interface (a code, as for the import) and in the history. **[unconfirmed: rate limits, session lifetime, the error codes, behaviour when an IP restriction of the account is on.]** The provider's `endpoint` rules of milestone 2 apply (a changed address needs the secrets again; `http` only in development).

### Which records 1.0 edits

Records are **read live** per domain (no cache table, section 1), shown as tile rows grouped by name. Edited: **A, AAAA, CNAME, TXT**. Shown read-only: MX, SRV, CAA, NS, TLSA and anything else (changing them is possible at the provider; a mistake there is rarely something this app can undo). Hidden and never touched: `_acme-challenge` records (the module's) and the provider's own NS/SOA. Rules checked before anything is sent (pure, tested): a name is a valid label of the domain; no CNAME next to another record of the same name and none at the apex; an A needs an IPv4 and an AAAA an IPv6 address; a TXT is at most 255 characters per string and 4096 in all; no duplicate of an existing record; no change of a record that the DDNS job owns (it is shown with a "kept up to date by a job" mark; the job's name and type are its own). TTL is the zone's, not per record **[unconfirmed]**, so it is shown and not edited.

### Preview, confirm, verify, undo (a wrong record takes a site off the net)

A change is a **change set**: records to create, change, delete, built in the browser's form and sent as one request. The flow mirrors the apply of section 2:

1. **Preview** (no side effect): the app reads the live records, applies the change set in memory, runs the rules above, and answers with the plain-words list ("A record of `app.example.com` changes from `192.0.2.10` to `192.0.2.20`"), the before and after of each record, and a **digest of the live record set** (`expect`).
2. **Impact warnings**, from what the app knows: a name that carries a **route** of this app (an A/AAAA that changes or goes, a CNAME that appears) says "this name is served by route X"; an A/AAAA that would point away from the address the DDNS job last set (or from the public address the app sees) says "this does not point to this proxy any more"; a deleted record whose name has a route needs the name typed to confirm (the one place where a typed confirmation is asked); the apex or `*` changed asks for the same.
3. **Apply**: refused with `changed_since_preview` when the provider's set no longer matches the digest (someone changed it elsewhere); otherwise one `updateDnsRecords`; then **read back** and compare with the expected set. A difference is reported as "partly applied" with the records that differ (the call may not be atomic **[unconfirmed]**), never as success.
4. **History**: every change set is stored (`dns_changes`: actor, time, provider, domain, before, after, result, and `undone_by`), without secrets. **"Undo"** builds the reverse change set from the stored before/after and goes through the same preview, so an undo is as safe as a change. Records are never deleted by a job or in bulk: one delete per confirmed change set only.
5. A provider that is not reachable or a domain whose zone is not in the account answers with a code, and nothing is sent.

Propagation is the provider's and the resolvers' business (a changed record may take minutes); the page says so and offers no "wait until it has spread".

### DDNS: how the job finds the address

A job (table `ddns_jobs`, section 1) keeps one name (A or AAAA, v4 and v6 are separate jobs) on the current public address.

- **Finding the address.** The app asks **two independent HTTPS services** for the address as seen from outside (defaults, as the old app had them, read in its code: `api.ipify.org` and `ipv4.icanhazip.com`; for IPv6 `api64.ipify.org` and `ipv6.icanhazip.com`). The list is a setting (`ddns.services`), https only, no redirects, a 5 s timeout, the answer limited to 64 bytes and parsed **only** as an IP address. Another method (asking the router, a local interface) is **not** in 1.0 (IDEAS.md): a container behind NAT cannot see its own public address, and a service that is asked gives the address the world sees. **[unconfirmed: that these services keep answering and do not rate-limit a call every few minutes; the list is a setting so that it can be changed without a release.]**
- **Plausibility.** The address must be a global unicast address: not private (10/8, 172.16/12, 192.168/16), loopback, link-local, CGNAT (100.64/10), documentation, multicast or unspecified; for IPv6 not ULA, link-local, loopback, multicast, documentation. **Both services must agree.** One answer, a disagreement or an implausible one means "uncertain": **nothing is changed**, the job keeps the last good value, the status says "address uncertain" with the two answers, and the next run tries again.
- **Confirmed change.** A new address that differs from the last set one is **seen twice, at least 60 seconds apart,** before it is written (the first time a job runs it is written at once, after the preview below). This keeps a hiccup of a service from changing a live name.
- **Too many changes.** More than **6 changes per hour** for one job is "flapping": the job stops writing, keeps the last value, and shows a warning on the Domains page and the Overview ("the address changes too often: check the line or the services"); the owner resumes it by hand. A name's record is therefore never rewritten in a loop.
- **What is written.** Only the one record the job names (hostname and type), changed by its `id`; a record that is missing is **created only at the job's first run, shown in the job's preview and confirmed**; a record that the job finds with another value than `last_value` (someone changed it) is **overwritten only if the owner chose "keep this name on my address"** when making the job, otherwise the job stops with "changed elsewhere". Each write is read back.
- **Interval and back-off.** Default **5 minutes**, at least **60 seconds** (the table's check), with up to 10 % jitter. The provider is called only when the address differs from `last_value` or once a day to verify the record, so a steady address costs two small GETs per interval and no provider call. On an error the next try is after 1, 2, 4 … up to 60 minutes (reset by a success); an error of the account (login refused) stops the job with a message instead of retrying forever. One provider operation at a time, shared with the record changes above. The loop is one background service that sleeps until the nearest due job (no polling of the database), within the budget of section 6 (nothing runs per request).
- **The job's preview and history** are the record change's (a job is a repeated change set of one record): its writes appear in `dns_changes` with actor "ddns", so "what changed my record and when" is answered in one place.

### "Test connection"

Today (milestone 1) it proves that **login and logout work with the stored secret** at the configured address. In milestone 3 it also proves, per domain that uses the provider, that the **zone is in this account and can be read** (`infoDnsRecords` answers) and says how many records it holds. It does **not** prove that the account may **write** (that would need a write). A separate, explicit **"Test writing"** (a button with a confirmation) creates and deletes one TXT record `_caddy-write-test` and reads back after each step; if the delete fails it says which record is left. Neither test is run by itself, and no test touches any other record.

### What is tested where

- **Pure, unit-tested:** the record rules, the change-set builder and the plain-words list, the impact warnings, the address plausibility and agreement rules, the confirmation of a change (seen twice), the flapping limit, the back-off schedule, the read-back comparison, the reverse change set of an undo.
- **Against the fake provider only** (it grows from login/logout to a small in-memory zone: `infoDnsZone`, `infoDnsRecords`, `updateDnsRecords` with ids and `deleterecord`, a session that expires, a wrong key, a rate-limit answer, a call that applies half and fails): the client, the preview and apply flow, the read-back, a changed-elsewhere refusal, the DDNS job end to end with a fake address service (two stubs that can agree, disagree, answer garbage or flap), the history and the undo. This proves **our** side of the contract, not that the provider behaves like the fake.
- **Not verifiable on this machine and said at every hand-over:** the provider's real behaviour (everything marked [unconfirmed] above), real propagation, the real address services, a real change of public address. Before the switch (milestone 6) one read-only call against the real account is made with the owner's yes (`infoDnsRecords` of one zone), and the first real write is a single confirmed record change by the owner himself.

### Data, endpoints, pages

- **Tables:** `dns_changes` (id, at, actor, provider_id, domain_id, before jsonb, after jsonb, result, error_code, undone_by); `ddns_jobs` gains `last_seen_value`, `last_seen_at` (the "seen twice" memory), `change_times timestamptz[]` (the last hour), `next_run_at`, `state` (`ok`, `uncertain`, `flapping`, `stopped`, `changed_elsewhere`) and `keep_on_my_address boolean`. Settings: `ddns.services` (https list), `ddns.defaultIntervalSeconds`.
- **Endpoints** (writes admin, SEC-03): `GET /api/dns/{domainId}/records`, `POST /api/dns/{domainId}/preview`, `POST /api/dns/{domainId}/apply` (with `expect`), `GET /api/dns/changes`, `POST /api/dns/changes/{id}/undo-preview` and `/undo`, `GET|POST|PUT|DELETE /api/ddns-jobs`, `POST /api/ddns-jobs/{id}/resume`, `POST /api/dns-providers/{id}/test-write`.
- **Pages:** no new entry in the navigation. On **Domains and certificates** each domain gets a "Records" section (tile rows, edit in a dialog, the preview and confirm as a second step of the same dialog, a history link) and a "Kept up to date" section for its jobs; the Overview shows a job in trouble like a certificate in trouble.

### Open points for the orchestrator

1. **Writing to the real account for the first time** (the one confirmed record by the owner) and the **read-only call** against it: both need the owner's yes; proposed as above.
2. **The two address services** are third parties that see the proxy's address. *Proposal:* the two defaults, a setting to change them; a self-hosted echo endpoint on the proxy itself is an idea (IDEAS.md).
3. **Typed confirmation** for the delete of a name that carries a route: *proposal:* yes, it is the one place.
4. **Record kinds:** A, AAAA, CNAME, TXT editable, the rest read-only. *Proposal:* as written; MX would be next if the owner needs it.

## 10. Milestone 4: protection (design)

The guard module stays **unchanged** (section 5). What this milestone adds is the app's side of it: the guard in the configuration, the block list file, the owner's allow-list, a small rating of what hits the proxy, and one page.

### The guard in the configuration

One handler `caddy_ui_guard` as the **first route of the main server** (no matcher, not terminal), so every request on every host passes it before anything else. Its values come from settings (`guard.enabled` default on, `guard.requests` 300, `guard.window` 1m, `guard.burst` 60, `guard.block` 15m, `guard.trustedProxy` []), plus `allowlist` = the owner's allow-list (below), `blocklist_file` and `event_log` in a **new shared volume** `guard` (`/run/caddy/guard/` in both containers, the same fixed numbers as the other shared folders: setgid, group 1900). A change of these values is a configuration change and goes through the normal apply (preview, verify, rollback). **The block list needs no apply**: the module re-reads its file when the file's modification time changes (it looks at most every 2 seconds).

*What the unchanged module does by itself, said plainly:* besides the file it limits by a token bucket and, **after 3 violations in a row, blocks that address in its memory** for `block` (and for 1 hour after 6, 24 hours after 10: hard-coded). That is the limiter's own escalation, not this app's automatic block; it cannot be switched off by configuration and cannot be released from the app (a restart of the proxy forgets it, the allow-list exempts). The app **shows** it (the event `blocked` with the reason "temporarily blocked after repeated rate-limit violations" in "what was limited today") and says that it is the limiter's. The 429 answers carry `Retry-After`; a block-list entry answers 403 with `Retry-After`.

### Blocks

Table `blocks` (section 1, with `rule` and `note` added): address, reason, source (`manual`, `auto`, `import`), created, **expires (never null)**, released, actor. By hand: an address (exact; networks are not supported by the module), a reason (required), a duration (minutes to 365 days) **or for ever** (the owner, 2026-11-29: such a block ends on 9999-12-31, so `expires` stays never null and the guard's file needs nothing new; it lasts until it is released). Release is one tap; the list shows active blocks first with why and until when, imported ones marked ("from the old app"), then the released and expired ones for 90 days (the retention of section 6: an address is personal data). The old app's active exact-address blocks are imported (an old block without an expiry gets 30 days; networks are listed as not supported).

**The file** (`blocklist.txt`, the module's format, read in its code: `address|RFC 3339 expiry|reason`, one exact address per line): rewritten from the table whenever a block is made, released or expires and at most once a minute for expiries; written to a temp file in the same folder, flushed to disk, renamed over the old one, the folder flushed, then **parsed back** with the module's own rules and compared with what was meant; a mismatch is an error shown on the page and the previous file is kept. Lines for an address in the allow-list or in the trusted list are never written. An expired line is also ignored by the module, so a missed rewrite never keeps a block longer than its end. **Always lines (1.0, the owner's report of 2026-11-30):** after the blocks, every exception (the trusted list) and every address of the owner (an administrator seen in 30 days, a DDNS address; IPv6 as its /64) gets a line `key|always`; the module lets such a client through before its bans and its rate limiter, so an exception or a signed-in device is never slowed down. Before, only the settings' allow-list reached the limiter, and the owner was stopped by it while using JulOS from an address in the exceptions. A new exception is written at once, a new owner address within a minute (the tick compares the owner's keys), at most 2,000 lines. A module older than 1.0 skips the lines (their second part is no time), so the app can go first.

**Never block the owner.** (1) `protection.allowlist`: the owner's own addresses and networks (settings, validated as addresses or CIDR). It goes into the guard's `allowlist` (never limited, never blocked) and into the app: a manual block of an allow-listed address is refused. (2) The address the **current session** comes from (the base's client address, as the trusted proxies say) can never be blocked: the request is refused with a clear message ("this is the address you are using now"). (3) A small `trusted` list ("never block this address again"): filled by one tap on an automatic block or a suggestion; it is **app-side only** (no apply): the app never writes a block for it and the rating skips it. It does not exempt the address from the limiter (only the allow-list does, because that is the module's configuration). Both lists are shown on the page.

### Own addresses and unknown sign-ins (the owner's answers of 2026-12-04, point 1)

**Two kinds of own address.** (a) The **fixed list**: table `fixed_addresses` (`key` primary, an address or an IPv6 /64 as `AddressRules.PrefixKey` writes it; `note`; `created_at`; at most 100), which the owner edits on the Protection tab "Unbekannte Anmeldungen" (a card with the list, a remove button per row, and an add page). Together with the exceptions (`block_trusted`) and the settings' allow-list it is **never blocked and never rate-limited**: `BlockService.ProtectedReasonAsync` refuses a block for it (`block.fixed`), the file writes `key|always`. (b) The **learned** addresses (`owner_addresses`: an administrator seen in 30 days, the DDNS addresses) are **only never rate-limited**: they can be blocked, and the file writes `key|nolimit` for them (unless the key is already `always`).

**The guard.** A new line kind `key|nolimit`: the module still asks the bans first (a banned address is refused, 403), and then skips the token bucket and the temporary block of the limiter. `always` keeps passing before the bans. A guard that does not know the kind skips the line (its second part is no time): the app can go first. A key that is both is `always`.

**What is seen.** Table `seen_signins` (`host` + `key` primary; `host` is the app's own host or the protected host the gate let the person in at; `address` as seen; `first_seen`, `last_seen`, `count`; `dismissed`; at most 500 rows, rows older than 90 days go with the daily clean-up). `SignIns.NoteAsync` is called from the base's person-request hook (an administrator's request to Caddy, host `caddy`) and from the gate's accept (the protected host); each (host, key) is written at most every 10 minutes from memory, so `count` counts those windows of activity, not requests. An address on the fixed list is never written. The tab lists the rows that are not dismissed and not on the list now: host, address, country, first and last seen, count, and a suggestion: **"looks like your network"** when the address shares a prefix (IPv4 /24, IPv6 /48) with a listed address, else none. Two actions per row: **"Meins"** (adds the key to the fixed list, which writes the file at once) and **"Sperren"** (a normal manual block of the usual length, the row is dismissed). Nothing is blocked by itself.

**Services** (`Service/Protection/`): `ReadSignIns` (`Op.Read`, `[Tool]`, request's connection: rows and the fixed list in one batch), `MarkOwn`, `BlockSignIn`, `AddFixed`, `RemoveFixed` (`Op.Execute` over the block service, `[NoTool]`, dangerous: they change who is blocked). The block service writes the file after each change.

### The rating

A **pure function** `ProtectionRules.Evaluate(window, thresholds) -> hits`, over what a small bounded **access-log tail reader** counts per client **in memory only**, in per-minute buckets of the last 15 minutes: requests, answers 404, answers 401 or 403, hits on scanner paths, and the user-agent class. (The log reader of milestone 5 does not exist yet; this reader is the first piece of it, with the same limits: wake every 10 s, a look at the file's length first, at most 8 MiB per cycle, lines up to 64 KiB, complete lines only, a position kept in `log_checkpoints` with the hash of the file's first 4 KiB, memory bounded by 10,000 clients, the rest counted as "other"; milestone 5 extends it, it does not replace it.) **Nothing per client is stored** by the rating; what is stored is a block (with its reason), a security event (90 days), and the trusted list. The reader never reads a request body (the log has none).

Four named rules, each alone testable, each with a switch and thresholds in the settings (defaults in brackets; the lowest values the setting accepts are bounded so that **no rule can fire on a single request**):

| Rule | Fires when, within the window | Defaults (minimum accepted) |
|---|---|---|
| `rate` | the average per minute over the last N minutes reaches P requests (a sustained flood below the limiter's own burst) | P 400 (60), N 3 (2) |
| `errors` | at least M requests and a share of S percent or more of them were 404, 401 or 403 | M 40 (20), S 80 (50) |
| `scanner` | H requests hit paths on the scanner list (`/.env`, `/.git/`, `/wp-login.php`, `/wp-admin`, `/xmlrpc.php`, `/phpmyadmin`, `/cgi-bin/`, `/vendor/phpunit`, `/etc/passwd`, `..%2f`, and a list the owner may extend) | H 5 (3) |
| `agent` | at least M requests came with an **empty** user agent or one of a short list of known attack tools (`sqlmap`, `nikto`, `masscan`, `zgrab`, `nmap`, `acunetix`, `dirbuster`, `gobuster`, `wpscan`); ordinary scripting clients such as curl are **not** on it | M 20 (10) |

Each hit says the rule, the numbers ("92 % of 130 requests were 404, 401 or 403 in 15 minutes") and the address. No outside lookup, no learning, no score: a rule fires or it does not.

**Each rule chooses its action** (`protection.<rule>.action`, "suggest" by default, or "block", and `protection.<rule>.blockMinutes`, default 15, at most 1440; the rules are rate, errors, scanner, agent; the limiter of the guard is not one of them and always refuses with 429). **Suggest:** the rating still runs and the page shows the rule's hits as **suggestions** (one tap, by hand, as a manual block with the rule as its reason). **Block:** a hit creates a block with source `auto`, the rule and the numbers as reason, and the rule's own length; a second hit of the same address while blocked changes nothing; an address that is allow-listed, trusted, a front proxy or the owner's current one is skipped; at most 20 new blocks per run and 500 active automatic ones. Migration 015 moved the old switch (`protection.auto.enabled`) and length into every rule. Every automatic block is listed with "Release" and "Never block this address again" (release + trusted).

### What this milestone must not do

Read request bodies (the log has none); store more per client than section 6 allows (counters live in memory for 15 minutes; blocks and events are kept 90 days after they end, then deleted by the daily clean-up); slow a request down (the rating works from the log after the fact; the guard module is the only thing in the request path and is unchanged); block on one request (every rule has a minimum count above one; an automatic block needs a rule, never a single answer).

### Pages and endpoints

The navigation gets the fourth entry **Protection** (it has content now). One page, phone first: *what was limited today* (counts of limited requests and of limiter blocks, the latest events with address, host and reason), *blocks* (active first, with why and until when; add a block in a dialog; release; imported marked), *suggestions* or *automatic blocks* depending on the switch, *the rules* (four tiles with a switch and their numbers), *my addresses* (allow-list and trusted). Endpoints (writes admin): `GET /api/protection`, `GET|POST /api/blocks`, `DELETE /api/blocks/{id}`, `POST /api/blocks/{id}/trust`, `GET|POST|DELETE /api/protection/trusted`, `GET /api/protection/events`; settings through the existing instance-settings endpoints.

### Tests and proof

Pure and unit-tested: each rule alone with its boundaries, the window (old buckets fall out), the scanner and agent lists, the thresholds' minimums, the block-list file (format, escaping of the reason, atomic write, parse back, expiry, allow-list and trusted lines left out), the rule "cannot block yourself or an allow-listed address", the automatic block (off: none; on: length and cap, skip lists), the tail reader (partial line, rotation, line too long, per-cycle limit). **By running against the test Caddy** (`dev/smoke-protection.sh`): a blocked address gets 403 with `Retry-After` and passes again within the file's reload after release; the limiter answers 429 with `Retry-After` (with a deliberately low limit); an allow-listed address is never limited or blocked; with the app stopped the last block list keeps working; the automatic rules, once switched on, block a scanner made of a few requests to scanner paths and leave an ordinary client alone.

## 11. Milestone 7: routes asked for by an app of the family (the contract, and how it is built)

Written so that `pages` can build its client against a stand-in now. Everything here is the contract; how the app builds it inside is left to milestone 7. **Not built.** Nothing in this section changes version 1.0.

### One door, one key per app

The paths live under one own door of the base (SEC-07): `ApiDoor` prefix **`/api/apps/v1`**, declared in `BaseAppOptions.Doors` next to the gate's door. The door never reads the session cookie and asks for no `X-Base` header or Origin; the check is the key. The key is sent as `Authorization: Bearer <key>`. A key is made when the owner connects an app (page "Apps", administrator only), is shown **once**, is 256 random bits with a visible id (`cdy_<id>_<secret>`), is stored only as a SHA-256 hash and compared in constant time, and can be rotated or switched off by the owner at any time. A wrong, missing or switched-off key answers `401` with no body that says which. One key belongs to one app and one grant.

### The grant (what the owner decides once)

A grant is made by the owner for one app and holds every limit; **the app can ask for nothing outside it**: (1) the **domains** it may use (a list of the app's own domain rows), (2) a **list of name patterns** for the part before the domain: each is an exact label (e.g. `preview`) or a label with at most one `*` (e.g. `site-*`); never the apex, never a wildcard host. **A `*` stands for one non-empty label without dots** (`site-*` matches `site-a`, not `site-` and not `site-a.b`). A bare `*` is allowed only when the owner ticks it knowingly, with the warning "this app may take any free name on this domain"; even then it never covers a name that is already **taken** (a route made by hand or by another app, or a name covered by one of the owner's wildcard routes), nor a label on the owner's **reserved list** (a setting; the app's own host and the hub's are on it by default). A host belongs to the **longest matching domain** of the grant, (3) the **upstream**, fixed in the grant: the app's own address (host and port, plain or TLS), (4) **public or protected, one of the two** (never "either"; an app that needs both has two grants), and for protected the access group that guards it, (5) a **maximum number** of routes the app may hold at once, (6) on or off. The app never sends an upstream, a kind, a path, a certificate choice or a group: only the two things below. Every route made through a grant is a normal route of kind `proxy` with the grant's upstream, the grant's certificate rule (the domain's own plan) and the grant as `made_by`.

### What an app sends and receives

| Call | Body | Meaning |
|---|---|---|
| `PUT /api/apps/v1/routes/{host}` | `{ "protected": false }` | Ask for this host (full name, lower case) with this protection. **Idempotent by host**: the same host with the same protection changes nothing and answers the current state; a changed `protected` is a change. |
| `GET /api/apps/v1/routes/{host}` | | The state of this host, as far as this app made it (another app's or the owner's host answers `404`). |
| `GET /api/apps/v1/routes` | | Every route this app holds, with state, and its refused asks: `{ "items": [ <answer>, … ] }`, each item the same shape as the answer of one host below (an empty list is `{ "items": [] }`). |
| `GET /api/apps/v1/grant` | | The public part of this app's own grant: domains, patterns, the mode (public or protected), the maximum and how many are in use. Nothing about other apps or routes. It also serves as "test connection". |
| `DELETE /api/apps/v1/routes/{host}` | | The app does not need it any more. Idempotent: deleting a host that is gone answers `204`. |

Body limit 1 KiB. An answer is JSON: `{ "host", "protected", "state", "reason", "since", "certificate": { "state", "notAfter" } }`, `reason` only with `refused`. HTTP status: `200` the state is returned (also for a refused ask: the refusal is an answer, not an error), `201` first time asked, `202` while a removal is pending, `204` after a delete, `400` a body or host that is not valid, `401` key, `404` not this app's host, `429` rate limit (below).

**The `Host` header:** a route made for an app always passes the visitor's original `Host` to the grant's upstream, whatever the default of the route kind is (`pages` answers 404 otherwise).

**No automatic re-ask:** after `refused` or `removed_by_owner` the proxy expects nothing; the app asks again only when its owner says so.

**States:** `asked` (accepted by the limits, not live yet: waiting for the apply, which runs at once and coalesces asks of a few seconds into one apply), `cert_pending` (the route is live, the certificate is not there yet; the host answers with the proxy's default certificate until it is), `active` (route live and certificate valid), `refused` (not made; `reason` says why and the app must not retry without changing something), `removing` (delete accepted, not live yet). After the removal is live the host is `404`. The app **polls** `GET`; there are no callbacks.

**Reason codes** (stable, English, never free text): `not_in_grant` (a domain the grant does not list), `name_not_allowed` (the name fits no pattern of the grant, or is the apex or a wildcard), `name_unavailable` (the name is taken by a route of the owner or of another app, is covered by the owner's wildcard, or is on the reserved list: **one answer for all three**, so a key cannot be used to map the owner's host names), `invalid_host`, `mode_not_allowed` (public or protected is not what the grant allows), `limit_reached` (the maximum number, or the daily number of new names), `grant_disabled`, `domain_disabled`, `removed_by_owner` (the owner deleted the route), `apply_failed` (the proxy refused or rolled back; the owner sees the details, the app only this code), `blocked_by_drift` (the live proxy differs from the last applied state, so nothing is applied automatically; the ask stays `asked` until the owner acts and shows the owner a banner; the code is returned together with the state `asked`, so the app can say "waiting for the proxy's owner").

### The owner's draft is never applied along

The owner's unapplied changes ("3 changes not applied") stay unapplied. An apply caused by an app is built from **the live revision's own data, settings and providers plus the changes of apps only**: every revision stores a snapshot of the settings and providers it was built with (not only the routes and domains), and an app's apply takes that snapshot, never today's tables, so it can never carry the owner's unapplied work (a changed setting, a new provider, an edited domain). It uses the same mechanism as "back to this revision" (an explicit snapshot instead of the tables). It goes through every step of an apply (lock, read live, build, secrets, verify, rollback) and into one revision. A route made by an app is written to the tables as live data and does not count as a pending change for the owner; the owner's next apply includes it like any other route. If the owner's draft edits the domain row of an app's route, the app's apply uses the live row. If the live proxy has drifted, nothing is applied (see `blocked_by_drift`).

### Limits and the rate limit

**At most one app-triggered apply per minute** (asks of that minute are coalesced into it; an ask that arrives while one runs waits for the next), **a daily cap of new names per grant** (`new_names_per_day`, default 20), and **certificate orders are capped**: a grant on a domain with the wildcard plan needs no order per name; a grant on a domain with single certificates may create at most 5 new certificate orders a day (the same number is counted against the certificate authority's rate limits). Beyond a cap an ask is `refused` with `limit_reached`.

**The door is not reachable from outside:** the proxy answers `404` for `/api/apps` and `/api/apps/*` on every host whose route leads to this app itself (the address `gate.appUpstream`, `app:8080`; first routes of the main server, before any route of the owner), as it does for `/api/gate/*` on every host. Other hosts pass `/api/apps/*` through to their upstream (the hub serves that path itself). Apps call this app over the internal network (`app:8080`), never through the proxy.


Per key: **30 requests per minute** and **10 changes per minute** (a change is a `PUT` that creates or changes, or a `DELETE` that removes); more answers `429` with `Retry-After`. Over the app's maximum number of routes: `refused` with `limit_reached`. **The preview host** of `pages` is an ordinary ask (public, an exact label in the list) and counts towards the maximum. **`asked` and `removing` count towards the maximum** as well as live routes. A key that is wrong more than 10 times in a minute from one address is answered `429` for a minute without being checked again (the guard of the proxy sees the door like any other path). Everything the door does is bounded by the grant, so a stolen key can make at most the maximum number of routes of one pattern on the listed domains, all pointing at the app's own address.

### Revoking, rotating, auditing

Disabling a grant or revoking its key **removes its routes with an apply at once** (not at the owner's next apply); the routes stay listed as `refused` with `grant_disabled` until the owner deletes them. **Every call of the door is in the audit** (`app_audit`: time, key id, call, host, result), also the refused ones and the calls with a wrong key (by key id when it is known). **Key rotation has a short overlap:** the new key works at once, the previous one for ten more minutes, so an app can switch without a gap.

### How it shows to the owner

The route list marks the route "made by <app>" (a chip, filterable); its fields are read-only for the owner except "switch off" and "delete". A revision caused by an app has `kind = app`, the actor is the app (name and id, with "(app)" in the history), and its reason is generated: "asked for by pages: site-x.example.com (public)". It can be rolled back like any revision (the route goes away; the app sees `refused` with `removed_by_owner`). The owner's Overview shows the number of routes per app and any ask that waits. Disabling a grant switches its routes off at the next apply (they stay in the list, state `refused` / `grant_disabled`); it does not delete them.

### Data (for later)

One table `app_grants` (one key per grant) and `routes.made_by` as a foreign key to it, exactly as in section 1; `app_audit`; the owner's reserved list is a setting. `app_asks` is not needed: the state is read from the route row and the last apply.

### As built (milestone 7, decided 2026-11-27)

The owner's decisions: the apps get **a place of their own, "Apps", in the menu** (draft A: built like "Anbieter", a table of grants whose row folds open to the app's routes and its last calls, "+ App verbinden" in the bar at the bottom); `pages` gets a grant with **a bare `*` on `example.com`** ("jeder freie Name") plus the exact label `preview` on `pages.example.com`. Everything above stays the contract; this part says how it is built.

**One code for a name that is not free.** `name_unavailable` stays one code for "taken by the owner, taken by another app, covered by the owner's wildcard route, reserved" (so a key cannot map the owner's host names). `pages` maps it to its "name not free" line.

**Several domains, one list of patterns.** A grant lists domains (`app_grant_domains`) and one list of patterns that applies to each of them; a host belongs to the longest listed domain it ends with. A pattern never contains a dot: `preview` on the domain `pages.example.com` gives `preview.pages.example.com`; the label part of an ask (the host minus the domain) is exactly one label.

**Data (migration 019).**
- `app_grants`: `id`, `name` (the app's id, e.g. `pages`, unique), `label` (shown name), `upstream_host`, `upstream_port`, `upstream_tls`, `mode` (`public` or `protected`), `patterns text[]`, `any_name boolean` (the bare `*`, ticked knowingly), `max_routes` (default 20), `new_names_per_day` (default 20), `enabled`, `key_id` (the visible part), `key_hash` (SHA-256 of the whole key), `prev_key_hash` and `prev_key_until` (rotation overlap, 10 minutes), `created_at`, `updated_at`, `last_call_at`.
- `app_grant_domains (grant_id, domain_id)`, primary key both, `on delete cascade` from the grant, `restrict` from the domain (a domain a grant uses cannot be deleted until the grant lets go of it).
- `routes.made_by uuid references app_grants (id) on delete restrict` (null = by hand).
- `app_removed (grant_id, host, at)`: a route of an app that the owner deleted; `GET` of that host answers `refused` / `removed_by_owner` until the app asks for it again (a new `PUT` clears the row and is an ordinary ask).
- `app_audit (id, at, grant_id null, key_id, address, call, host, result)`, kept 90 days.
- `revisions.kind` also takes `app`; `revisions.settings jsonb` keeps the settings snapshot of every new revision (null for the old ones).
- The reserved list is the instance setting `apps.reserved` (a list of labels; default: the label of `gate.appUrl`'s host, `www`, `mail`); a reserved label is unavailable on every domain.

**The door.** `ApiDoor("/api/apps/v1")` next to the gate's door in `BaseAppOptions.Doors`, body limit 1 KiB. The check: `Authorization: Bearer cdy_<id>_<secret>`, the grant by `key_id`, SHA-256 compared in constant time with `key_hash` or, until `prev_key_until`, `prev_key_hash`. A switched-off grant still authenticates (so its routes answer `refused` / `grant_disabled`); a wrong or unknown key answers `401` without a body. Limits in memory per key: 30 requests and 10 changes per minute (`429` with `Retry-After`); per address more than 10 wrong keys in a minute answer `429` for a minute without being checked. Every call writes one `app_audit` row. The builder answers `404` for `/api/apps` and `/api/apps/*` on every public host (the same first routes as `/api/gate/*`), so the door is reached only on the internal network.

**The ask, a pure function.** `AppRules.Check(grant, host, protected, world)` returns ok or a reason code, where `world` holds the domains, every route host with its `made_by`, the owner's wildcard routes, the reserved list, the grant's routes in use (live, asked, removing) and today's new names. Order: `invalid_host` (not a lower-case name, has a port, a dot too many, the apex, a wildcard), `grant_disabled`, `not_in_grant`, `domain_disabled`, `mode_not_allowed`, `name_not_allowed` (no pattern and not `any_name`), `limit_reached` (the maximum, the daily new names, the certificate orders; only for a name the grant does not hold), `name_unavailable`. **`limit_reached` comes before `name_unavailable` (changed in the review):** a key at its limit must not be able to probe which names are taken. Tested as a table of cases.

**The apply of an app.** One background worker (`AppApplier`) takes asks and removals, waits 3 s to coalesce, and applies at most once a minute. It builds the data from **the live revision's `data` plus the app changes only** (added, changed and removed routes with `made_by`), the settings from **the live revision's `settings`**, and runs the ordinary `ApplyEngine` with `ApplyRequest(Snapshot, Settings, Kind = "app", ActorName = "<label> (App)")`. On success it writes the same app changes into the tables (so the owner's next apply keeps them and they never show as the owner's pending change). It does nothing and leaves the asks `asked` with `blocked_by_drift` when the live proxy has drifted, and also when the live revision has no settings snapshot yet (an old revision): the owner's next apply makes one. A failed apply marks the asks of that round `refused` / `apply_failed`. Switching a grant off or revoking its key removes its routes in the same way at once (they stay in the tables, switched off, shown as `refused` / `grant_disabled`).

**State of a host** (what `GET` answers): no route and a row in `app_removed` = `refused` / `removed_by_owner`; route in the tables but not in the live data = `asked` (or `removing` when the app deleted it and the removal is not live yet); live and enabled with a valid certificate for its name = `active`, without one yet = `cert_pending`; a route of a switched-off grant = `refused` / `grant_disabled`; a route the owner switched off = `refused` / `removed_by_owner`.

**What the owner sees.** The page "Apps" (draft A); in "Routen" a route with `made_by` gets the chip "von <app>" and the filter "Von Apps"; its edit dialog shows the fields read-only and offers "Ausschalten" and "Löschen" only. The history names the app as the actor ("pages (App)") with the generated reason. The overview's head counts "· n von Apps" next to the routes.

**Reaching the door on the server.** The app joins the external Docker network `proxy` with the alias `caddy-app`; an app of the family that joins the same network calls `http://caddy-app:8080/api/apps/v1`. Nothing else on that network can do anything without a key.

### Milestone 7, server: what was decided while building (2026-11-27)

The server part is built (`src/Caddy/Logic/Apps/ (and Workers/Apps/)`, migration 019). Everything above holds; these are the places where building made the text more exact or different, with the reason.

- **The owner's endpoints are `/api/app-grants`, not `/api/apps`.** The proxy answers 404 for `/api/apps` and `/api/apps/*` on the app's own hosts, and the owner reaches this app through the proxy, so nothing of the owner's may live under that path. Only the door `/api/apps/v1` does. `GET /api/app-grants` (list, `blocked` flag, `waiting` per grant), `GET /api/app-grants/{id}` (grant, its routes with state, the last 20 calls), `POST` (answers `{ grant, key }`, the one time the key is shown), `PUT /{id}` (label, domains, patterns, `anyName`, maximum, new names per day; name, upstream and mode stay), `POST /{id}/enabled`, `POST /{id}/rotate-key`, `DELETE /{id}` (409 `grant.has_routes` while it holds routes). All demand the administrator, reads too.
- **`routes.made_by` already existed** since 002 as an unused `text`; 019 turns it into the uuid foreign key (nothing ever wrote it). Besides the columns named above, two were needed: `routes.removal_asked` (the app asked to delete a live route; the row goes with the apply, state `removing`) and `app_removed.reason` (so the table also holds hosts the app asked for that were refused or failed: `GET` of such a host answers `refused` with that reason, at most 100 per grant, the oldest go). A new `PUT` for the host clears the row.
- **Asks are written to the tables at once, the apply follows.** A `PUT` that passes the rules inserts the route (made_by, the grant's upstream, `preserve_host`, kind `proxy`, certificate `inherit`) and pokes the worker. So an ask that waits shows in the owner's "changes not applied" until it is live, and the owner's own apply would carry it (it passed the rules). What an *app apply* carries is a different thing (next point). A `DELETE` sets `removal_asked` (202, `removing`); see the fixes of the review below.
- **What the plan of an app apply takes from the tables** is only: new asks (the route must have its domain live), a changed `protected` of a live route, routes with `removal_asked`, and, for a switched-off grant, its live routes switched off (not removed). Everything else comes from the live revision, so an owner's unapplied switch-off, delete or edit of a route of an app is not carried. After a successful apply the `removal_asked` rows are deleted; a failed apply deletes the new routes of that round and records them as `refused` / `apply_failed` (a failed change or removal stays asked and is tried again at the next poke or after a minute). An apply that finds nothing to change (`noChanges`) counts as success. Drift (also: the live revision is the first read of a foreign proxy) and a live revision without a settings snapshot give `blocked_by_drift` for asks that are `asked`; the flag belongs to the live revision it was seen for, so the owner's next apply ends it, and the worker tries again every minute.
- **Switching a grant off** also switches its route rows off at that moment (they stay, state `refused` / `grant_disabled`) and wakes the worker without the 3 s wait and without the one-minute gap. Switching it on again changes nothing by itself: the app asks again and a `PUT` re-enables its switched-off route (the same rule applies to a route the owner switched off: a new ask is an ordinary ask; the owner's way to say no for good is to delete it, which is `removed_by_owner` until the app asks).
- **Limits:** the daily numbers are a rolling 24 hours counted from `app_audit` rows with the result `created` (a name that was made and given up counts); the cap of five certificate orders is that count restricted to hosts on the grant's single-certificate domains. A call refused by the rate limit of the key is written once per minute, not for every request; a call from an address closed for its wrong keys is written once ("unauthorized:blocked"). The 90-day retention runs hourly inside `AppApplier`. In-memory limiters use fixed one-minute windows.
- **Answers:** `400` for a host that is not a name, or that fails `invalid_host`, comes with `{ "state": "refused", "reason": "invalid_host" }`; a refused ask for a host the app holds already answers `refused` and leaves the route as it is. `GET /grant` answers `{ name, label, mode, domains, patterns, anyName, max, used, newNamesPerDay, enabled }`. The certificate part is `{ state: valid | pending | expired, notAfter }`.
- **No access group on the grant** in this milestone: a protected route made for an app is protected like any route in 1.0 (the administrator). The column can come with groups.
- **The owner and a route of an app:** `PUT /api/routes/{id}` for a route with `made_by` accepts only `enabled` (any other field that differs answers 409 `route.made_by_app`); `DELETE` leaves an `app_removed` row (`removed_by_owner`); the route API returns `madeBy` and `madeByLabel`. "Back to this revision" keeps the domains a grant uses (they are replaced in place) and writes `removed_by_owner` for app routes that the old data does not have.
- **A side fix:** deleting a domain or provider that is still used answered 500 because PostgreSQL reports `restrict` as 23001, not 23503; it now answers 409 `domain.in_use` / `provider.in_use`.

### Milestone 7, server: fixes of the security review (2026-11-27)

- **Stale base.** An app apply is built from the live revision it read, but an owner's apply could seal before it took the lock and would be silently taken back. `ApplyRequest.ExpectLiveRevision`: under the lock, after the reconcile, the engine refuses with `apply.stale_base` when another revision is live; the worker builds the round again (up to three tries).
- **Secret files are never rewritten by an app apply.** `ISecretFiles.SyncAsync(..., readOnly)`: the app apply only compares the files with what the live data needs (provider secrets and the gate secret); if one would be written, the apply is refused (`apply.secrets_changed`) and the asks stay `asked` with `blocked_by_drift` until the owner's next apply. (No per-revision digest column: the files themselves are the record of what the live revision used.) "Back to this revision" is the owner's own apply and still writes today's secrets.
- **Changes per day.** `app_grants.changes_per_day` (default 100, migration 021): new names, changes of `protected` and deletes count (audit results `created`, `adopted`, `moved`, `changed`, `removing`, `deleted`); over it a `PUT` is `refused` / `limit_reached` and a `DELETE` is `429` with `Retry-After: 3600`. So an app can cause at most that many reloads a day. Old `kind = app` revisions are not pruned: the existing pruning only drops the body of `config` after the newest 100 revisions, and that covers them; their `data` stays (small).
- **Addresses.** The door's limits and audit use the address that is connected (noted by a middleware before the base's forwarded-headers step), never `X-Forwarded-For`. The limiter tables hold at most 10 000 entries (past that new keys share one overflow bucket), and at most 60 audit rows of wrong keys are written a minute for the whole door.
- **Counting under a lock.** A change locks the grant's row (`for update`) and looks again at its switch, the maximum, the new names and the changes of a day; the audit row of a change is written in the same transaction. A unique violation where the app already holds the host is `unchanged`.
- **What is taken.** The routes an ask is checked against are the tables and the live revision's routes (a name the owner deleted in his draft still runs). The plan of an app apply drops a new route whose name a live route has (same host from any domain row, or covered by a wildcard) and tells the app `refused` / `name_unavailable`. The validator finds duplicate hosts by the resulting name, not only by (domain, label, prefix). A host equal to the name of any domain row is `name_unavailable`.
- **Deleting.** `DELETE` only marks the row (`removal_asked`) and answers `202`; the worker deletes a row that never went live and takes a live route out with its apply. The wanted state (what the owner's apply and "back to" build from) leaves out routes marked for removal and routes of a switched-off grant, so neither can make them live.
- **"Back to this revision"** makes the routes of apps in the old data the owner's own (`made_by` null), leaves out those of switched-off grants, and writes `removed_by_owner` for every route an app holds now. A clash (a domain name another id holds, a route) answers `back_to.conflict` and changes nothing instead of a 500. Domains keep `extra_wildcards`.
- **The owner's preview.** The digest of a preview (`expect`) is of the configuration without the routes apps made, so an ask between preview and apply does not end in `apply.changed_since_preview`.
- **Smaller:** rotate-key accepts `{"overlap": false}` (the old key ends at once); `apps.reserved` always gets the label of this app's own host and of the hub's (`hub.url`) added; `last_call_at` is set only by a call with a valid key; `null` in `patterns` is a field error.

## 12. Lists and countries (milestone 8, points 3 and 4; decided 2026-11-28)

Two protections that act on **networks**, which the guard module's block file cannot (it takes single addresses and IPv6 /64 only; the module stays unchanged, section 5). They are enforced by **Caddy's own matcher** `client_ip`, written into the configuration by the pure builder. Code: `src/Caddy/Logic/Shield/`.

### What comes from where

| Source | URL (official) | Format | Fetched | Setting (default) |
|---|---|---|---|---|
| Spamhaus DROP v4 + v6 | `https://www.spamhaus.org/drop/drop_v4.json`, `.../drop_v6.json` | JSON lines `{"cidr":"1.10.16.0/20","sblid":..}`, last line `{"type":"metadata",...}` | once a day (the terms forbid more than hourly and ask for daily) | `shield.drop.enabled` (on) |
| FireHOL Level 1 | `https://iplists.firehol.org/files/firehol_level1.netset` | text, `#` comments, one network or address per line (IPv4) | once a day | `shield.firehol.enabled` (on) |
| DB-IP "IP to Country Lite" | `https://download.db-ip.com/free/dbip-country-lite-YYYY-MM.csv.gz` | gzip CSV `first,last,CC`, IPv4 and IPv6 mixed, no header, `ZZ` = unknown (checked on 2026-11-28: 732,796 rows, 4.6 MB gzip, 32 MB text) | monthly (this month's file, last month's if this one is not there yet) | no switch: loaded whenever a country feature or a flag is shown |

Spamhaus asks for credit: the page shows the source name and the copyright line of the metadata record. DB-IP is CC BY 4.0: "IP-Daten von DB-IP.com" with a link to `https://db-ip.com` in "Über Caddy" and next to every country feature. **Not** Tor, **not** AbuseIPDB (owner's decision).

FireHOL Level 1 contains the **full bogons** (10/8, 172.16/12, 192.168/16, 127/8, 224/3 ...), so "never block" is not optional (below): the app's own network is inside that list.

### How a fetch works (the outbound rules of `Outbound.cs`)

`ShieldFetcher` opens connections only through `Outbound.Handler` (no system proxy, no connection to private, loopback or link-local addresses, checked where it connects). On top: **https only**; the handler follows no redirect, the fetcher follows at most 2 and **only to the same host over https**; a time limit per file (60 s; 5 min for the country file); a size limit counted while reading (2 MiB per list, 40 MiB gzip and 256 MiB decompressed for the country file, so a bomb stops); **strict parsing**: a line counts only as a canonical address or network, not wider than /8 (IPv4) or /16 (IPv6) (a line `0.0.0.0/0` can never take the internet), no host bits set; every other line is skipped and counted (`skipped`); at most 100,000 networks per list. **A failed fetch, a parse that finds nothing, or a list that shrank to under half of the last good one keeps the last good list** and records the error (shown on the page). The result is stored aggregated (fewest CIDRs) in the table `shield_lists` (migration 022); the country file is kept as downloaded in the data folder (`BASE_DATA/shield/dbip-country-lite.csv.gz`, temp file and rename), with its row in `shield_lists`, and parsed into memory at start and after a download.

**Development and tests never use the internet.** With `CADDY_DEVELOPMENT=1` and `CADDY_SHIELD_FIXTURES=<directory>` (environment only, never a setting: the same rule as `DevSetup`), the fetcher reads `drop_v4.json`, `drop_v6.json`, `firehol_level1.netset` and `dbip-country-lite.csv.gz` from that directory (`dev/fixtures/shield/`, mounted by `dev/test-caddy.yml`). In production the variable is ignored.

### Country data in memory

`CountryTable`: two sorted arrays (IPv4 as `uint`, IPv6 as `UInt128`; start, end, a packed two-letter code), binary search. Rows are accepted only when well formed and in order, and a row that overlaps the previous one is skipped and counted; `ZZ` means "no country". `Lookup(IPAddress)` gives the code or null; an IPv4-mapped address is looked up as IPv4. `CountryLookup` holds the current table (replaced as a whole) and the field `country` (a code, absent when unknown) is added to every answer that shows a client address: blocks, suggestions, events and limiter blocks of the protection page, the clients and live lines of statistics, the audit of the apps where an address shows. The browser makes the flag (regional indicator letters from the code) and the name (`Intl.DisplayNames`, the page's language); no country name is in the code.

**Continents** are a fixed table in the code (`Continents`: ISO code to AF, AN, AS, EU, NA, OC, SA, as GeoNames has it: Russia and Cyprus are Europe; Turkey, Georgia, Armenia, Azerbaijan, Kazakhstan Asia; Central America and the Caribbean North America), tested against every code of the real DB-IP file. A rule names countries and/or continents; the app expands them to codes when it builds.

### The config: routes before the owner's routes

On the main server, **after** the guard, the header clean-up and the gate's and apps' 404 rules, and **before** the gate's doors and every route of the owner, the builder adds up to two routes (none when nothing is on):

1. *lists*: `match: [{client_ip: {ranges: [<active list networks>]}, not: [{client_ip: {ranges: <never>}}]}]` -> static 403 "Blocked by a block list.", terminal.
2. *countries*, block mode: the same with the chosen countries' CIDRs ("Not available from your country."); allow mode: `match: [{not: [{client_ip: {ranges: <allowed CIDRs + never>}}]}]` -> 403.

The matchers of one set are ANDed; `not` with several sets means "none of them". `client_ip` is the address Caddy finds with the server's `trusted_proxies` (strict, right-most untrusted address of `X-Forwarded-For`, section 5): with `guard.trustedProxy` set it is the address the guard module and the access log use; without, the connecting address. So the three agree.

### One path reachable from abroad (`routes.abroad_path`, migration 029)

A route may name **one exact path** that a signed webhook (a deploy hook called by GitHub's runners, from any country) can reach. For that path only the **country rule** is skipped; the order of the two routes stays: the block list refusal first, **unchanged and without an exception** (an address on a block list is refused whatever it sends), then the country refusal. The country refusal, in both modes, gets one more matcher set in its `not` for each such path: `{host: [<the route's host>], path: [<the exact path>], method: ["POST"]}`. `not` is true when none of its sets match (the sets are ORed), so a **POST to exactly that host and path** is not refused by country, while a GET (or HEAD, OPTIONS), another path, another host, a longer path or an address on the block list still is. The sets are sorted by host and path and a double is written once, so the same data gives the same bytes; a document without such a path is the one it was. Nothing else changes: the gate of a protected route, the refusal of a home-only route and the route itself stay as they were, and the route's own service must check the secret of the call (the page says so). A route that is off, or whose domain is off, adds nothing.

The value is checked in `ProxyValidator` (at the form, in the stored data and at every build): an exact path that starts with `/`, with no `*`, no `?`, no `..`, no `//`, no space, no `%` and no `{`, at most 200 characters, **inside the route's own path prefix**, and not on a home-only route (which is closed to everybody outside the home network, so there is nothing to open). The plan lists a new or changed path as a warning in plain words (`warning.route.abroad`); the Protection page says "N paths reachable from abroad" with a link to the routes while a country rule is on. Caddy's `path` matcher compares the cleaned, decoded path and is case-insensitive (found on the test Caddy: `/API/Hooks/Deploy`, `/api/hooks/./deploy` and `/api/hooks%2Fdeploy` match, `/api/hooks/deploy/../../admin` does not), so the service behind the path must read it as it reads any other. Proved on the test stack (14 Dec, a client from the fixture's CN range through `X-Forwarded-For`): POST to the path passes, GET, another path, a longer path, another host answer 403 "Not available from your country.", and a POST from a block-listed address answers 403 "Blocked by a block list."

**Never blocked, the sound way:** not a subtraction from the ranges (a /32 cut out of a /16 makes sixteen networks, and the owner's addresses change) but the `not` clause **in the same route**: a request is blocked only if its address is in the ranges **and not** in the never-set. The never-set: the private, loopback, link-local, unique-local and carrier-grade-NAT ranges (always: this keeps the app's own network, the verify step's probe and every container working), `protection.allowlist` (the owner's addresses), `guard.trustedProxy` (front proxies), the "never block this address again" list (`block_trusted`) and the owner's own addresses of the last 30 days (`owner_addresses`: the signed-in devices; IPv6 as /64). The last two are dynamic, so they go into the config only when they lie **inside** an active range (a pure test on the sorted ranges): an address no list names needs no entry and causes no apply. Country allow mode uses the same set; an address the table does not know is **refused** in allow mode ("only these countries" means exactly that; the page says it).

**Safety:** allow mode with an empty or missing country table would block everybody, so the builder **refuses** (`shield.no_data`); a selection over the bound is refused (`shield.too_large`). A request answered by these routes is a 403 in the access log, so statistics count it.

### Size, and the bound

Measured on the real files (2026-11-28, aggregated to the fewest CIDRs):

| Selection | CIDRs | JSON in the config |
|---|---|---|
| DROP + FireHOL L1 (both lists) | 4,696 (4,612 IPv4 + 84 IPv6) | about 90 KB |
| countries `CN` + `RU` (block) | 38,163 | 0.7 MB |
| `DE` | 55,789 | 1.1 MB |
| `US` | 271,881 | 5.3 MB |
| all of Europe (DB-IP's codes) | 299,890 | 5.8 MB |

Caddy's `client_ip` compares with every range in turn, so the cost per request grows with the count. The bound `Shield.MaxCountryRanges` (100,000) is fixed from the measurement on the test stack (section "As built" below). Over it the build is refused and the page shows the count of the selection **before** the apply, with the bound.

### The apply path

The settings `shield.drop.enabled`, `shield.firehol.enabled`, `shield.country.mode` (off, block, allow), `shield.country.codes`, `shield.country.continents` are instance settings (OPS-03). Changing them is an **owner's change**: it goes live with the next apply (preview, validate, apply, verify, roll back; the page says so, as for the limiter).

The data reach the builder through `ProxySettings.Shield`, which `ProxySettingsSource` fills at every read from the stored lists and the in-memory table. A revision stores the settings it was built with (milestone 7), but the ranges are **not** repeated in every revision: they are kept once, by digest, in `shield_sets` (migration 022), and the settings carry the digest; sets no revision names are deleted by the daily clean-up. The preview digest (`expect`) is made with placeholder ranges, so a list refresh between preview and apply does not end in `apply.changed_since_preview`; the apply takes the newest data.

**The refresh applies by itself, from the live snapshot** (chosen, and why): `ShieldApplier` is built like milestone 7's `AppApplier`, with the same engine and rules. When a fetch changed a list, the country file of a new month arrived, or a never-block entry now lies inside a range, it builds from **the live revision's data and settings** with only `Shield` replaced (the live spec: which lists, which mode and codes; fresh ranges and never-set), so the owner's unapplied work never goes along, and runs `ApplyEngine` with `Kind = "app"`, `ExpectLiveRevision`, `KeepSecretFiles`, actor "Block lists (automatic)". Nothing is applied when the live proxy has drifted or the live revision has no settings snapshot (state `blocked`; the page says "new data waits for the next apply"), when the range digests equal the live ones, when no list or country rule is on in the **live** revision, or within a minute of the last apply. The owner's own apply always takes the newest data. Why not "mark pending only": a list a day old is a protection that does not protect, and the path exists and is tested with the wanted guarantees (live base, stale-base check, drift stop, rollback). Cost: one history entry per change (a list at most daily; the country file monthly; a never-block entry inside a range at most hourly).

### The page

On the protection page a new tab **Listen und Länder** with two cards. *Block lists*: per source a switch, the number of networks, last update (or the last error with the date of the last good list), "live / waits for the next apply", the copyright line; one sentence on what is never blocked. *Countries*: the mode (off / block these / only these), chosen countries and continents, the range count of the choice with the bound, the DB-IP attribution, the rule "your own addresses, your signed-in devices and the never-block list always pass". A flag and code (title: the name) appear next to the addresses of the protection page, statistics and the apps' audit. Every text through `t()` in German and English.

### Tests and proof

Unit: the three parsers (strict, malformed lines skipped and counted, wide networks refused, size limits), CIDR aggregation, the never-set and the "inside an active range" test, the builder's routes (order before the owner's routes, ranges, 403, both country modes, empty allow mode refused, over the bound refused, nothing when off, an evaluator of a built route against sample addresses incl. an own address inside a listed network), the country lookup (v4, v6, mapped, edges, gaps, `ZZ`), the continent table; with the database: the list store (the last good list kept), `shield_sets`, the revision round trip, the applier's rules. By running: `dev/smoke-lists.sh`.

### What was refused (the owner's decision of 2026-11-30)

The two routes of the lists and the countries answer inside the proxy, so the app learns of a refusal only from the marker in the access log (section 6, "What was refused, and by which rule"). `RefusalCounter` finds **which list holds the client address**: `ListLookup` keeps, per list, its sorted merged ranges and a binary search (`Nets.Contains`); it is built from the rows of `shield_lists` and rebuilt only when a list's digest or the choice of lists changed (two small statements per cycle that has a list refusal, none otherwise). The merged set the proxy gets cannot say which list a range came from, so it is not used. An address on both DROP and FireHOL counts for each. Lists that are switched on are asked first; when none of them holds the address (the lists changed after the proxy got its configuration) the stored lists that are off are asked, so a refusal is not lost. The memory is bounded: a list over 100,000 ranges (the fetcher refuses files over 2 MiB, so none gets there) is not kept. For `country` the code comes from `CountryLookup.Of` (the table is loaded on demand when a cycle has country refusals); an address the table does not know is `??`.

*The pages.* `/protection/lists` and `/protection/countries` show a card "Refused requests" with the base's span chooser (today, 7, 30 or 90 days, the same as the head of Protection): every list with its number (a list shows with zero), and the countries that had a refusal, the most first, with flag and name (`ReadRefusedBy`, one read). The chart of the head has four series (over the rate limit, blocked addresses, block lists, countries; `ReadProtectionChart` asks `security_events` and `refused_counts` in one batch); the number "Refused: blocked" is the guard's blocks plus the lists plus the countries. The chart's legend is a plain list (the base's chart cannot switch a series off in the browser).

### As built (milestone 8, points 3 and 4; 2026-11-28)

- **The bound is 100,000 networks for the country rule** (`Shield.MaxCountryRanges`; the lists 200,000 together, each list 100,000). Measured with Caddy 2.10 from `caddy/Dockerfile` on this machine (an own Caddy instance with one `client_ip` route of N networks plus the `not` clause; a client in no range, so every range is compared; 1,500 requests on one connection, a request without the route costs 360-500 us here): N = 38,163 (`CN` + `RU`): 673 us per request, config 0.7 MB, `POST /load` 111 ms; 55,789 (`DE`): 827 us, 1.1 MB, 157 ms; 100,000: 1,348 us, 1.8 MB, 234 ms; 271,881 (`US`): 2,677 us, 5.3 MB, 621 ms; 299,890 (Europe): 3,017 us, 5.8 MB, 697 ms. The cost is about 8 ns per network on every request of every host (and, in allow mode, also for the allowed ones). **Proposal and decision made here:** bound at 100,000 (about 1 ms more per request, a config under 2 MB, a load under a quarter of a second); "only Europe", "only the US" and "block the US" are over it and refused with the count shown before the apply. The two lists (4,696 networks) cost about 40 us. A prefix-tree module would remove the limit (IDEAS.md); a closing of small gaps in allow mode would cut the networks to a third (IDEAS.md).
- **The apply itself on the test stack with the real file** (732,778 rows loaded into memory from the gzip in 0.8 s): selection `DE` (55,789 networks): preview 133 ms, apply 685 ms (build, secrets, load, verify, seal), the diff shows the ranges as one line; Europe: the preview answers `shield.too_large` at once. Memory: **the table is in memory only while something needs it** (decision of the coordinator, 2026-11-28). It is not read at the start; a page that shows a country, a build whose selection changed, or a country fetch loads it (a lookup on an empty table answers "no country" once and asks the loader; under a second), and the background loop drops it after 15 minutes without use and runs one compacting collection. A build whose key (the file's digest and the codes) is unchanged does not need the table at all, because Caddy matches the ranges, not the app. Measured idle anonymous memory of the app (RssAnon in the container, the real 732,778-row file on disk, fresh start): **36-37 MB with the table not loaded** (the idle state), 49-58 MB while loaded (peak 58 MB with an open protection page, whose live stream looks up every event), **46-47 MB a few minutes after the drop** (the runtime does not give back all of the freed heap). The earlier version, which loaded the table at the start, held 91 MB.
- **Where the files are:** `src/Caddy/Logic/Shield/ (Workers/Shield/, Integrations/Shield/)` (`Nets` networks as numbers, `ListParsers`, `CountryTable`, `Continents`, `Shield` the model and its checks, `ShieldFetcher`, `ShieldService`, `ShieldApplier` with `ShieldBackground`, `ShieldEndpoints`), the routes in `ConfigBuilder.ShieldRoutes`, migration 022, `pages/shield.js` for the page. The builder only reads `ProxySettings.Shield`; `ProxySettingsSource` fills it.
- **Endpoints** (administrator): `GET /api/shield` (lists with state, count, last fetch, error, live or waiting; the country selection with its network count and the bound; the catalogue of codes and continents), `POST /api/shield/refresh` ("fetch now": at most once an hour per source), `GET /api/shield/country?address=`. The field `country` (absent when unknown) is added to blocks, suggestions, events, limiter blocks, the clients of statistics and the live lines. The apps' audit page shows no addresses, so it has no flag.
- **Decided while building:** the history entry of an automatic apply has kind `shield` (migration 022 widens the check; the actor is "Block lists (automatic)"). The `not` set of dynamic entries (never-block list, signed-in devices) is recomputed at every build; a change of the never-block list pokes the applier (a minute), an owner's new device is looked at every hour. A request refused by these routes is also a 403 in the access log, so the rating's `errors` rule can see such a client as a suggestion; it is harmless (the address is refused anyway) and not filtered. **Not done:** a count of what the list and country routes refused, apart from the 403s in statistics.

## 13. Addresses for installed apps (the owner's decisions of 2026-12-07; wave 1)

When the Docker app installs an app of the family it asks Caddy for an address. Caddy **proposes** one, the owner confirms in the Docker app (not built here), the Docker app tells Caddy to **create** it, and Caddy makes route, certificate and protection. On uninstall the Docker app deletes it. This extends the door of section 11 (`/api/apps/v1`, same key check, same limits and audit); nothing of an app's own grant changes.

### The installer grant

A grant has a **kind** (`app_grants.kind`, migration 027): `app` (as before) or `installer`. An installer grant has **no upstream of its own** (`upstream_host` and `upstream_port` are null; a check holds that an app has both) and its **mode is `any`** (a check holds that `any` is only for an installer): each route it asks for says where it leads and who may reach it. Everything else of a grant is as it is: the key (shown once, rotated, with ten minutes of overlap), the domains, the name patterns or "any free name", the maximum of routes, the new names and the changes of a day, switch off (its routes are switched off and leave the proxy), the audit of every call. The owner makes one in the form of an app by choosing the kind "Installation"; the upstream and the access are not asked for it.

### Calls (only an installer grant may call the first two the way they are described here)

| Call | Body | Answer |
|---|---|---|
| `GET /api/apps/v1/proposal/{app}` | | `200 { "host": "todo.example.com", "label": "todo", "domain": "example.com" }`, or `200 { "host": null, "reason": "<code>" }` when none is possible. `app` is the app's id, `^[a-z0-9][a-z0-9-]{0,39}$` (else reason `invalid_app`). An **app grant** gets `404` (as for any path that is not its own). |
| `PUT /api/apps/v1/routes/{host}` | `{ "upstream": "todo:8080", "reach": "home" \| "internet", "protected": false, "adopt": false, "same_as": "192.0.2.10:8090" or ":8090" }` (`adopt` optional, a bool, default false; `same_as` optional, only with `adopt`: see "Taking over a route") | The same answers as for an app (`201` first time, `200` otherwise, a refusal is an answer), plus `reach` and `upstream` in the route's answer. A body that is not valid is `400 { "state": "refused", "reason": "invalid_request" }` and nothing is written. A refusal with `reason: "name_unavailable"` also carries `"why": "held_by_hand"` or `"why": "held_by_app"`. |
| `GET /routes/{host}`, `GET /routes`, `DELETE /routes/{host}`, `GET /grant` | | As in section 11; a route's answer carries `reach` (`home` or `internet`, also for an app's routes: `internet`) and, for an installer's routes, `upstream`; `GET /grant` carries `kind`. |

For an **app grant** the `PUT` body and its behaviour are exactly as before (`{ "protected": … }`, the upstream is the grant's, `mode_not_allowed` when it does not fit the grant). An installer takes both kinds of route, so it never gets `mode_not_allowed`.

**The ask of an installer** (a pure check, `InstallerRules.Parse`, before any rule of the name): `upstream` is `<name>:<port>`; the name is a Docker service or container name, **a single label** `^[a-z0-9][a-z0-9_-]{0,62}$` (no dot) that is **not an address** (nothing an address parser takes: `2130706433`, a name of digits only), not `localhost`, not one of this app's own names (the alias in `gate.appUpstream` and the host name, `Dns.GetHostName()`), and a name the build accepts as an upstream (`ProxyValidator.IsUpstreamHost`: one rule for the door and the build); the port is 1 to 65535 without a leading zero. `reach` is one of the two words. `protected: true` with `reach: home` is invalid (the sign-in gate stands on the internet side). Then the same `AppRules.Check` as for every ask decides about the name (shape, grant switched off, domain, patterns, limits, taken or reserved), in the order of section 11. The route made is a proxy route to that upstream (plain http), certificate `inherit`, **`preserve_host`** like every app route, `home_only` = (reach is `home`), `protected` as asked, `made_by` the installer grant. **Idempotent by host:** the same upstream, reach and protection changes nothing; a different value is a change (it counts against the changes of a day as before) and goes live with the next apply of apps. The read-only rules of section 11 hold: the owner may only switch such a route off or delete it.

### The proposal

The proposal is **the app's id as a subdomain**: `todo.example.com`; when that is not free `todo-2`, `todo-3`, ... up to `todo-9`, then none (`name_unavailable`; `name_not_allowed` when the grant's patterns refuse all of them). The domain is the instance setting **`apps.proposalDomain`** when the grant lists it and it is switched on, else the first of the grant's domains that is on, by name; none: reason `no_domain`. Every candidate goes through `AppRules.Check` as a create does, so a proposal is free **at the moment it is made**: nothing is reserved, and the `PUT` that follows can still answer `name_unavailable` if the name was taken in between (the installer asks again). Any reason that is the same for every name (`grant_disabled`, `limit_reached`, `not_in_grant`, ...) ends the search and is the reason of the answer. A name the installer holds already is proposed again (a reinstall). The search is a pure function (`InstallerRules.Propose`, tested as a table).

The setting is a `SettingRule` (OPS-03): a lower-case domain name or empty. It stands in one place, the card **"Adressen für neue Apps"** of `/settings/proxy` (a choice among the domains that are on, and one line saying what the home network is, with a link to the own addresses of the Protection pages).

**With the upstream the installer will ask for** (`GET /proposal/{app}?upstream=todo:8080[&reach=home|internet][&protected=true][&same_as=192.0.2.10:8090 or &same_as=:8090]`; without `upstream`, or with one that is not valid, the proposal is exactly as above) the plain name is preferred when the PUT with `adopt: true` could take it over (next section); the answer is then `{ "host": "todo.example.com", "label": "todo", "domain": "example.com", "adopt": true }`. Only the plain name is ever proposed for adoption (`todo-2` is not); the field `adopt` is absent otherwise.

### Taking over a route (`adopt`, 2026-12-15)

A name that the owner made by hand (a route of his own on `todo.example.com`, no grant) is `name_unavailable` for an installer, as it always was. With **`"adopt": true`** in the PUT the installer may take that route over, but only when it is safe; otherwise it gets the reason. Pure rules, `AppRules.Adopt` (tested as a table):

- **Held by hand** = a route on exactly that host that no grant holds; **held by app** = a route on that host that another grant holds. Held by app is never taken. Without `adopt`, and whenever neither condition below holds, the answer is the old one (`200`, `state: refused`, `reason: name_unavailable`) with the new field **`why`**: `held_by_hand` (also for the owner's wildcard route, a reserved label and a domain's own name) or `held_by_app`. `reason` keeps its old value, so an installer that only knows `name_unavailable` works as before.
- **(a) Same upstream:** the route's upstream host (compared without case) and port equal the PUT's. The route is adopted **as it is** (its other settings stay) plus the PUT's own fields (`protected`, `reach`).
- **(a') `same_as`: the installer says the owner's address reaches the same container.** The owner's hand routes lead to the Docker host's address and a published port (`192.0.2.10:8090`), while the installer names the container (`todo:8080`), so (a) never matches. The installer, which knows its published ports, may add `"same_as": "<host>:<port>"` to the PUT (and `same_as=` to the proposal query). It is checked like an upstream (`ProxyValidator.IsUpstreamHost`, port 1 to 65535 without a leading zero; an address is fine, unlike the `upstream` itself) and an invalid one is `400 invalid_request` (a proposal with an invalid one is the proposal without it). Only an installer grant reads it (an app grant's body is read as `{ "protected" }` only: `adopt` and `same_as` are **ignored**), and it is used for nothing but `adopt`. It counts as (a) when the hand route's upstream equals `same_as` exactly (host without case, port exact). **Only for the app's plain name:** the label must be a valid app id and not one of the alternatives the proposal makes (`-2` to `-9` at the end; the PUT does not carry the app id, so this is as exact as it gets; the proposal itself offers adoption for the plain name only). A route that speaks tls to its target is not taken this way (the PUT cannot say that). **The route is replaced** by the PUT, as under (b): it leads to the container (`todo:8080`), so it goes on working when the published port goes away; the history line is the same, "Taken over by <app>: <host>".
- **(a'') `same_as` with the port only (`":8090"`).** The Docker app sees a container's published port (`0.0.0.0:8090->8080`) but not the machine's LAN address. `":<port>"` (port 1 to 65535, no leading zero; anything else of that form is `400 invalid_request`) matches a hand route whose upstream **port equals it** and whose upstream **host is an IP literal of a private range** (IPv4 `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`; IPv6 `fc00::/7`) **or the name `host.docker.internal`** (the Docker host gateway; case ignored). A host name, a public address, loopback and another port never match the port-only form. The full `host:port` form stays as it is, and so does everything else of (a'): installer grant only, the app's plain name only, no tls routes, the route is replaced by the container, every never-take limit. The proposal query takes `same_as=:8090` the same way. **Residual risk, accepted:** a hand route with the same plain name that points to **another machine on the LAN** on the same port can be taken, because the port-only form cannot tell this machine from another. It is accepted because only the installer, which the owner trusts, can ask, and only for its own app's plain name; the owner sees the take-over in the history ("Taken over by <app>") and can go back to the revision before it.
- **(b) A target that does not answer for 24 hours:** Caddy's own probe (`TargetProbes`, section 6) has seen the target not answering **continuously** for at least 24 hours (its stored `FailingSince`; a restart forgets it, a name that does not resolve resets it, an answer ends it). **No stored state is not stale.** The route is **replaced** by the PUT: upstream, protection, reach; plain http, `preserve_host`, certificate `inherit`, no note.
- **Never taken, whatever the upstream:** a route of another grant; a route with more than one route on its host (a path route besides); a route that is not a proxy route on `/` (redirect, fixed answer, **custom Caddyfile**); a **home-only** route; a route with an **abroad path** (section 12) or an **access group**; a **protected** route whose PUT would drop the sign-in (`protected: false`; a PUT that keeps or adds it is fine); a route that is **switched off** (the owner did that on purpose, and taking it would switch it on: his choice, not adoptable under (a) or (b)); a route whose saved state is not what the proxy runs (his unapplied edits would go live); a reserved label.

**One transaction.** The route row gets the grant (`made_by`), the audit row `adopted` is written with it (it counts as a new name and as a change of the day against the grant's limits, and the maximum is checked), and under the row's lock the route is looked at again: if it is not exactly what the rules judged, nothing is taken (`name_unavailable`, `held_by_hand`). The answer is `201` with the usual route answer plus `"adopted": true`. The usual apply of apps follows (`AppApplier`): the plan puts the saved route, with the grant, into the live revision's data, and the revision (kind `app`) carries the words **"Taken over by <app>: <host>"** (`rev.reason.app_adopted`; the history shows it like any change). It is applied **forced** when something was taken over, so a take-over is a history entry even when the proxy's document stays the same (case (a) without a change of protection). The owner takes it back with "back to this revision" on the revision before it (a restored route is the owner's own again). If the proxy refuses the apply, the route goes back to the owner exactly as the live revision had it, and the app's GET says `apply_failed`. From then on the grant updates and deletes the route like any of its own; another grant cannot. The audit holds only the host and the word `adopted`, never an upstream or a key.

### Moving an address, and the installer's limits (2026-12-15)

**A move is free.** When the Docker app changes an app's address it asks for the new host first and deletes the old one after. A `PUT` for a host the grant does not hold, from an installer, whose `upstream` equals the upstream of a route **the same grant holds** (host without case, and port) is a **move** (`AppRules.IsMove`, pure; the same test runs again under the grant's lock in `AppStore.PutRouteAsync`). A move may take the routes **one above `max_routes`** for the moment and **takes no slot of `new_names_per_day`**; it still counts as **one change** of `changes_per_day`, and the other refusals (name, domain, certificate orders of a single-certificate domain) are as for any new name. Its audit row is `moved` (not `created`), so the day's new names stay what they were; `moved` counts as a change. When the old route is deleted the counts are back to normal. A grant that holds **two** routes with that upstream already gets no exception (one move at a time), and an app grant never has one (no `upstream` is asked). An adopt is not a move.

**The installer's limits.** An installer holds one route per store app (about 15 today, more later), so a new installer grant gets **100 routes, 30 new names a day and 100 changes a day** (`GrantDefaults.Installer`, in `GrantInputCheck.cs`); an app grant keeps 20, 20 and 100 (`GrantDefaults.App`). The form leaves the three fields empty for a new grant and says both sets; an empty field gets the default of the kind chosen. Migration 031 raised the installer grants that still had the old pair (5 routes and 5 new names; no code ever set it, the owner typed it) to 100 and 30 and their changes a day to at least 60; a grant with any other pair is the owner's choice and stays, an app grant is never touched. The page of an app (`/apps/{id}`) says the use of each limit as a plain line: "Routes: 5 of 100", "New names today: 1 of 30", "Changes today: 3 of 60" (a rolling 24 hours from the audit, as the door counts); they are edited in the form of the app ("Edit", the fold "Limits"), as before.

### Home only (`routes.home_only`)

A route with `home_only` answers **403 "Only reachable from the home network."** to every client outside the home network, before anything else of its own (before its sign-in gate too): the builder writes, directly before the route, a route with the route's host (and path) and `not: [ { client_ip: { ranges } } ]` and a terminal static response. `client_ip` is Caddy's own matcher, so the trusted front proxies of the server (`guard.trustedProxy`) are honoured the same way as for the lists and countries of section 12. **The home network** is the private ranges `10.0.0.0/8`, `127.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `::1/128`, `fc00::/7` plus the owner's own addresses: the **fixed list** of the Protection pages (`fixed_addresses`, an IPv6 address as its /64 key) and the **allow-list** setting (`protection.allowlist`). These enter the build as `ProxySettings.HomeAddresses`, which `ProxySettingsSource` reads at every build and which is **part of the settings a revision stores**, so an apply of an app (built from the live revision's data and settings) and "back to this revision" build the same configuration as the apply that made it; the config stays canonical (the ranges are sorted and without doubles, and the own addresses change the document only when a route is `home_only`). A change of the own addresses goes live with the owner's next apply (as the allow-list does); a preview that was made before it is refused as changed (`apply.changed_since_preview`) when a home-only route exists. The learned addresses of the owner's sign-ins (`owner_addresses`) are **not** part of the home network (they are dynamic and would change the document without an apply).

The flag is a column of the route, part of its data in a revision (`homeOnly`), shown in the route list (mark "Heimnetz", filter "Heimnetz") and on the route's page. A revision's restore keeps it. The apply of apps compares it, the upstream and the protection when it decides that a live route must change, and the state of a host is `asked` until the live route agrees.

### What every such route gets

The normal protection of every route is in front of it, unchanged: the guard (limiter, blocks), the block lists and the country rules (section 12); a protected route has the gate (section 4). Nothing of that is added here.

### A risk to check on the server (Opus review, 2026-12-07)

"Home" trusts the client address Caddy sees. When Docker hands a connection over through its userland proxy (for example IPv6 on a published port without ip6tables, or a port published by a proxy container), Caddy sees the Docker gateway (a `172.16.0.0/12` address) for every client, and a home-only route would then be open to everyone. Before the first home-only route on the real server: look at the client addresses in Statistik for a visit from outside (mobile data); they must be public addresses, never `172.x`. Not checked yet.

### Not built (here)

The confirmation by the owner in the Docker app or JulOS, the catalog entry that carries the default reach and the choice of the gate, the DNS records for the new name (the domain's plan covers the certificate; a name outside a wildcard domain needs its record as ever), a statistics marker for refusals by the home network (the answer is a plain 403 in the access log), and the installer's own "home" definition per route. The learned owner addresses are not home addresses (see above).

## Open points: decided by the orchestrator (2026-11-24)

1. **Reading the real installation: not yet.** The orchestrator asks the owner when milestone 1 runs against the test Caddy. Until then the import is built and tested against the fixture.
2. **DNS secret file:** a normal named volume with the permissions of section 3, an accepted exception, written into `DECISIONS.md`. The tmpfs variant is in `IDEAS.md`.
3. **After the switch the whole Caddy config belongs to this app.** Yes.
4. **First real order at the switch:** ACME staging with a throw-away name first. Yes.
5. **Ceiling 4 GiB, windows 7 days / 90 days / forever.** Yes.
6. **Custom handler allow-list:** the nine names of section 2 (with `error`); the setting that extends it stays (administrator, with a visible warning).
7. **Page views from the log only;** a beacon is in `IDEAS.md`.
8. **Milestone 7 as sketched,** with the rule of section 2 ("Milestone 7" note under the gate and the apply rule above); detail design when it starts.
