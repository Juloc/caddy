# State: where caddy stands (hand-over page)

Every session updates this page at the end of its work. Short on purpose; the full log up to 2026-12-07 (all milestones, review findings, measured numbers) is in the history file at the end.

## Where it stands

- **Live: 1.0.0-dev.2** (since 2026-12-12, app container only; the proxy `caddy-proxy:dev-7a2214c` unchanged). Way back: the line `# way back:` in the server's compose file and the copy `.bak-dev-7a2214c`.
- **`dev` (2026-12-13, the chief after the move to Debian):** base **2.0.0**; the user test of 12 December worked off in three rounds ([USER-TEST-2026-12-12.md](USER-TEST-2026-12-12.md), "Fixes"): local time in the live log, readable routes table, clear field errors, in-use deletes, Schutz in four tabs, a domain as one page, settings as one page, the phone pill; round 3: a route has one view (no side panel), one "Speichern" that applies at once (at most 3 waiting changes, `proxy.apply`), delete at once with "Rückgängig" and a 30-day bin (`bin_items`, migration 028). PERF-01: `BuildCache` for the apply pages. README as the 1.0 product page; `store/install.json` (accepted by the Docker app from its v0.2.1-dev.1).
- **Checked (correction of 13 Dec evening):** the earlier "green" skipped every database test (no test stack, Caddy's own `scripts/test.sh`, now removed; lesson in LESSONS.md). With base's own throwaway database `dev` has **3 red tests** from round 3: `AppPageTests.Deleting_an_app_is_at_once_with_undo...`, `LiveChannelTests.A_person_may_have_four_streams_open...` (the fifth stream is no longer refused), `RoutePageTests.A_route_is_made_changed_and_deleted...` (no `then=apply` button). The migration test (1.0.0-dev.2 → dev and back, healthy) stands.
- **Not checked:** the undo links and the at-once apply in a real browser against a real proxy; Caddy inside the JulOS desk window; a fresh install from the store (refused by design: the fixed addresses come from the running proxy).

## Branches of 13 December evening (all pushed)

- `claude/caddy-bundle-all` = bundle1 + bundle2 + bundle3, the one to merge into `dev` once green:
  - `claude/caddy-bundle1`: DNS fixes D1-D10, gate/apps fixes G1-G5, G7, G8 (`AppDetail.WrongKeyCalls` is not drawn yet), phone slice 2 (settings and apps pages shorter).
  - `claude/caddy-bundle2`: proxy apply fixes X1-X10 + P5, statistics/routes fixes R1-R10 (the list of fixes: `docs/reviews/2026-12-13-FIXES.md`).
  - `claude/caddy-bundle3`: protection fixes P1-P4, P6-P9 (IPv6 blocks as /64 keys), phone slice 1 (protection pages), phone slice 3 (domain, domains, routes, route, apply, overview), stopgaps 3 and 9 removed (base does them).
  - Each bundle's own red tests were fixed (all were stale tests). **Quick check of the bundle of all (17:53): red, 5 tests**: the 3 of `dev` plus 2 new, not yet looked at: `ProtectionPageTests.A_block_by_hand_names_every_wrong_field...` (ProtectionPageTests.cs:235, an Assert.True) and `ShieldPageTests.Fetch_now_takes_what_the_sources_give...` ("2 networks" not found, ShieldPageTests.cs:105; probably phone slice 1's shorter protection pages or P8). Build ok.
