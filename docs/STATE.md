# State: where caddy stands (hand-over page)

Every session updates this page at the end of its work. Short on purpose; the full log up to 2026-12-07 (all milestones, review findings, measured numbers) is in the history file at the end.

## Where it stands

- **Live: 1.0.0-dev.2** (since 2026-12-12, app container only): the app image `ghcr.io/juloc/caddy:1.0.0-dev.2`, the proxy still `caddy-proxy:dev-7a2214c` (its code is unchanged since). The way back is the line `# way back:` in the server's compose file and its copy `.bak-dev-7a2214c`; the one new migration since then (base 026, push secrets sealed) does not stop the old image. The proxy's own log starts only after the next Apply (the overview offers it: the live config is from the older builder).
- **`dev` is straight to 1.0, no releases in between** (owner, 2026-12-04). On `dev`: base 2.0.0-dev.1 then 2.0.0-dev.x (see `base/COMMIT`) in the base's folder layout (`Data/<Topic>/`, `Logic/<Topic>/`, `Service/<Topic>/`, `Integrations/`, `Workers/`; older notes name the old feature folders `Proxy/`, `Dns/`, `Gate/`, `Protection/`, `Shield/`, `Statistics/`, `Apps/`, `Live/`: read them as `Logic/<Topic>/`); stores of apply, statistics, block lists and countries on the request's one connection; the owner's UI points 9 (domains as strips, stopgap `DomainStrips` told to base), 10 (provider edit as a page), 12 (routes history on a phone); the owner's fixed address list and the Protection tab "Unbekannte Anmeldungen" (migration 026); icons on every action button (KIT-03).
- **Wave 1 of addresses for installed apps (2026-12-07) is merged** (ARCHITECTURE section 13): migration 027 (installer grants, `routes.home_only`), the proposal and the installer's `PUT` on the apps door, `ProxySettings.HomeAddresses` and the refusal in the builder, the owner's pages (kind in the apps form, "Heimnetz" mark and filter, the card "Adressen für neue Apps"), the setting `apps.proposalDomain`. Full suite 1123 tests green on a local PostgreSQL 16; the budgets were raised by one trip for two pages (measured).
- Milestones 1 to 8 are built and reviewed (routes and apply, gate and groups, DNS and DDNS, protection, statistics in DuckDB, the switch, apps of the family, block lists and countries, README); the move to base 1.0 is done on `dev`: every page is a server page. Every independent review is worked off; the tables are in the history file, the designs in ARCHITECTURE.md. Scope: [SCOPE.md](SCOPE.md) ("Before 1.0: still to do"); ideas: [IDEAS.md](IDEAS.md).
- Last full check at the handover of 2026-12-05: suite 1037 of 1038 (1 opt-in skipped), walkthrough 1224 views with 1 fault (apply-back 33 ms: `ConfigBuilder.Build` over 2 010 test routes, PERF-01), `go test ./guard/...` ok.

