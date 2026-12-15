# State: where caddy stands (hand-over page)

Every session updates this page at the end of its work. Short on purpose; the full log up to 2026-12-07 (all milestones, review findings, measured numbers) is in the history file at the end.

## Where it stands

- **Live: 1.0.0-dev.2** (since 2026-12-12, app container only; the proxy `caddy-proxy:dev-7a2214c` unchanged). Way back: the line `# way back:` in the server's compose file and the copy `.bak-dev-7a2214c`.
- **`dev` (2026-12-13 night):** base **2.0.1-dev.7** (feed rows carry `Words` and the moment; base writes the time in the reader's zone, so Caddy's `LogFeed.Clock` stopgap is gone); before that base 2.0.0; the user test of 12 December worked off in three rounds ([USER-TEST-2026-12-12.md](USER-TEST-2026-12-12.md), "Fixes"): local time in the live log, readable routes table, clear field errors, in-use deletes, Schutz in four tabs, a domain as one page, settings as one page, the phone pill; round 3: a route has one view (no side panel), one "Speichern" that applies at once (at most 3 waiting changes, `proxy.apply`), delete at once with "Rückgängig" and a 30-day bin (`bin_items`, migration 028). PERF-01: `BuildCache` for the apply pages. README as the 1.0 product page; `store/install.json` (accepted by the Docker app from its v0.2.1-dev.1).
- **Checked (13 Dec, 22:30):** `dev` is green on GitHub with the full test run (base's `check-gh.sh`, run 49166181722): the 3 red tests of round 3 were stale tests (the app delete/undo count, base decision 526 raised the live streams per person to 12, the route form has one "Speichern" without `then`). The walkthrough and a browser look were not run. The migration test (1.0.0-dev.2 → dev and back, healthy) stands.
- **Not checked:** the undo links and the at-once apply in a real browser against a real proxy; Caddy inside the JulOS desk window; a fresh install from the store (refused by design: the fixed addresses come from the running proxy).

## 14 December: the bundles are in `dev`

- `claude/caddy-bundle-all` (bundles 1-3: DNS D1-D10, gate/apps G1-G8, apply X1-X10 + P5, statistics/routes R1-R10, protection P1-P9, phone slices 1-3) plus `dev` are merged into `dev` through `claude/caddy-bundle-finish`; green on GitHub (run 49241275814, the build workflow with all tests). Its 2 red tests were stale (IPv6 blocks are stored as /64 keys since P3; the block-list rows no longer show the network count, 00a1f8b).
- Layout pass at 375 and 1440 (light; dark only partly looked at): phone route rows wrap, compact block-list rows, row buttons keep padding, wide routes table no longer cuts reachability or the redirect target. Pictures: side-session notes, `caddy-shots/finish/` (23 pages x 375/1440 x light/dark).
- Still in from bundle3: `BadgeText` (base ask 12).
- Not checked: the full walkthrough (only base's quick check and GitHub's run), 375 dark and 1440 dark of every page, a real proxy.
- **Routes look-over of 14 Dec (in dev, green on GitHub):** (3) done: a redirect target breaks only after "/", "?", "&", "." or before "{", and a {placeholder} never splits (parts are inline-blocks, a placeholder is a nowrap span; base has no `<wbr>` to write); (4) done: the list's State cell shows only "Off" and "Waiting", a route that is on and applied shows no tag (the route panel and page keep all three states). (1) is no fault: the sidebar is `position: sticky` with `height: 100dvh` in base's shell and only looks short in a full-page screenshot (a viewport picture at 1280x900 scrolled down shows it). (2) works as designed in base: the chip row is base's swipe row with its soft edge (Swipe.js); a stronger fade would change every app's look, so it waits for the owner's yes, not done. Pictures: side-session notes, `caddy-shots/routes4/` (no picture shows "Off" or "Waiting": the demo has no such route).
- **Notices and widget (14 Dec, branch `claude/caddy-notify`, merged with dev bd88507):** a target that has not answered for 5 minutes, and a certificate that is expired or has fewer than 14 days left, are told to everybody with the role admin through base's `Notifier` (bell, phone push) AND base's hub outbox (`HubMessages`, `SendsHubMessages = true`, JulOS collects them; the owner chooses per app there). One warning per outage and one "answers again"; a certificate at most once a day, the later replaces the earlier (Key). What is told lives in the table `notify_told` (migration 030), so a restart repeats nothing. Code: `Logic/Notify/NotifyRules.cs` (pure), `NotifyRound.cs`, `Workers/Notify/NotifyBackground.cs` (a round a minute). Widget "Proxy status" at `/widgets/status` (1x1, 2x1, 2x2; `Pages/Widgets/StatusWidget.cs`). Texts: `notify.*`, `widget.*`. Not checked: a real hub receiving the messages, a real phone push, the widget inside the JulOS desk; the texts use the default language (the hub has one text per message, the bell's text is not per person).
- **Path reachable from abroad (14 Dec, branch `claude/caddy-abroad-webhook`, not merged):** a route can name one exact path where only a POST skips the country rule (migration 029, `routes.abroad_path`; the block list still applies; `docs/ARCHITECTURE.md` section 12). Checked on the test Caddy (a POST from a refused range passes, a GET and every other path or host are refused, a block-listed address is refused), the pure and page tests, pictures in the side-session notes (`caddy-shots/abroad/`). Not checked: the full check and the walkthrough, a real proxy.
- **Adopt (15 Dec, branch `claude/caddy-adopt`, not merged):** an installer's PUT with `"adopt": true` takes a hand-made route over (same upstream, or target down 24 h by the probe; section 13 "Taking over a route"), recorded in the history as "Taken over by <app>"; the refusal adds `why` (`held_by_hand`/`held_by_app`); the proposal takes `?upstream=` and answers `adopt: true`. Tests: AdoptRuleTests, AdoptFlowTests (green with the app, installer and revision-words tests). Not checked: the full check and the walkthrough, a real proxy, the Docker app's side.
- **Installer limits and moves (15 Dec, branch `claude/caddy-installer-limit`, not merged):** a PUT of an installer for a new host whose upstream the same grant holds once is a move: free of `max_routes` (one over) and of the new names, one change, audit `moved` (ARCHITECTURE section 13); installer defaults 100 / 30 / 100 (app 20 / 20 / 100); migration 031 raises an installer grant with exactly 5 routes and 5 new names (the live one) to 100 / 30 / changes at least 60; the app's page shows "Routes: n of max" and the day's use. Tests: AppRuleTests, InstallerFlowTests, AppPageTests (green with the app, installer, adopt and page-budget tests). Not checked: the full check, the page at 375 px and wide in a browser, the migration against a copy of the live database.
- Base 2.0.1-dev.13 (14 Dec): no more update note (base decision 742). The route edit fault the coordinator saw at 1024x768 (footer cut, nothing scrolls) is not reproducible: plain Chromium at 1024x768 and at 375 scrolls to the footer (dev/screenshots.mjs, route-edit-*); it was seen only with the viewport emulated in the desktop app's browser pane. Dropped.
- Base 2.0.1-dev.12 (14 Dec) keeps the padding of a phone row button with a plain word (decision 741, built by Caddy in base); Caddy's override in `Protection.css` is gone.
- **Then:** the owner walks through every page (dev, local test stack with `dev/demo.sh`). Then stopgaps (below), then a 1.0 release only with his yes.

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
- **Fixed on 13 Dec night (from the demo findings):** the DDNS cast fault (`DdnsStore.NextDueAsync` reads `DateTime` as UTC, test in DdnsTests) and the statistics backlog (batch 1 MiB; after a DuckDB out-of-memory the next batch is half, `AccessLogReader.NextBatch`, test in BatchSplitTests). Not checked: a real 14-day backlog against DuckDB.
- **Risk to check on the server:** the Docker gateway address for home-only routes (docs/ARCHITECTURE.md section 13, DECISIONS.md).
- Decided: the one existing mini-site lives in `pages`; the old statistics are moved into 1.0, not reset (DECISIONS.md); warnings and the hub widget: the next slice above (the owner, 14 Dec).

## Not verified

The wave-1 pages in a browser; `base/tools/check.sh` and the walkthrough on wave 1 (no Docker on that build machine); a real proxy answering 403 outside the home ranges (only the configuration's shape is tested); the hub sign-in together with JulOS; a real certificate order since 0.3.0 (the test stack uses its internal issuer); the new logo on a real phone's home screen; the owner's report that a block made by hand did not show in the list on live 0.3.0 (did not happen on the test stack); the migrations and pages against a copy of the live database; a real provider and certificate through the pages (apply, gate, DNS); real production download of the block lists and country data was tried once on the test stack on 2026-11-29 and worked, but not through real traffic at 100 requests/s; IPv6 clients behind a front proxy at scale; statistics level 3 per host-year and the 90-day fold on real data; memory over days.

## For the security review

Per milestone the lists and the review findings (milestones 1 and 2, 3, 4, 5 and the fixes) are in the history file under "For the security review (milestone N)" and "Findings of the independent review ...": all worked off. Pointers: the gate (protected routes, sessions, hand-offs), the apps door `/api/apps/v1` (closed by the proxy except on the app's own hosts; keys, limits, the order of reasons with `limit_reached` before `name_unavailable`), the installer grant and home-only refusal (wave 1), custom routes (allow-list at every depth), the outbound rules (https only, same-host redirects, size and time limits), the statistics reader's bounds, the secret files (0440, group 1900), the guard in front of the main server, step-up before new DNS keys (AUTH-15).

## Open questions for the owner

- The order of the profile menu's items (desktop only).
- Sent to the JulOS chief on 2026-12-04: own addresses as a fixed list (built), ideas after 1.0, the JulOS sign-in test, public at 1.0, AI writes.
- A release (1.0) only with his yes.

Older history: [docs/history/STATE-until-2026-12-07.md](history/STATE-until-2026-12-07.md)