- **Next, in order:** fix those 2 in `claude/caddy-bundle-all`; merge `claude/caddy-fix-devtests` into it; full check (with walkthrough) green; merge into `dev`; then the 375 px light/dark pass and new pictures to the coordinator.
- `claude/caddy-fix-devtests` (faed32a, not checked): test 1 (app delete/undo) fixed in the test (it counted the door calls' own audit rows); test 2 (the fifth live stream is not refused) open: find where base 2.0.0 keeps the per-person stream limit (`MapLiveStream`), a base fault goes to the base chief; test 3 (`then=apply` button of the route form) open: compare the form with `RouteForm.AtOnceMax` and `proxy.apply`.
- Not yet done in the bundles: the 375 px light/dark pass of every page for the owner's two faults (page length, text touching a badge), new pictures to the coordinator; CHANGELOG/DECISIONS lines of the builders (in their reports: the fixes are listed in FIXES.md).
- New stopgap in bundle3: `BadgeText` (Pages/Domains/DomainFrame.cs), a badge with a count, date or name; replaced by base ask 12 (Badge with values). Phone slice 2 waits for ask 12 too (foldable SettingsGroup with a summary).

## Ready for release?

**No.** No release while any stopgap is in the app (the owner, 13 December): 8 wait for base parts (3 and 9 removed in bundle3, BadgeText added), 1 is Caddy's own (the stores, step 2). No tag per fix; a dev pre-release only when another repository needs one. Design pictures go to the coordinator, the owner looks when he has time (sent on 13 December: routes, a route on the phone, a domain page, Schutz → Regeln).

## Next step, in order

1. Stopgaps (the owner's order of 13 December: none in a release): 9 wait for base parts (list in `handover/base-asks.md`, "Stopgaps to replace"; base tells each tag), switch to each as it lands and remove Caddy's copy.
2. The stores onto the request's connection ([PLAN-STORES.md](PLAN-STORES.md)): waits for base ask 10 (a shared read interface of `SqlScope` and `SqlTx`); then slices Apps, Protection, DNS in parallel, then Proxy.
3. The route tools into the base's AI-changes part (TOOL-06) after the stores.
4. Renew the screenshots (`dev/screenshots.sh`; the list is in the README branch's report: domain, protection, routes, statistics, overview, apps); then 1.0 with the owner's yes, and the public repository from a fresh history after a scan.

## How to start, test, publish

- Run: `docker compose up -d --build`; the test Caddy: `docker compose -f docker-compose.yml -f dev/test-caddy.yml build caddy-test && dev/confirm.sh` (run the proof again after any change of the Caddy version or image). Tests: `base/tools/check.sh --quick` (it starts its own PostgreSQL); `go test ./guard/...`; before a push `base/tools/check.sh` (last line `check: green`); drift: `scripts/check-app.sh <app> --head`. Dev scripts in `dev/` (`login.sh`, `forms.sh`, the smoke scripts, `measure.sh`, `demo.sh`) run only against the local test stack.
- **The real proxy is production: development touches only the test Caddy.** Release (`dev` into `main`, tag, GitHub Release, deploy) only with the owner's yes.
- Machine (since 13 December): Debian in WSL; heavy jobs only through `devq nice -n 10`; builders run `check.sh --quick`, the chief the full check once before a merge into `dev`.

## The demo

`dev/demo.sh` (run once on a fresh test stack, about ten minutes; not idempotent) makes a provider (fake DNS), `example.com` and `example.org`, 16 routes of every kind, an app grant with two routes, DDNS jobs, blocks, both block lists, countries, then applies; `dev/demo-traffic.py` writes about 24 600 access-log lines of 14 days in pieces of 400 lines (one 2 MB batch ran the statistics file out of its 256 MB). `node dev/screenshots.mjs` takes the pictures (listed in `docs/screenshots/README.md`). Not checked: a stack not made from scratch, other Chromium versions, wide dark and phone light pictures.

## Known deviations and open points

- **Memory:** 1.0 is about 5 to 10 MB (5 %) above 0.x measured the same way (226 MB RSS, 90 MB anonymous after the page loads); no container limit is enforced on the dev machine and no Compose file sets one ([migration-1.0.md](migration-1.0.md), "Memory, 0.x against 1.0"). Measured budget (history, "Statistics in DuckDB and the measured budget"): idle CPU 0.107 % over 300 s (at the edge of the 0.1 % target), idle anonymous memory 46 MB, PostgreSQL 53 MB, 100 requests/s 0.44 % of a core, 1 M lines backlog 17.8 % of a core. The Dockerfile's frugal-memory settings and DuckDB's 256 MB `memory_limit` (64 MB made a cycle after a fold fail forever) are justified there.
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