- **2026-12-08 (branch `claude/project-thread-cmehkj`):** base 2.0.0-dev.32 (the new look) and the accent graphite (`#1f1f1f`, `#e8e8e8` on dark; the owner's choice). Suite 1123 green; the walkthrough ran in a cloud session with a local PostgreSQL in place of Docker: 1236 views, 6 faults, all in the base's catalogue (a thumbnail 404 without script, the base's). Not yet: the images in Docker, the rehearsal on a copy of the live database, the deploy (owner's yes).
- **2026-12-12 (chief, branches `claude/caddy-status`, `claude/caddy-log`, merged to `dev`, tag v1.0.0-dev.2):** base 2.0.0-dev.68; target status per route (TCP probe every minute plus the access log), the certificates tab beside Domains with the last attempt from the proxy log, the proxy log tab in Statistics (live, chips, download), one press for the DNS key forms (decision 465), `Embeddable` for the JulOS desk window, dev tags publish public images. `check.sh` green. Not yet: `store/install.json` (waits for the Docker app's parser; draft in the chats' notes), live cells in the routes list, the yellow state seen with real errors, stopgaps `.rt-dot` and the panel column CSS not yet told to base.

## Next step, in order

1. Look at the wave-1 pages (375 px and wide, light and dark, with and without script; the dense routes list on wide screens is CSS nobody has looked at), run `base/tools/check.sh` and the walkthrough, then the Docker app's side of the confirmation (not built here).
2. The route tools into the base's AI-changes part (TOOL-06: `c.Changed`, `c.Archive`, a Restore service); needs the route write services on the base's `Call`/`Tx` instead of the stores' own connections.
3. Take over the base's settings shell, profile menu, wide layout, bulk pill and external link as they land on base dev, and drop Caddy's stopgaps.
4. The apply pages' config build (PERF-01).
5. README and screenshots (`dev/screenshots.sh`); 1.0 after base 2.0.0; then the public repository from a fresh squashed history after a scan and the owner's look.

## How to start, test, publish

- Run: `docker compose up -d --build`; the test Caddy: `docker compose -f docker-compose.yml -f dev/test-caddy.yml build caddy-test && dev/confirm.sh` (run the proof again after any change of the Caddy version or image). Tests: `scripts/test.sh`; `go test ./guard/...`; before a push `base/tools/check.sh` (last line `check: green`); drift: `scripts/check-app.sh <app> --head`. Dev scripts in `dev/` (`login.sh`, `forms.sh`, the smoke scripts, `measure.sh`, `demo.sh`) run only against the local test stack.
- **The real proxy is production: development touches only the test Caddy.** Release (`dev` into `main`, tag, GitHub Release, deploy) only with the owner's yes.
- Windows notes: every build or test through the Git-bash heavy-job wrapper (the bare `bash` is WSL); Go 1.27.4 under `%LOCALAPPDATA%\Programs\go\bin`; the walkthrough with `WALK_CHROME` set.

## The demo

`dev/demo.sh` (run once on a fresh test stack, about ten minutes; not idempotent) makes a provider (fake DNS), `example.com` and `example.org`, 16 routes of every kind, an app grant with two routes, DDNS jobs, blocks, both block lists, countries, then applies; `dev/demo-traffic.py` writes about 24 600 access-log lines of 14 days in pieces of 400 lines (one 2 MB batch ran the statistics file out of its 256 MB). `node dev/screenshots.mjs` takes the pictures (listed in `docs/screenshots/README.md`). Not checked: a stack not made from scratch, other Chromium versions, wide dark and phone light pictures.

## Known deviations and open points

- **Memory:** 1.0 is about 5 to 10 MB (5 %) above 0.x measured the same way (226 MB RSS, 90 MB anonymous after the page loads); no container limit is enforced on the dev machine and no Compose file sets one ([migration-1.0.md](migration-1.0.md), "Memory, 0.x against 1.0"). Measured budget (history, "Statistics in DuckDB and the measured budget"): idle CPU 0.107 % over 300 s (at the edge of the 0.1 % target), idle anonymous memory 46 MB, PostgreSQL 53 MB, 100 requests/s 0.44 % of a core, 1 M lines backlog 17.8 % of a core. The Dockerfile's frugal-memory settings and DuckDB's 256 MB `memory_limit` (64 MB made a cycle after a fold fail forever) are justified there.
- **Check.sh/base notes:** the file-rule check of the base cannot run its disk step on Windows (fixed on base dev).
- **Stopgaps:** `DomainStrips` (told to base); the menu pill is wider than a phone with seven entries (it scrolls; the scope allows six).
- **Found, not fixed outside their task:** the statistics reader's batch (up to 2 MB) can exceed the DuckDB limit of 256 MB and then retries the same batch every cycle (a real backlog after a long pause could do the same); `DdnsBackground` logged a `DateTime` to nullable cast failure while the demo ran (check the history entry "Found while making the demo" before assuming either is fixed).
- **Risk to check on the server:** the Docker gateway address for home-only routes (docs/ARCHITECTURE.md section 13, DECISIONS.md).
- Where the one existing mini-site lives is decided (`pages`); not decided yet: old statistics, warnings, the hub's card.

## Not verified

The wave-1 pages in a browser; `base/tools/check.sh` and the walkthrough on wave 1 (no Docker on that build machine); a real proxy answering 403 outside the home ranges (only the configuration's shape is tested); the hub sign-in together with JulOS; a real certificate order since 0.3.0 (the test stack uses its internal issuer); the new logo on a real phone's home screen; the owner's report that a block made by hand did not show in the list on live 0.3.0 (did not happen on the test stack); the migrations and pages against a copy of the live database; a real provider and certificate through the pages (apply, gate, DNS); real production download of the block lists and country data was tried once on the test stack on 2026-11-29 and worked, but not through real traffic at 100 requests/s; IPv6 clients behind a front proxy at scale; statistics level 3 per host-year and the 90-day fold on real data; memory over days.

## For the security review

Per milestone the lists and the review findings (milestones 1 and 2, 3, 4, 5 and the fixes) are in the history file under "For the security review (milestone N)" and "Findings of the independent review ...": all worked off. Pointers: the gate (protected routes, sessions, hand-offs), the apps door `/api/apps/v1` (closed by the proxy except on the app's own hosts; keys, limits, the order of reasons with `limit_reached` before `name_unavailable`), the installer grant and home-only refusal (wave 1), custom routes (allow-list at every depth), the outbound rules (https only, same-host redirects, size and time limits), the statistics reader's bounds, the secret files (0440, group 1900), the guard in front of the main server, step-up before new DNS keys (AUTH-15).

## Open questions for the owner

- The order of the profile menu's items (desktop only).
- Sent to the JulOS chief on 2026-12-04: own addresses as a fixed list (built), ideas after 1.0, the JulOS sign-in test, public at 1.0, AI writes.
- A release (1.0) only with his yes.

Older history: [docs/history/STATE-until-2026-12-07.md](history/STATE-until-2026-12-07.md)
