# Decisions

A SHOULD rule of the base that this app does not follow is written here with its reason (CLAUDE.md, rule 1).

## The Compose files are minimal; three services and four volumes (OPS-01, OPS-02, owner's rule of 2026-11-28, base 0.4.3)

The root file is the base's shape (`caddy-app` and `db`, volumes `data` and `db`, the database password fixed as `caddy` because the database has no port). What the Compose file used to say (init containers, `group_add`, `sysctls`, `cap_drop`, `security_opt`, health checks, a password file) is now in the images: both make `/run/caddy` with owner 1900 and mode 2770, the app's user joins group 1900, the proxy binary carries `cap_net_bind_service`, the proxy image sets `CADDY_ADMIN`, `XDG_*` and `--resume`, and the app image has its `HEALTHCHECK`. `BASE_DB_PASSWORD_FILE` still works in the base but is not used.

**Deviation from OPS-01** (production only, `deploy/stack/docker-compose.yml`): a third service, `caddy`, and four volumes instead of two. The proxy is a second program with its own state (certificates and keys: back up) that must outlive the app, and it shares one folder with the app (`shared`: admin socket, secret files, access log, guard files; nothing to keep). One shared volume instead of the earlier four (admin, secrets, logs, guard) keeps the folder in one place. The test setup (`dev/test-caddy.yml`) adds the same two volumes to the same two services. The service is called `caddy-app`, so the proxy reaches it under the default `gate.appUpstream` (`caddy-app:8080`) with no alias.

## DNS provider secret as a file on a shared volume (AUTH-06)

Caddy's DNS module reads the provider credentials itself, at every load, so that renewals work while the app is down. The credentials are therefore written unencrypted into a file on a volume shared with Caddy, mode 0440, group `caddyshare`, mounted read-only into Caddy and not elsewhere. In the database they stay encrypted (`SecretBox`). Accepted by the owner's orchestrator on 2026-11-24; a tmpfs variant is in IDEAS.md.

## A test framework in the solution (CODE-02)

CODE-02 names the packages that run in an app. The tests need a framework: `xunit.v3` is referenced by `tests/Caddy.Tests` only, its version stands in `Directory.Packages.props`, and nothing of it is in the app's image. Accepted by the orchestrator's order for milestone 1 (tests only for what is security-critical or pure logic).

## The gate: an own door, and a cookie that is Lax (SEC-07, AUTH-02)

- **`/api/gate/*` is an own door of the base (SEC-07)**, not a list of public paths. The check of the door is the **gate secret** (compared in constant time, after hashing both sides), so the session cookie never counts there and no `X-Base` or `Origin` is asked: the callers are the proxy, not a page. `check` is answered to the proxy; `accept` and `out` are reached by a browser through the proxy (routed on the protected host), which adds the secret. The secret is made at the first start, stored encrypted (`SecretBox`), and written to a file the proxy reads at every request (`{file./run/caddy/secrets/GATE_SECRET}`): it is in no document, no revision and no answer.
- **The doors are closed from outside twice.** The proxy answers 404 for `/api/gate/*` on every host and removes `Remote-User`, `X-Gate-Secret`, `X-Gate-Host` and `X-Gate-Client` from every client request before any route; the secret is the second line, not the only one.
- **The gate cookie is `SameSite=Lax`**, not `Strict` as AUTH-02 asks for the session cookie. It is not the app's session cookie and authorises one host only (`__Host-` prefix: Secure, Path=/, no Domain). With `Strict` it would be withheld on exactly the first request of a visit that starts from a link on another site, and every such visit would loop through the sign-in. A person coming from another site may be asked to sign in at the app's address once more, because that session cookie (`Strict`) is not sent in a chain that started cross-site.
- **A ticket is bound to a nonce cookie** that the proxy sets on the protected host when it sends the browser to sign in. The nonce travels in the sign-in address and its hash is stored with the ticket; `accept` needs the cookie. So nobody can plant a ticket of their own in somebody else's browser.
- **In 1.0 "allowed" is an active administrator.** The groups tables exist and the route carries a group id, but there is no interface for groups.

## The guard module's own escalation stays (milestone 4)

The guard module keeps its behaviour (apart from the patch in the next entry). It blocks a client itself after 3, 6 and 10 limit violations (for the configured time, one hour, 24 hours); this is in memory and hard-coded, and cannot be switched off or released one by one by the app. **A load of the proxy's configuration (an apply, or a restart) creates the handler anew and so clears all of them**; the page offers that as a button. Consequence: the page's switch "Block automatically" governs the app's rule-based blocks, and the module's blocks are shown as "the limiter blocked N clients" with the sentence that they end by themselves. A client that the owner needs can always be put on the allow-list (never limited, never blocked). Changing the module would be a change in the base repository's sibling; not done without the orchestrator's word.

## The guard module: a small patch (review of milestone 4, point 3)

The owner ruled out rewriting the two modules; the orchestrator allowed a **bug fix** of `caddy/guard/guard.go` after an independent review found that a flood of fresh addresses costs CPU and memory without end. The patch is as small as possible and the module keeps its options and its behaviour for ordinary traffic:

1. `pruneClientsLocked` ran on every allowed request once the table held 10 000 entries and walked the whole map under the one mutex. It now runs **at most every 30 seconds** (once a second while the table is at its cap).
2. **Hard caps:** 100 000 clients (a new client beyond that is let through untracked until the clean-up makes room: memory stays bounded) and 10 000 entries in the event cooldown, which is also cleaned on a timer (it never was).
3. **IPv6 is counted per /64** (`limiterKey`), so one subscriber's whole /64 is one client; a block-list line may name an exact IPv6 /64 (`2001:db8:0:1::/64`) and then blocks all of it.
4. A logged path has **no control character** (a NUL in the event line made the app's database refuse the row; the app strips as well, this is the second line of defence).

Tests are in `guard_test.go` (run with `docker run --rm -v "$PWD":/src -w /src golang:1.25-alpine go test ./guard/`; `go vet` has an older complaint about `CaddyModule` copying the mutex, not touched). `caddy/NOTICE` says what changed. The app does not write /64 lines yet (open: blocks of a whole /64 from the page).



## Logs and statistics in DuckDB (owner, 2026-11-26; built 2026-11-27)

The owner chose an embedded column store for everything read from Caddy's access log, after a comparison of PostgreSQL (row store, already there), DuckDB (column store in the app), VictoriaLogs (a log server as its own container) and ClickHouse (too heavy for a private proxy). Reasons: much less disk per request (measured: 116 MB became about 15 MB per million), nothing running while idle, SQL stays. The base's CODE-02 allows `DuckDB.NET.Data` for logs and statistics since base 0.3.5. Built with these choices:

- **Package `DuckDB.NET.Data.Full`**, not `DuckDB.NET.Data` alone: the plain package carries no native library and needs a second package for it; the "Full" one is the same managed code with the native library for linux-x64 and arm64 (and others, which the Dockerfile deletes). It is one reference, in the app only (never in `base/`).
- **One file `stats.duckdb` in `BASE_DATA`**, a single writer (the reader; the maintenance waits behind the same gate), read connections of their own for the queries.
- **One table `requests` for level 1, not one table per day.** Dropping a day is a range delete plus `checkpoint` (cheap because the rows are in time order and whole row groups go); one table per day would make the drop a `drop table` but all queries dynamic SQL over seven tables.
- **No dictionary table:** the column store compresses repeated texts itself; the top lists keep the text.
- **The checkpoint moved into the file** (table `checkpoint`, the hash as hex text) so it is in the transaction with the rows. The guard's event checkpoint stays in PostgreSQL with its events.
- **Guard events stay in PostgreSQL:** a few rows an hour, joined and counted by the protection logic with `inet` addresses; nothing to gain in a column file.
- **A move, not a reset** of the old statistics: the sums are kept forever and the daily top lists cannot be rebuilt; `StatsMover` copies everything in one DuckDB transaction before migration 017 drops the old tables (it runs in `Program.cs`, before the migrations; a failure stops the start).
- **The ceiling reads `pragma database_size` plus the write-ahead log**, and level 1 is the file's size minus the (estimated, 120 bytes a row) sum tables, because a column store reports no size per table. The days dropped are chosen by their share of the rows.
- **Memory:** `memory_limit` 256 MB and 1 thread are set (the defaults are 80 % of the machine and every core); 256 MB is a ceiling, not a reservation: 64 MB made a cycle after a fold fail every time (docs/STATE.md). The writer is open only while there is work (closed after 45 s), so an idle app holds no DuckDB memory: measured 46 MB of its own memory at idle, below PostgreSQL's earlier numbers; the peak of a large backlog is higher (about 200 MB), an accepted cost of the 6-fold smaller storage.
- **SHOULD rules:** none of base/RULES.md is left unfollowed by this change.


## Where the second half of the redesign differs from docs/REDESIGN.md (2026-11-27)

What the server cannot do yet, and what the interface does instead. None of the base's rules is left unfollowed.

- **Unclear DNS records** have no state at the server. A record is "nicht bestätigt" when the newest change of its name and type ended "unknown" and the provider's value is not the wanted one (seen in the history, nothing stored); "Vergessen" is kept in the browser. "Woanders geändert" is a DDNS job in the state `changed_elsewhere`.
- **"Den Wert vom Anbieter übernehmen"** (DDNS) pauses the job: the server has no way to take a foreign value as the job's own. "Meinen Wert wieder schreiben" sets "Bestehenden Eintrag übernehmen" and resumes.
- **Import** takes the old app's database (the flow that exists), as a part that folds open in Einstellungen, dry run first. A pasted Caddyfile has no server side yet.
- **Statistik** knows two granularities (hour, day); the chart says "pro Stunde" or "pro Tag", not "pro 6 Stunden" or "pro Woche". Paths are listed without their host (the server's top list has none), so only hosts filter the page.
- **Schutz:** "Heute" per rule counts the addresses it hit today (blocks and suggestions); the suggestions have no time, so the table has no "Wann". "Ignorieren" is kept in the browser. The automatic exceptions (this server, DDNS addresses, signed-in devices) are shown as three rows without addresses. The chart's hours are UTC, like the server's day. `counts` gained `blockedToday`, `rateHours` and `blockedHours` for the explained chart.
- **Domains:** the provider's records are read when a card is shown (one login at the provider per domain, never more than once a minute, one after the other). "Alle n anzeigen" opens the card in place, as decided in "DNS und DDNS im Detail".
- **Verlauf:** each revision stores what it changed (migration 018); older revisions show their kind only.
- **Seven menu entries** (2026-11-30, the owner): Anbieter and Apps keep their own entries; scope rule 8 said at most six. The phone menu pill scrolls a little instead.
- **Exceptions skip the rate limiter too** (2026-11-30, the owner): an "Ausnahme" and a signed-in device are never banned and never limited; they reach the guard as `always` lines of the block file, not through the proxy's configuration, so no apply is needed and a change works within seconds.
