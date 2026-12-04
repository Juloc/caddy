# Moving Caddy to base 1.0: the pilot, one current document

The pilot of base 1.0 (branch `migrate-1.0`, 2026-12-01), on **base `1.0.0-dev.4`** (the copy in `base/`). Nothing is pushed, tagged or deployed. This is a work note: it goes away when Caddy is released on 1.0. Decisions: [DECISIONS.md](DECISIONS.md), "The move to base 1.0" and "The closing merge".

## Done

- Every page is a server-rendered C# component and every operation a service of the three layers: Providers; Domains and the DNS tab; Routes and Apply; Apps and the gate's pages; the Overview with its live regions; Protection (seven tabs) with the block lists and countries; Statistics; the person's `/settings` and the proxy's `/settings/proxy`. The gate's and the apps' doors stay raw under their own door guard.
- The groups are merged (D, C, E into the pilot's branch); the menu is Overview, Routes, Domains, Providers, Apps, Protection, Statistics, Settings at the foot; `/` leads to `/overview`; every link between the groups answers (`MergedPagesTests`).
- `base/` is `1.0.0-dev.4`; the stopgaps dev.3 and dev.4 cover are gone (see below). The 0.x kit is gone: `wwwroot` holds the icons only. The import is deleted (migration 005 stays). 168 unused text keys removed.
- `base/tools/check.sh` is **green** (see "The check on the merged state").

## Left before Caddy could be released on 1.0

1. The base released as 1.0.0 (now a pre-release): `scripts/sync-base.sh` to it, then the check again.
2. The migrations and the pages tried against **a copy of the live database** (migration 017 on old data was never run; the list pages at the size of the real data).
3. A real proxy, provider and certificate through the pages (the apply, the gate through a protected host, DNS writes, the live regions under real traffic: only made-up data, fakes and the test proxy so far).
4. **Memory** (2026-12-01, measured again, 0.x and 1.0 by the same method; see "Memory, 0.x against 1.0" below). Verdict: **fits by what a limit would count (anonymous plus shared memory: 121 MB after the page loads), but a 192 MB container limit cannot be enforced or tested on this machine**, and no Compose file of this repository sets one (the 192 MB is `DOTNET_GCHeapHardLimit`, the managed heap's own ceiling).
5. **The dev scripts** are all on `dev/forms.sh` and all pass, each on a fresh throwaway stack (project `caddy-v1-pilot`, the test proxy, the fake DNS; 2026-12-01): `smoke.sh` ALL OK (44), `smoke-gate.sh` ALL OK (36), `smoke-protection.sh` ALL PASSED (31), `smoke-lists.sh` ALL PASSED (61), `smoke-apps.sh` ALL OK (44), `smoke-dns.sh` ALL OK (46), `demo.sh` ran to its end (exit 0, no failed step; it was only syntax-checked before). The four claims that failed in the round before were faults of the scripts, none of the move: (1) **no-overlap rotation** and its neighbour "the old key still works": `grant_rotate` puts the new key into `KEY`, so the claims tested the key that was just made; both now test the key that was rotated away (and the one before it must be gone too); the pages behave as 0.x did (`RotateKeyAsync` is unchanged and the page posts `overlap=no`); (2) **proxy still serves after the delete**: the claim wanted a 404, but this test proxy (Caddy 2.11) has no certificate for a name without a route and refuses the handshake (curl 000); the same claim fails the same way on the 0.x code with the same proxy image; it now accepts 404 or 000, never a 200, and needs another host of the owner's to answer so a dead proxy is not taken for a removed route; (3) **the provider test page's ok marks**: `grep -c` counted lines and the page is one line; it counts the marks; (4) **`stateDetail`**: the JSON leaves a null out (a plain `d["stateDetail"]` is a KeyError) and the claim `||`-passed when its wait timed out; the wait is its own claim now. The scripts depend on each other's leftovers (the domain `example.com` and the settings): run each on a fresh stack (DEVELOPMENT.md). Earlier running found five faults of the never-run `forms.sh` helpers (the route form needs `certSource`, a post needs a body, the gate's refusals are redirects, the pages speak the browser's language), all fixed.
6. The README pictures renewed (`dev/screenshots.sh` or the walkthrough's `--pictures`); the German texts of the new pages read by the owner.
7. The statistics part's shift on a phone (0.039, seen with real data) not reproduced with made-up data; the skeleton is 1 720 / 2 400 px now (not measured against a full statistics file).

## Trial against a copy of the live database (2026-12-03)

The 0.4.0 image ran on the server against a copy of the live database, sealed off: a throwaway `postgres:18.6` without any network, the app sharing only its loopback (`networkMode: container:`), a copy of the app's data volume (so provider keys decrypt), and no proxy socket. Results:
- `Database ready, 13 migration(s) applied` (27 to 40), the app healthy, no warning or error in its log over about a minute (background jobs had no network on purpose).
- Every table of 0.3.0 has the same row count after the move (routes, domains, revisions, blocks, the DNS provider and all others). Only `schema_migrations` grew, and the new tables are empty.
- Not checked: the pages at the size of the live data (a sign-in was not possible on the sealed copy), and the configuration 0.4.0 sends to the proxy on its first apply.
- The way back stays: the images 0.3.0 and the dump of that evening (volume `caddy_rehearsal_dump` on the server). Dockhand answers on the host's port 3000 without Caddy, but needs a sign-in there.

**The real update (2026-12-03, 20:14 German time).** A fresh dump (`pre-040.dump` in the same volume), then a guard container on the host network with the Docker socket and the 0.3.0 stack file: after the deploy it asked JulOS's health through the proxy and the app's health every 10 s, and would have put back the dump and the 0.3.0 containers on its own after about 7 minutes without success. Result: 13 migrations on the live database, the app healthy after 11 s, the proxy answering at once, `GUARD-OK` after a minute; every site of the proxy answers. The guard was removed; the volume with both dumps stays for 14 days (until 2026-12-17).

## Memory, 0.x against 1.0 (2026-12-01)

Method, the same for both: the app image run alone (`docker run`, the same `postgres:18.6`, a throwaway database each, the images as the Compose file builds them: 1.0 from `migrate-1.0`, 0.x from a throwaway worktree of the `dev` branch at 40f0bb8), sign-in through the dev login, the made-up rows of `scripts/walkthrough-seed.sql` (on 0.x two statements failed for a table 0.x does not have), then 21 views five times: on 1.0 the pages (overview, routes, history, domains, a domain's DNS, certificates and DDNS tabs, providers, apps, the Protection tabs, statistics, settings, apply, people), on 0.x the same views as its API reads plus the shell and two scripts (an approximation: 0.x draws in the browser, so its server never renders a page; one 0.x read, `/api/protection/span`, answered 400 for want of its parameter). Read from `/proc/1/status` and `smaps_rollup` inside the container (the app is PID 1). MB.

| | 0.x | 1.0 |
|---|---|---|
| after start, +20 s: RSS / anonymous / file-backed / shared | 182 / 62 / 98 / 21 | 185 / 60 / 102 / 22 |
| after sign-in | 177 / 53 / 99 / 24 | 182 / 54 / 102 / 25 |
| after the 21 views five times | 212 / 85 / 100 / 27 | 223 / 90 / 103 / 30 |
| a minute idle after that | 216 / 86 / 101 / 28 | 226 / 90 / 103 / 31 |
| peak RSS (the start) | 246 | 249 |

- **(b) Settings.** Both images carry the same environment, and the Compose files are identical: `DOTNET_gcServer=0`, `DOTNET_gcConcurrent=0`, `DOTNET_GCConserveMemory=7`, `DOTNET_GCHeapHardLimit=0xC000000` (192 MB), `DOTNET_GCgen0size=0x400000`, `DOTNET_TieredPGO=0`; the base's `IdleTrim` and `Memory.GiveBack` are in both (0.x base 0.4.11, 1.0 base 1.0.0-dev.4). **Nothing was lost in the move.** The Dockerfiles differ only by the copy of `ui/`.
- **(a) Like for like:** 1.0 is about 10 MB (5 %) above 0.x in every row. The runtime and its libraries dominate (about 100 MB file-backed in both). The old figure of 114 to 116 MB in STATE.md was another build and runtime; on this machine and this image 0.x idles at 182 MB RSS.
- **(c) Anonymous against file-backed.** After the page loads 1.0 holds 90 MB anonymous, 31 MB shared and 103 MB file-backed (the runtime's, DuckDB's and the assemblies' mapped pages). A cgroup limit counts anonymous and shared memory as pressure and can take clean file-backed pages back, so the number a 192 MB limit would act on is about 121 MB, not the 226 MB of RSS. The peak RSS of 249 MB at the start includes about 100 MB of file-backed pages; the anonymous part of it cannot have been above about 150 MB. `DOTNET_GCHeapHardLimit` caps only the managed heap.
- **Can the limit be enforced here? No.** `docker info` says `Cgroup Driver: none` (cgroup v2, `cgroupns`); `docker run --memory 64m --memory-swap 64m alpine` shows `memory.max` of 12 GiB inside and let a 200 MB allocation (`head -c 200000000 /dev/zero | tail -n 1`) succeed. `docker stats` therefore shows the machine, not the container.
- **Verdict: fits by the numbers, cannot be told by a test here.** No Compose file of the repository (`docker-compose.yml`, `deploy/stack/docker-compose.yml`) sets a container memory limit at all; if the deployment has one, it is set outside this repository and must be tried where cgroups work, with the figures above (anonymous 90 MB, RSS 226 MB, peak 249 MB) in hand.

## Stopgaps (CODE-07)

Gone with 1.0.0: the `FormState.Empty` workaround of `/settings/proxy` (every card is a `SettingsGroup` with its `Id`; only the posted card shows what was entered and its failure; `SettingsPageTests` post `_form` as the browser does); the period chips of Protection for the base's `SpanChooser` with the four spans (today, 7, 30, 90 days; the address says `span=`, not `p=`, and `span=today` is the default; the chips read "7 d" like the statistics'); the chart wrapper of Protection (`RefusedChart`) for `ChartSeries.Keyed` (the hour's tip is `TitleKey` `pr.hour_span` with `TitleValues` from/to since base 1.0.1: "00–01 Uhr" / "00–01 h"; a day's tip is its date). Gone with dev.4 (the last round, `base/` renewed with `scripts/sync-base.sh --pre`): `GateCard` for the base's `AuthCard` (the gate's visit names its host under the sign-in card through `SignInHost`, from the server's own memory: `Gate/GateVisits.cs`); `ListCard` for `SettingField.List` in the base's `SettingsGroup`; Caddy's `CheckList` for the base's (the domains of an app's form, and now the continents and the countries of the country rule, whose ticked values are read against what the form offered); `LiveRegions.js`, `LiveRoot` and `LiveRegion` for the base's `LiveRegion` (the overview's three regions and its feed name one stream address, so the base opens one connection); `StatBox` for `NumberBox` with a text value and a change; the menu badges of the overview's own read for `IMenuBadges` on every page; `ChartSeries.Tone` for the colour numbers of the two charts; `SpanChooser` for the chips of the statistics' period; the row switch of the protection rules by key (the fixed all-zero ids are gone); the statistics part's skeleton of 1 720 / 2 400 px (the base allows 3 200). Gone with dev.3: the two timelines of our own (the revisions, the DNS changes) for the base's `Timeline`; the hand-written one-button forms for `PostButton`; the two `target` attributes for `NewTab`; the CSS on the all-zero id for `TableActive.Has` and `TableSelection.Choosable`; the head actions moved under the tabs; the hand statement for the protection settings for `SettingsRead`.

How the menu's badges are filled (`Live/MenuCounts.cs`, a singleton behind `IMenuBadges`; the shell asks it on every page and it answers from memory, no await): four counts (certificates that run out, certificates in trouble, DDNS jobs that need a look, blocks of the last day). They are unknown until the first read, and a badge is never wrong: none shows until then. They are read **at the start of the app** by `MenuCountsBackground` (the same statements as the overview's read, on a connection of its own), again **when something says it changed** (the proxy's `Touched` event, a committed write, the end of an apply, the protection's live view, a block made or released: `Poke`, at most one read in a few seconds), **once a minute** for what nobody tells (a certificate that comes closer, a block that ages out of the last day), and **by every read of the overview**, which has the numbers anyway.

Gone with base 1.1.0 (the sync of 2026-12-02): the CSS for the head of a table group (`.t-ghead`, `.t-gname`) and for a notice with a button (`.notice .cluster`); the plain text in the hint of the proxy's address fields (they show the default as a placeholder, `SettingField.PlaceholderValue`); the bin on confirmations that are no delete (`Confirm.IconName` names the icon); the chart's palette numbers for the block lists and "Blocked" (the tone `neutral`). The plain legend of Protection's chart is gone: the legend hides a layer. Gone with base 1.1.1: the place of `/settings/connect` in `CaddyHost` (1.1.0 named a text only its start app has). New and staying until the stores move to one connection: the declared `[Budget(Trips = ...)]` of `/apply`, `/apply/back/{id}`, `/protection/lists`, `/protection/countries`, `/gate/{data}` and the parts `/domains/{id}/dns/records` and `/protection/guard` (base 1.0.2 counts the stores' own connections). Changed with base 1.2.0 (the sync of 2026-12-02): every service of the areas User and Admin carries `[Tool]` (37, ten of them `Main = true`) or `[NoTool("why")]` (83); the dangers are declared (`Dangerous` on deletes, applies, blocks, trusts and the rights of apps; the two provider services with a step-up are `Critical` by it); the two provider pages (`/providers/new`, `/providers/{id}/edit`) meet their step-up in the one service they call, so "press once" after the proof repeats nothing else; no door has a streaming endpoint, so `ApiDoor.Key` is not needed (the live streams are `MapLiveStream`, not `[ServiceEndpoint(Stream = true)]`).

Stay, each marked `// stopgap: belongs in base (CODE-07)` in the code unless it is a limit of the base noted here:

- `RevisionWords` (the reason and the actor of a revision as plain strings, with a private `Say` and a `Plural`): `TimelineWords` is gone since base 1.0.1 (the timelines of the routes' history and the DNS history use `TitleParts`, `MetaParts` and `Words.Key`, `Words.Count`, `Words.Data`). What stays: the overview's `FeedItem` takes plain strings, and a reason joins its items with "; " where a `Words[]` joins with " · ".
- `ReadHead` and the other `Op.Execute` services (the stores open their own connections and the background services share them; `PlanApply` stays Execute).
- `guard.trustedProxy` and `protection.allowlist` **have pages now** (finding N6, closed): the own addresses are added on `/protection/exceptions/own` (button "Own address" on the exceptions page; removed there one by one as before), the front proxies on `/protection/proxies` (a card "Front proxies" on the rules page, under the guard's state, leads to it). Both are `protection.write`, both go through the setting's own rule (`AddAllowed`; `SaveProtectionSettings`), a wrong value stands at its field and nothing is saved, and both say that the change takes effect with the next apply. The dev scripts set them through these forms (`proxies_set`, `allow_set`, `allow_clear`); `db_setting` is gone.
- `formaction` is not used: nothing needs one form to post to two pages; the dialogs' `do` buttons post to their own page.

## The check on dev.4 (2026-12-01)

**Last run (after the open faults were closed): `check: green`**: build, file rules, page budgets ok; tests ok (972 tests, 1 skipped: 971 passed); walkthrough ok (1 200 views, 0 faults, slowest load 391 ms; the two new pages are on its list). Looked at (phone, light and dark): the rules page with the "Front proxies" card, `/protection/proxies`, the exceptions page with its two buttons; nothing clipped. The text below is the run before.

`BASE_REPO=<the base's 1.0 worktree> base/tools/check.sh` (the default base repository on the machine still has the 0.x `check-app.sh`, which reports 113 spurious differences): build ok (4 s), file rules ok, page budgets ok, tests ok (969 tests, 1 skipped: `scripts/test.sh` run in full: 968 passed), walkthrough ok (1 176 views, 0 faults, slowest load 384 ms), **`check: green`**. Over 30 ms: only the statistics' part walked as a page (`/statistics/view` 35 and 36 ms); parts over 100 ms: none (the largest, `/apply/live`, 60.5 ms). Looked at (phone, light: overview, protection, exceptions, countries, providers, apps, DDNS, statistics, the gate's refusal card): the badge of Domains shows on every page; Release and Remove stay beside their rows; the DDNS row's text clipped under a main action button, so pause and resume stay quiet icons there (the job's own page has them); nothing wider than its window. Pictures of 27 pages at phone and wide, light and dark, were made with `--full-page`; the dark and wide ones and the other phone pages were not looked at one by one.

## The check on the merged state (dev.3, before)

`base/tools/check.sh` on the merged state (a debug build, a throwaway PostgreSQL, the made-up rows of `scripts/walkthrough-seed.sql`; 2026-12-01):

- build ok; file rules ok (`check-app.sh --pre`: clean); page budgets ok; tests ok (967 tests, 1 skipped: the read-cost measure needs `CADDY_MEASURE`); walkthrough ok (1 092 views at 375, 820 and 1 440 px, light and dark, with and without script: no page wider than its window, no console error, no failed request; the largest layout shift 0.012, on the phone view of `/protection/rules`). **`check: green`**.
- Over 30 ms (named, not red): `/apply` 39 ms, `/apply/back/{id}` 39 ms (both build the plan of the whole data in Execute), `/statistics?period=all&host=...` 35 ms. Parts over 100 ms: none (the largest, `/apply/live`, 81 ms; `/statistics/view` 60 to 79 ms).
- The Docker image builds from the root `Dockerfile` (532 MB); it was not run.
- Looked at (phone pictures of the overview, routes, a domain's routes tab, the route history, the proxy's settings, statistics): the DDNS tile reads "Error, trying again" on its red tile; the timeline's cards fold; the head of a domain carries "+ Route"; nothing clipped or wider than the window.


## Endpoints to services (phase 1)


76 mapped endpoints of 0.x. Result: **67 services** in `Service/` (the providers' reads and writes are written for 1.0, the other 55 are `Op.Execute` wrappers over the stores), **3 raw door endpoints of the gate** and **5 of the apps' door** (they stay, under their own `ApiDoor`), **5 server-sent streams removed**
(they come back with their pages), 1 catch-all of the apps' door (stays). 15 services keep a JSON address (`[ServiceEndpoint]`).

| 0.x endpoint | 1.0 service (area, op, permission) | JSON address kept |
|---|---|---|
| GET /api/dns-providers | `ReadProviders` (User, Read, proxy.read); the page reads `ReadProviderList` (Admin, Read, dns.read) | no |
| POST /api/dns-providers | `CreateProvider` (Admin, Write, dns.write, **step-up dns.provider**) | no |
| PUT /api/dns-providers/{id} | `UpdateProvider` (no keys) and `ReplaceProviderKeys` (**step-up dns.provider**), both Admin, Write, dns.write | no |
| DELETE /api/dns-providers/{id} | `DeleteProvider` (Admin, Write) | no |
| POST /api/dns-providers/{id}/test, /test-write | `TestProvider`, `TestProviderWrite` (Admin, Execute, dns.write) | no |
| GET /api/dns-providers/{id}/calls | `ReadProviderCalls` (Admin, Read, dns.read); `ReadProvider` (one with calls, states, domains) | no |
| GET, POST /api/domains | `ReadDomains` (User, proxy.read), `CreateDomain` (Admin, proxy.write) | no (an address with an id cannot stay; list reads and the create could, see findings) |
| PUT, DELETE /api/domains/{id} | `UpdateDomain`, `DeleteDomain` | no |
| GET /api/routes, GET /api/routes/{id} | `ReadRoutes` (User, **Read**, proxy.read; the page of the list), `ReadRoute` (User, **Read**) | no |
| POST, PUT, DELETE /api/routes[/{id}] | `CreateRoute`, `UpdateRoute`, `DeleteRoute` (Admin, **Write**, proxy.write; a custom route's text goes to `CheckCustomRoute` first, Execute), `SetRouteActive`, `SetRoutesActive`, `DeleteRoutes`, `SetDomainActive` (Write) | no |
| GET /api/proxy/status | `ReadProxyStatus` (User, Execute, proxy.read) | **GET /api/proxy/status** |
| POST /api/proxy/preview, /apply | `PreviewApply`, `Apply` (Admin, Execute, proxy.apply; the JSON addresses stay); the pages use `PlanApply`, `ReadApplyLive`, `StartApply` (Admin, Execute) | **POST /api/proxy/preview**, **POST /api/proxy/apply** |
| GET /api/certificates, POST /api/certificates/check | `ReadCertificates` (User), `CheckCertificates` (Admin, proxy.apply) | no |
| GET /api/revisions, /{id} | `ReadRevisions`, `ReadRevision` (User, Execute, proxy.read; the JSON address stays); the pages read `ReadHistory`, `ReadRevisionPage` (Admin, **Read**, proxy.read) | **GET /api/revisions** |
| POST /api/revisions/{id}/preview, /back-to | `PreviewBackTo`, `ApplyBackTo` (Admin, Execute, proxy.apply) | no |
| GET /api/dns/{domainId}/records | `ReadDnsRecords` (Admin, Execute, dns.read) | **GET /api/dns/{id}/records** (the address is unchanged) |
| POST /api/dns/{domainId}/preview, /apply | `PreviewDnsChange`, `ApplyDnsChange` (Admin, Execute, dns.write) | **POST /api/dns/{id}/preview**, **POST /api/dns/{id}/apply** (unchanged) |
| GET /api/dns/changes, POST /changes/{id}/undo-preview, /undo | `ReadDnsHistory`, `PreviewDnsUndo`, `UndoDnsChange` (Admin, dns.read / dns.write) | no |
| GET /api/ddns-jobs | `ReadDdnsJobs` (User, Execute, dns.read) | **GET /api/ddns-jobs** |
| POST /api/ddns-jobs/preview, POST, PUT, DELETE /{id}, POST /{id}/resume | `PreviewDdnsJob`, `CreateDdnsJob`, `UpdateDdnsJob`, `DeleteDdnsJob`, `ResumeDdnsJob` (Admin, Execute, dns.write) | no |
| GET /api/gate/check, /accept, /out | raw door endpoints, unchanged guard (`ApiDoor`, gate secret) | **stay** (the redirect target changed: `/gate-denied/<code>`) |
| POST /api/access/ticket | `IssueGateTicket` (Admin, Execute, proxy.read) | no (the gate page asks it) |
| GET, PUT, DELETE /api/apps/v1/routes/{host}, GET /routes, GET /grant, catch-all | raw door endpoints, unchanged guard (`ApiDoor`, app key, 1 kB, own rate limit, own audit) | **stay** |
| GET /api/app-grants, /{id}; POST, PUT /api/app-grants; POST /enabled, /rotate-key; DELETE | `ReadGrants`, `ReadGrant`, `CreateGrant`, `UpdateGrant`, `SetGrantEnabled`, `RotateGrantKey`, `DeleteGrant` (Admin, Execute, apps.manage) | no |
| GET /api/protection, /span | `ReadProtection`, `ReadProtectionSpan` (Admin, Execute, protection.read) | no |
| GET, POST /api/blocks; DELETE /{id}; POST /{id}/trust | `ReadBlocks`, `CreateBlock`, `ReleaseBlock`, `TrustBlockedAddress` (Admin, Execute, protection.read/write) | **GET, POST /api/blocks** |
| POST /api/protection/reload-limiter | `ReloadLimiter` (Admin, Execute, protection.write) | no |
| GET, POST /api/protection/trusted; DELETE /{address} | `ReadTrusted`, `AddTrusted`, `RemoveTrusted` | no |
| GET /api/shield, POST /refresh, GET /country | `ReadShield`, `RefreshShield`, `LookupCountry` (Admin, Execute, shield.*) | **GET /api/shield**, **POST /api/shield/refresh**, **GET /api/shield/country** |
| GET /api/stats, /hosts | `ReadStats` (Admin), `ReadStatsHosts` (User) (Execute, stats.read) | no |
| GET /api/stats/reader, POST /maintain | `ReadReaderStatus`, `MaintainStats` (Admin, Execute, stats.read / stats.write) | **GET /api/stats/reader**, **POST /api/stats/maintain** |
| POST /api/import/preview, /run | `PreviewImport`, `RunImport` (Admin, Execute, proxy.write) | deleted (the import is gone) |
| GET /api/stats/live, /api/live/overview, /protection, /stats | **back on the base's live channel** (`MapLiveStream`): `/api/live/overview` (signals of the overview's regions and the rows of its feed of changes, `proxy.read`), `/api/live/log` and `/api/live/log-all` (the rows of the live log without and with the owner's own requests, `stats.read`); `/api/live/protection` comes with its page; the numbers per host of `/api/live/stats` are read by the statistics part when the page is asked | no |
| GET/PUT/DELETE /api/instance-settings, /api/auth/*, /api/people, /api/hub/* | the base's (services and pages of 1.0) | the base's |

## The tests, 0.x to 1.0 (phase 1)


Totals at phase 1: 798 tests, all green (`dotnet test` against a throwaway PostgreSQL 18.6, container removed afterwards). Of the 24 test files of 0.x, 21 are unchanged in meaning (they test the stores, rules and services below the endpoints against a real PostgreSQL schema); what changed:

| 0.x test | 1.0 test | Same meaning |
|---|---|---|
| `EndpointTests.Every_endpoint_that_changes_something_demands_the_administrator` | `ServiceTests.Every_service_that_changes_something_demands_the_administrator` (reads the services of the real host; the list of reads open to every role is closed) | yes, stricter: a new service is admin-only unless it is on the list |
| `EndpointTests.Everything_lives_under_api_so_the_guard_covers_it` | `ServiceTests.The_addresses_the_services_keep_for_scripts_are_exactly_these_and_all_under_api` (the base maps them with the guard of a page; its own test compares the mapped addresses) | yes |
| `EndpointTests.Reads_that_return_addresses_or_cost_a_provider_login_demand_the_administrator_too` (11 rows) | `ServiceTests.Reads_that_return_addresses_or_cost_a_provider_login_demand_the_administrator_too` (13 services) | yes |
| `EndpointTests.Every_endpoint_of_the_owners_side_of_the_apps_...` | `ServiceTests.Every_service_of_the_owners_side_of_the_apps_demands_the_administrator_and_stays_off_the_door_path` | yes |
| `EndpointTests.The_door_of_the_apps_is_one_prefix_with_a_one_kilobyte_body_...` | same name, unchanged (the door is still the raw endpoints) | yes |
| (new) | `ServiceTests.Every_permission_a_service_or_a_page_names_is_one_of_the_known_keys` | new |
| `CaddyRuleTests.Saving_the_keys_of_a_DNS_provider_needs_a_confirmation_of_the_person` (read the source of the endpoints) | the same name: `CreateProvider` and `ReplaceProviderKeys` declare the step-up `dns.provider`, `UpdateProvider` none, the pages call exactly these (the framework refuses a call without a fresh proof before anything is read or written; the base's tests cover that) | yes (the step-up moved from a call in the handler to the declaration) |
| `CaddyRuleTests.Every_error_code_of_the_server_has_a_text_in_both_languages` (read `i18n/*.js`) | the same name, reads `Texts/*.txt` (`err.<code>` or a key ending in `.<code>`) | yes |
| `LiveTests.LiveStreamTests.A_stream_sends_everything_once_then_only_what_changed_and_a_heartbeat_when_nothing_did` | `LiveChannelTests`: a quiet stream says so with a comment line (`A_stream_ends_after_its_age_...`), a committed write reaches the overview and a read does not, signals of a region are sent at most once in the interval and the last is never lost, a cycle of the access log sends its rows, a revision that ends is a row in the language of the stream | yes (the rule "a stream sends only what changed" is now "a signal when something changed"; the interval is a test of its own) |
| `LiveTests.LiveStreamTests.A_stream_ends_after_its_lifetime_and_gives_its_place_back_and_too_many_are_refused` | `LiveChannelTests.A_stream_ends_after_its_age_and_gives_its_place_back_...` (age, place back, 429 for the one more) and `A_person_may_have_four_streams_open_the_fifth_is_refused_and_a_closed_one_gives_its_place_back` (the cap is per person, the base's four, not ten streams of the whole app) | yes, in the 1.0 meaning: 5 streams and 10 minutes became 4 per person and 15 minutes; the guard (session and permission) and "no connection held" (`A_stream_holds_no_database_connection_while_it_waits`: 24 streams, a pool of 20, a page still answers) are tested too |
| `TodayCountersTests` (2) | unchanged | yes |
| `AppFlowTests`, `GateTests`, `StatsTests` | the same tests; `ChangesMoreThanEnabled` and the grant check moved to `Logic/` and the gate's address is `/gate/<ticket>`; a raw session row has a `form_token` | yes |
| (none) | `PageBudgetTests.Every_page_with_a_fixed_address_keeps_its_budgets_with_10000_rows` (the app kit's, with the seed of `budget-seed.sql`) | new |

## The Providers page (phase 1's proof)

`/providers` (table, rows fold open to the account and the last five calls, states of the last read and write, test and edit per row), `/providers/new`, `/providers/{id}/edit`, `/providers/{id}/delete`, `/providers/{id}/test` (the question, then the result as a page). Step-up on saving keys: the service declares it and the page leads to the confirm page and back.
Measured on 10 000 providers (three calls each) with the page budget test, default budget (3 calls, 3 trips, 100 kB): **1 call, 2 trips (the session and the page), 59 kB** at twenty rows to a page (at fifty rows the page was 148 kB and red). Walkthrough of the base (3 rows, a release-less debug build, warm median of ten): 1.5 ms, 1 call, 2 trips, 15.7 kB; no layout jump, no console error, no failed request, 375, 820, 1440 px, light and dark, with and without script.
Pictures: made by `base/tools/walkthrough.sh --pictures <folder> "providers=/providers ..."` (the pilot chat kept them outside the repository).

## Group B: Routes and Apply (branch `v1-pilot-b`)

Pages: `/routes` (the grouped tree, search and filter chips, switches, bulk selection), `/routes/new` and `/routes/{id}` (the route form in two columns; an app's route read-only), `/routes/{id}/delete`, post-only `/routes/{id}/active`, `/routes/domains/{id}/active` and `/routes/bulk` (enable, disable, delete after a question), `/routes/history` (timeline, twenty to a page), `/apply` and `/apply/back/{id}` (the preview, then the post), `/apply/{id}` (the page of a revision: outcome, steps, changes, the ways on); parts `/routes/pending` and `/apply/live`. Decisions with their reasons: `docs/DECISIONS.md`, "Routes and apply".
How the apply works now: the preview page is the plan from the data alone (no call to the proxy); the part `/apply/live` reads the proxy once (does it answer, drift, the technical change); the post `StartApply` hands over to `ApplyRunner`, which runs the engine on its own and waits fifteen seconds at most; the answer is the page of the revision (`/apply/{id}`): the state at load, the three steps (queued, run, ok, failed; the rollback as a fourth), a plain "refresh" link while it runs, "review again" after a failure, "back to the state before" after an apply. A refused apply (a difference to accept, another apply, the data changed after the look) is the preview page again with its reason.

Services converted to real reads and writes: `ReadRoutes`, `ReadRoute`, `ReadRouteForm`, `ReadHistory`, `ReadRevisionPage` (Read); `CreateRoute`, `UpdateRoute`, `SetRouteActive`, `SetRoutesActive`, `DeleteRoute`, `DeleteRoutes`, `SetDomainActive` (Write): **12**. New Execute services (outside calls or the stores' own connections, marked): `CheckCustomRoute`, `PlanApply`, `ReadApplyLive`, `StartApply`, `CountPending`: 5. Wrappers of phase 1 that the pages no longer use and that stay for the JSON addresses: `ReadProxyStatus`, `PreviewApply`, `Apply`, `ReadRevisions`, `ReadRevision`, `PreviewBackTo`, `ApplyBackTo`, `ReadCertificates`, `CheckCertificates` (the Domains pages and the overview take over the last two). `ProxyStore.RoutesPageAsync` had no user left and is gone; the store's other route methods stay (the apps' door, the apply and the tests use them).

Measured with the page budget's seed (10 000 providers, 30 domains with 2 010 routes, 300 revisions, a live revision that holds half of the routes), default budget (3 calls, 3 trips, 100 kB), a debug build in the test server, median of seven warm requests:

| Page | Calls | Trips (with the session) | HTML | Time |
|---|---|---|---|---|
| `/routes` (25 rows, 30 domains behind) | 1 | 2 | 70.6 kB | 12.8 ms |
| `/routes?q=svc1` | 1 | 2 | 79 kB | 11.9 ms |
| `/routes?f=wait` (reads all routes once for the set) | 1 | 3 | 71.6 kB | 61 ms |
| `/routes/history` (20 revisions) | 1 | 2 | 33 kB | 3.3 ms |
| `/routes/new`, `/routes/{id}` | 1 | 2 | 17.6, 18.5 kB | 2.3, 2.1 ms |
| `/apply` (plan for 2 010 routes: build, rules, digest) | 1 (Execute) | 1 | 19.6 kB | 175 ms |
| `/apply/back/{id}` | 1 (Execute) | 1 | 17.3 kB | 91 ms |
| `/apply/{id}` (a revision) | 1 | 2 | 10 kB | 1.7 ms |
| part `/routes/pending` | 1 (Execute) | 1 | 0.2 kB | 95 ms |
| part `/apply/live` (technical change of 2 010 routes) | 1 (Execute) | 1 | 31 kB | 260 to 300 ms |

What I chose to stay inside the budget: **twenty-five rows to a page by cursor** (forty rows were 104 kB: a row is about 2.5 kB); a domain that goes on over a page border repeats its head; the lists of an apply are capped with a count (50 changes, 50 wrong entries, 400 lines of the technical change, 5 changes on a card of the history). Folded groups loading their rows as a part were not chosen: a group folds with a check box inside the page (no script), so its rows must be in the page. The plan and the live part are over the 30 ms and 100 ms of a page and a part at 2 010 routes (the cost is the existing build and diff of the whole configuration); the numbers are named, no count is over.

### Tests, 0.x to 1.0 (these features)

Totals at the group's own branch: 818 tests (798 and the 20 of group B), 817 green. The one red, `BlockTests.The_owners_own_addresses_...`, is green at the merge: its class shares one schema between its tests, and rows another test of the class left behind (a DDNS job with an address, an owner address) changed what the file of the guard held; `Setup` now clears `ddns_jobs` and `owner_addresses` too (it could not be made red again by hand on the merged tree: five full runs and ten runs of the class are green).

| 0.x | 1.0 | Same meaning |
|---|---|---|
| (no test of the JavaScript pages: the routes page, its dialog, bulk, history and the apply dialog were untested code) | `RoutePageTests` (10) and `ApplyPageTests` (10) go through the pages with the browser's own forms: permission and another role on every page and post, the list with its groups, tree, marks, switch forms and bulk form, search and filters, the cursor over four pages, the switch post (back to its page, a path only, a clash refused, a route an app made), bulk (all or none, the question first, what is not an id dropped), the form (every wrong field at once with 422, saved and applied, saved only, a save keeps what the form does not show, delete), an app's route read-only and its trace on delete, what waits marked on its row and found by the filter, the history by cursor, the page of a revision with its steps | new, stricter than 0.x |
| `ApplyTests` (the engine: steps, rollback, unknown outcome, one at a time, drift) | unchanged, and `ApplyPageTests` covers what the engine never saw: the preview asks the proxy nothing (counted), the part asks it once, a stale digest, a difference to accept, a rollback on the page, an apply that runs longer than a request waits, back to an earlier state, an entry that is not valid | yes, and more |
| `CustomRouteTests` (the check of a custom text) | unchanged, and `A_custom_route_goes_to_the_adapter_first...` (a syntax error with the adapter's words, a refused import, a good text embedded as data) | yes |
| `AppFlowTests` (an app's route: only switch and delete, `ChangesMoreThanEnabled`, the trace of a delete) | unchanged at the store; the page tests above repeat it through the forms (409 for a change, the trace in `app_removed`) | yes |
| `ServiceTests` (every service that changes something demands the administrator, the known permissions) | unchanged; they read every service of the host, so the 12 new services are covered (a new read is Admin unless on the list of open reads) | yes |
| `PageBudgetTests` (one test for every page with a fixed address) | the same test; `budget-seed.sql` now holds 30 domains with 2 010 routes, a live revision and 300 revisions, and the gate's address (a protected route needs it) | yes |

## Group D: the gate pages, Apps, the settings (branch `pilot-d`)

### The gate pages (without them the branch could not be deployed)

`/gate/<packed>` is where the proxy sends a visitor of a protected host who has no gate session (the `Location` of `GateService.CheckAsync`: `{appUrl}/gate/{Pack(host, return, nonce)}`), `/gate-denied/<code>` where the hand-off sends the browser it refused (`GateEndpoints` accept: `{appUrl}/gate-denied/<code>`). The apply's verify step asks for the first (`probe.Location` starts with `{appUrl}/gate`), so the three meet: the proxy's redirect, the pages, the verify (`GatePageTests.The_redirects_of_the_gates_door_meet_these_pages...` walks the door's check and the page through the real app).
- `/gate/<packed>` (permission: any session): a visitor without a session is led by the base to `/sign-in?next=<this address>` and back, so the sign-in is the base's (own account or the hub); a signed-in person asks `IssueGateTicket` and gets the card "Signed in" with the way on to the protected host as a button, which a small script (`GatePage.js`, the only script) follows by itself with `location.replace`. A refusal is the same card in the look of the door's card (`GateCard`, the classes of the sign-in), with its status (403, 400, 429) and no ticket.
- `/gate-denied/<code>` (public: the visitor may have no session): the code chooses one of six texts (`gate.not_allowed`, `host_unknown`, `ticket_invalid`, `ticket_foreign`, `bad_request`, `too_many`); anything else gets the general text and **the address is never written into the page**. A ticket that ran out is the quiet "Link expired" card; a person who is signed in is offered the post that signs out (a link never does).
- **How the pages check where they send a visitor** (the rules are those of 0.x, moved and not rewritten): the packed segment is untrusted (`GateRules.Unpack`: at most 4096 characters, an object, a host of at most 260 characters, a nonce of 1 to 100, a return path of at most 2000); the service (`GateService.IssueTicketAsync`, unchanged) accepts only a host that splits as `host[:port]` (`SplitAuthority`), carries the installation's public port and **matches a protected, switched-on route of what the proxy runs** (the live revision, never the draft), a nonce of 20 to 100; the return path passes `SafeReturn` (a plain path of the host: one slash, not `//` or `/\`, no control character or backslash, at most 2000, else `/`); the address of the ticket is made by the server as `https://<host>/__gate/accept?t=...&return=...` from the checked host, and the page follows it only when `GoOn.Allowed` (https, or http for this machine) and it is not a path. Nothing the visitor sent is written unencoded (the writer encodes every value). Every page is `no-store`. The 0.x tests of the rules (`GateRuleTests`) and of the flow (`GateFlowTests`) are unchanged.

### Apps

`/apps` (the table: the app with its mark and shown name, what it may do as pills, the routes it holds against its maximum with a bar and how many wait for an apply, the last call; the row folds open to the facts of the grant; the switch; "New key" and "Edit" per row; a notice while the apply of apps is blocked), `/apps/new`, `/apps/{id}` (what it may do, its routes in the words of their states with the reason of a refusal, the hosts it was refused, its last twenty calls), `/apps/{id}/edit`, `/apps/{id}/delete`, `/apps/{id}/key` (the question first, a visit makes nothing), `/apps/{id}/off` (the question before it is switched off), post-only `/apps/{id}/active`. The key is the answer of the post itself (`PageResult.Render`), shown with `CopyText` and the address of the door; it is in no address, no history and no later request, and `GrantMade`/`KeyRotated` never print it. The apps' door stays as it is (raw, `ApiDoor`, the app key, 1 kB, its own limit and audit).
The reads are real reads (`ReadAppList`, `ReadApp`, `ReadAppForm`: one trip each, the statements in `Logic/AppRows.cs`; what waits for an apply is measured **in the statement** against the live revision's routes by the rule of `AppStates.Of`, so a page of twenty apps costs one trip however many routes there are); the changes (`CreateGrant`, `UpdateGrant`, `SetGrantEnabled`, `RotateGrantKey`, `DeleteGrant`) stay `Op.Execute` over `AppStore`, which the door and the applier use too (the same statements, the same tests; they move when the door does). 

### The proxy's own settings

`/settings` (any person: the base's appearance card, which the walkthrough's colour step needs here, and the account; for those who may, the ways to the proxy's settings, the people, the hub, the installation) and `/settings/proxy`: Caddy's instance settings in **7 cards of 20 settings** (the protection's settings are on the Protection pages) (certificates, the sign-in address, the connection to the proxy, DDNS address services, custom routes, statistics, the names apps may not take, the limiter, the four protection rules with the scanner's extra paths, the two block lists). Plain settings are the base's `SettingsGroup` from their declared rules, lists are a card of Caddy's own (`ListCard`, stopgap: `SettingsGroup` has no list field). Each card is a form that posts to `/settings/proxy?g=<card>` and saves through `SaveInstallationSettings`; every field is read and checked on its own, so a form with three wrong fields names all three at their fields and saves nothing; a field left empty or set to its default takes the setting back (as 0.x did: the default of the code stays the default); the card that was not posted shows what is stored, not the empty answer of a form it never saw. Not on the page, with the reason: the own addresses of the protection (`protection.allowlist`, `guard.trustedProxy`: added and removed one by one with the check that they never block the person) and the country rule (a choice from a catalogue) belong to the pages of the protection and the shield (`ProxySettingGroups.Elsewhere`). `SettingsPageTests` reads the rules and the cards against each other: nothing declared and forgotten, nothing shown that no rule decides, every default valid and equal to what the code runs with, the edges of every number.

### Measured (the page budget test, 300 apps with 1 500 routes and 6 000 calls, 30 domains with 2 010 routes and a live revision; a debug build in the test server, median of seven warm requests)

| Page | Calls | Trips (with the session) | HTML | Time |
|---|---|---|---|---|
| `/apps` (20 rows) | 1 | 2 | 71.5 kB | 7.3 ms |
| `/apps?after=...` | 1 | 2 | 72.2 kB | 8.3 ms |
| `/apps/new` | 1 | 2 | 17.8 kB | 2.7 ms |
| `/apps/{id}` (5 routes, 20 calls) | 1 | 2 | 22.0 kB | 7.3 ms |
| `/apps/{id}/edit` | 1 | 2 | 16.9 kB | 5.0 ms |
| `/apps/{id}/key`, `/delete`, `/off` | 1 | 2 | 10.6, 10.0, 9.9 kB | 4.4, 3.9, 3.1 ms |
| `/settings` | 0 | 1 | 15.8 kB | 1.8 ms |
| `/settings/proxy` (14 cards) | 1 | 2 | 30.3 kB | 2.6 ms |
| `/gate-denied/<code>`, `/gate/<packed>` | 0 or 1 (Execute) | 0 or 1 | not measured | not measured |

All inside the default budget (3 calls, 3 trips, 100 kB). The list has **twenty rows to a page by cursor** (`label`, `name`): a row with its fold is 3.5 kB, so fifty rows would have been 175 kB.

### Tests, 0.x to 1.0 (these features)

| 0.x | 1.0 | Same meaning |
|---|---|---|
| (no test of the JavaScript pages of the apps, the settings, the import and the gate) | `AppPageTests` (11), `GatePageTests` (34 with the theories), `SettingsPageTests` (7), `AppPageBudgetTests` (1) | new, stricter than 0.x: permission and another role on every page and post, the list and its marks, every wrong field at once, the key shown once and never again, the ten minutes of the old key, the switch with its question, the delete, a ticket for a protected host only and a return path that stays on it, every code of the denied page, nothing echoed, nothing cached, the rules of the settings against the declared ones |
| `AppFlowTests`, `AppRuleTests` (the grants, the door, the rules, the applier) | unchanged (`GrantChecks.Check` kept its signature) | yes |
| `GateTests` (`GateRuleTests`, `GateFlowTests`: return paths, hosts, the ticket works once, nonce, sessions, the secret) | unchanged; `GatePageTests` adds the pages and the redirects of the door | yes |
| `ImportTests` (the mapping) | unchanged; `ImportPageTests` goes through the page against a made-up old database | yes, and more |
| `ServiceTests` (every service that changes something demands the administrator, the known permissions) | unchanged but for the list of known permissions, which now names the public page and the base's settings permission | yes |

## Group C: the overview, the statistics and the live channel (branch `pilot-c`)

Pages: `/overview` (the start page; `/` leads to it), `/statistics` (`period`, `host`, `own` in the address); parts `/overview/head`, `/overview/requests`, `/overview/tiles`, `/statistics/view`; post-only `/overview/recheck`; the question `/statistics/block?address=` (GET asks, POST blocks for an hour). Streams: `/api/live/overview`, `/api/live/log`, `/api/live/log-all`. Decisions with their reasons: `docs/DECISIONS.md`, "The overview, the statistics and the live channel".

How live values reach the page: the page links `LiveRegions.js` (a plain module, finding 27). A region of the overview (`head`, `requests`, `tiles`) carries the name of an event and the address of its part. `LiveBeat` (in `Live/`) publishes the NAME of a region to the base's `LiveHub` when something changed: the access log's reader read lines (`requests`), the proxy was touched (a committed write, the end of an apply: `head`, `tiles`), the protection's live view changed (`tiles`), once a minute for what nobody tells (DDNS, certificates); at most once a second per region, the last signal late and never lost, and nothing at all while no stream is open. The script asks the region's part (the same component as at load, in the person's language), compares the pieces with those that are there and replaces the differing ones through the base's `fragment()`, with the class `flash`. The two feeds (the overview's "recently changed", the statistics' "live log") are the base's `LiveFeed`, which follows a stream by itself; each event is a row written by `LiveFeed.Row` (a revision when an apply ends: `OverviewFeed`; a line of the access log: `LiveBeat.LogRows`, at most 25 a cycle). Without script the page shows the state at load (the head as a link to its part when the proxy's status is not in memory).

Measured with the page budget's seed (`budget-seed.sql`: 10 000 providers, 30 domains with 2 010 routes, 300 revisions, and for this group 10 000 blocks, 10 000 events of the guard, 2 000 certificate checks, 300 DDNS jobs), default budget (3 calls, 3 trips, 100 kB), a debug build in the test server on a machine with a load average of about 8, median of seven warm requests (`OverviewBudgetTests`, `CADDY_BUDGET_OUT`):

| Page or part | Calls | Trips (with the session) | HTML | Time |
|---|---|---|---|---|
| `/overview` (the three newest revisions, 2 000 certificate checks, 300 jobs, 10 000 blocks and events behind it) | 3 (one read of PostgreSQL, today's numbers from memory, the head from memory) | 2 | 16.5 kB | 32 ms |
| part `/overview/head` (the live view of the proxy, kept in memory) | 1 (Execute) | 1 | 0.5 kB | 1.3 ms |
| part `/overview/requests` (memory) | 1 (Execute) | 1 | 0.8 kB | 1.3 ms |
| part `/overview/tiles` (one batch of nine statements) | 1 | 2 | 3.5 kB | 27 ms |
| `/statistics` (the filters, the names of the hosts, the first rows of the live log) | 2 (Execute) | 1 | 12.2 kB | 23 ms |
| `/statistics?period=30d&host=bulk01.example.com` | 2 (Execute) | 1 | 13.1 kB | 20 ms |
| part `/statistics/view` (an empty statistics file in the test; the cost of a full one is below) | 2 (Execute) | 1 | 0.5 kB | 73 ms |
| part `/statistics/view?period=all` | 2 (Execute) | 1 | 3.3 kB | 85 ms |

In the base's walkthrough (three rows, a release-less debug build, the pilot's seed): `/overview` 1.9 ms (3 calls, 2 trips, 16.3 kB), its parts `head` 0.7 ms, `requests` 0.8 ms, `tiles` 1.7 ms; `/statistics` 17.9 ms (2 calls, 1 trip, 12.2 kB) and its part `/statistics/view` 38 ms over an empty file (43 ms at `period=7d&own=1`); 228 views of the group's pages and the others around them, at 375, 820 and 1440 px, light and dark, with and without script: nothing wider than its window, no jump above 0.000 on the pages of this group, no console error, no failed request (the one fault of the run is the colour swatch behaviour of finding 25).

The statistics file (DuckDB) was filled by SQL with a busy proxy's worth of rows (`StatsReadCostTests`, `CADDY_MEASURE` = thousands of single requests in the last week; a tenth of that in hour sums for the weeks before, a year of day sums); the read of `StatsQuery.ViewAsync` for each period, all hosts, median of five warm reads:

| Period | 300 000 single requests in the last week | 1 500 000 |
|---|---|---|
| 24 hours | 27 ms (one host 28) | 72 ms (one host 53) |
| 7 days | 43 ms (one host 29) | 222 ms (one host 99) |
| 30 days | 17 ms | 27 ms |
| 90 days | 20 ms | 29 ms |
| 1 year | 17 ms | 33 ms |
| all | 22 ms | 28 ms |
| the names of the hosts for the picker | 2.4 ms | 2.9 ms |

The file at 1 500 000 was 29 MB for level 1, 7.5 MB for the hour sums and 0.6 MB for the day sums.

So a read is over what a page may take (30 ms) from about 50 000 requests a day and over what a part may take (100 ms) at 7 days from about 150 000; the periods from 30 days on read sums and stay near 25 ms. That is why the view is a part. The names of the hosts for the picker (3 ms at 30 hosts) stay in the page.

What I chose to stay inside the budget: the overview's tiles are one batch (one trip) with the lists capped at two certificates, three jobs and three blocks, and the DuckDB reads are never in the page's own request; the list of hosts is the fifteen busiest and the others are ten each (the query's own limit); the part's skeleton is 800 px, the most a `Deferred` may be.

### Tests, 0.x to 1.0 (these features)

Totals at the group's own branch: 915 tests (843 at phase 1 and after groups A and B, the group's tests added), all green, one skipped (`StatsReadCostTests` runs only with `CADDY_MEASURE`).

| 0.x | 1.0 | Same meaning |
|---|---|---|
| `LiveTests.LiveStreamTests` (2: what a stream sends, its limits) | `LiveChannelTests` (7), see the table of the tests above | yes, in the 1.0 meaning |
| (no test of the overview or the statistics pages: they were scripts) | `OverviewPageTests` (7): permission on every page, part, post and stream; `/` leads to the overview and the menu names it first and the statistics; the state at load without script (numbers, tiles, the feed, the badge); the head as a part and in the page; the head's states and its post; the regions, parts and streams the page names exist | new |
| `StatsTests` (the store and the query: levels, folds, ceiling, own requests) | unchanged | yes |
| (none) | `StatisticsPageTests` (6): permission, filters in the address without script, the address carried into the part, the chips and the stream, the chart's data against known rows, the lists capped and ranked with their links, the block question and the block; `StatsArithmeticTests` (the period, the host, the change at its edges, the cut of the chart); `LiveRowsTests` (the rows of the two feeds); `OverviewBudgetTests` (pages and parts against the budgets with the bulk rows) | new |
| `PageBudgetTests` | the same test; the seed has the group's rows, and `/overview` and `/statistics` are in the walk of its fixed addresses | yes |

## Findings for the base (one list: phase 1, groups A, B and C; struck off = fixed in dev.2)

Phase 1:

1. ~~`migrate-1.0.sh` overwrites `Directory.Packages.props`~~ (dev.2 merges).
2. ~~A text key of the app that exists in the base stops the start~~ (dev.2 names both files and has `#! override`; the three keys here stay renamed).
3. ~~Raw session rows in tests need `form_token`~~ (named in the CHANGELOG of dev.2).
4. ~~`ServiceEndpoint` paths cannot have route values~~ (dev.2: `{id}` binds to the input's property; used here).
5. ~~`ClientInfo` has the key of the address, not the address~~ (dev.2: `ClientInfo.Ip`; used here).
6. ~~No hook after a request of a signed-in person; no "wrote" for Execute services~~ (dev.2: `PersonRequestNotifier`, `c.Wrote()`; used here).
7. ~~`walkthrough.sh` expects a page at `/` and runs the start app's behaviours on any app~~ (dev.2: `@start`, `@behaviours`; Caddy has `@start /routes`).
8. ~~`check-app.sh` finds nothing in an app with the 0.x kit~~ (dev.2 names the leftovers; three here).
9. ~~A non-field error of a service in a page's post has no way to show at the form~~ (dev.2: `PageResult.Again`; used for what names no field). **Still open for an error that names a field and also wants a notice**; see 16.
10. ~~A step-up from a page loses what was typed~~ (dev.2: `KeepOnStepUp`; used on the provider pages, the secret fields are never kept).
11. The step-up comes before the input check (0.x: after): a decision, now in the CHANGELOG of dev.2; the guide could carry a line.
12. ~~Table second line on a phone has no "one line per cell"~~ (dev.2: `Column.OwnLine`; used).
13. The generated stubs name a service from the path (`UpdateRoutesOne`); a name from the store call would be right more often. Open (script).
14. ~~`AppKit` starts the background services; two names for the test database~~ (dev.2: `background: false`, `AppKit.Database()`; used. A hosted service registered by a factory (`sp => sp.GetRequiredService<T>()`) cannot be named in `BackgroundWork`: the app's copy finds it by the factory's return type. **New 22.**)

Group A (Domains and the DNS tab):

A1. `Ring` has no localized label (`Label` is a plain string; the default says "14 of 90"): a text key or `AttrT` with a number would do.
A2. A page's `PageContext` has no way to get a text for a string a component needs (the timeline's `Title`, a ring's label): Caddy wrote its own timeline markup. A `Timeline` entry with a text key and values would remove it (same as 15).
A3. `Form.Begin`/`FieldFrame` are internal: a small form of one button per item has to be a `Form` object per item; fine for forty, worth a writer for a row.
A4. `FormControl` hints cannot take values (`{label}` of the extra-wildcards hint was live in 0.x); the hint is static now.
A5. A dialog's foot buttons can name only the form (`FormId`, `Name`, `Value`): a `formaction` would let one form post to two pages.
A6. Post answers `Render` without `Load`: a page must keep what it needs in fields (works, easy to forget; the guide could say so).
A7. Page heads with two actions crush a long title on a phone (a domain name wrapped to "exa mple .com"); Caddy moved the main steps into a bar under the tabs.
A9. No way to cap an area of the DB reads in `Table`: the row with three small forms is 2 kB, so the page size is chosen by measuring (25 jobs).

Group B (Routes and Apply):

15. `Timeline` takes plain strings (the day, the title, the meta), so an entry whose words need the language of the request cannot use it: `RevisionTimeline` writes the same markup (stopgap, marked). Entries that write themselves would remove it.
16. A service error without a field has a place now (`Again`), but an error that names a field cannot also carry words for a notice: `route.duplicate` is put on the label and path by hand, and the adapter's words for a custom text travel in the form state under a name no control has (`customDetail`).
17. The table's switch and check box are always drawn, also for a row that has nothing to switch or choose: Caddy hides them with attribute selectors on the all-zero id (`RoutesPage.css`). A row option "no switch" and "no check box" would remove it.
18. `Attr.Of("target")` is the only way to open a link in a new tab; a `LinkButton` option `NewTab` (with `rel=noopener noreferrer`) is wanted.
19. `PgApplyLock` is one lock for the whole database and a static lock for the process: tests of several apps at once hold each other up with `apply.busy`; the page tests put the in-memory lock in its place. A lock named after the schema or the instance would not need that.
20. A "read" that may call something outside has no place (`PlanApply` is Execute only because the settings have no read over the request's connection).
21. The count of a group's rows is the domain's, not the page's: `TableGroup.Count` says "not computed per request" (LIST-01); the pilot computes it with one grouped count in the page's own statement. If the rule does not allow that, a group head needs another way to say "n routes".

New in this merge:

22. `check.sh` runs the file rules (`check-app.sh`) without `--pre`, so an app on a pre-release base cannot pass that step ("no stable release tag of major 1"); `check-app.sh <app> --pre` works. `check.sh` should pass `--pre` when the app's `base/VERSION` is a pre-release.
23. `WithoutBackgroundWork` of the `AppKit` template finds only hosted services registered by their class (see 14).
24. Two groups seeding the walkthrough from two branches collide on the unique key of the routes (`routes_target_uq`): the seed files of an app are one file, and the ids of made-up rows need a range per author. Nothing for the base; worth a line in the guide for apps built by several chats.

### Measured at the merge (the base's walkthrough, `base/tools/walkthrough.sh`)

Looked at on the merged state (375 and 1440 px, light and dark; the phone pictures of every page): the title of the routes page and the long host names wrap and nothing is clipped (the target column is `OwnLine`, the host cell is `white-space: normal`); the pending bar of the domain pages had no style until it brought its stylesheet. A small blemish left: the icon of the "no route of its own" row of a host is clipped at its left edge on a phone. A debug build, a throwaway PostgreSQL, the made-up rows of `scripts/walkthrough-seed.sql` (3 domains with their routes and 5 revisions: a few rows, not the 10 000 of the budget tests); warm median of ten requests, per page the calls, the trips (with the session) and the HTML. 612 views (375, 820, 1440 px, light and dark, with and without script): no page wider than the window, no table that scrolls the page, no console error, no failed request, the largest layout shift 0.016 (the domain list on a phone; the base's limit is 0.005 for a page that waits for nothing, so it is named here and looked at in the pictures).

| Page | ms | calls | trips | kB |
|---|---|---|---|---|
| `/providers` | 2.1 | 1 | 2 | 17.3 |
| `/domains` | 1.5 | 1 | 2 | 15.5 |
| `/domains/{id}/dns` (staged changes) | 1.7 | 1 | 2 | 13.8 |
| part `/domains/{id}/dns/records` | 3.8 | 2 | 2 | 0.5 |
| `/domains/{id}/certs`, `/ddns`, `/routes` | 1.7 to 2.3 | 1 | 2 | 12.7 to 17.5 |
| `/domains/{id}/dns/history` | 1.8 | 1 | 2 | 12.1 |
| `/routes` | 2.9 | 1 | 2 | 58.7 |
| `/routes?f=wait` | 2.6 | 1 | 3 | 49.6 |
| `/routes/new`, `/routes/{id}` | 1.4 to 1.8 | 1 | 2 | 16.0 to 17.0 |
| `/routes/history` | 1.1 | 1 | 2 | 13.1 |
| `/apply` (preview) | 9.7 | 1 (Execute) | 1 | 14.7 |
| part `/apply/live` | 11.2 | 1 (Execute) | 1 | 31.0 |
| `/apply/{revision}` | 1.2 | 1 | 2 | 10.7 to 11.4 |
| part `/routes/pending` | 3.7 | 1 (Execute) | 1 | 0.2 |

Red in the check: the file rules (the base's `check.sh` does not pass `--pre`, finding 22; run by hand with `--pre` the only findings are the three 0.x leftovers of `wwwroot`), and one behaviour of the walkthrough (the colour swatch behaviour opens `/settings`, the page the proxy's own settings will have; today the appearance card is at `/settings/appearance`; finding 25).

25. The colour swatch behaviour of the walkthrough opens `/settings` (the start app's page): an app whose appearance card is at `/settings/appearance` cannot pass it. The behaviour should open the page where the card is, or an app should be able to name it in `walkthrough-pages.txt`.

Group C (the overview, the statistics and the live channel):

26. `MapLiveStream`'s topic is made from the `Caller` alone: no part of the address (a feed per host or per filter is not possible: the live log of the statistics shows every host) and no language that is true (`Caller.Language` is `de`, `en` or `system`, and a row of a `LiveFeed` is written with the words of ONE language, because its tone is told to a screen reader in words; a person with `system` gets the default language on a stream while the page speaks the browser's). A topic function that gets the request (`Func<Caller, HttpRequest, string>`, or the resolved `TextSet` language on the caller) would remove both.
27. There is no place for a region of a page that follows a live stream: nothing replaces "the tiles" when the server says they changed, and an app cannot add a custom element (`Tag` has a private constructor, SEC-02), so the pilot has a plain module (`LiveRegions.js`: the stream, the request for the part, a comparison by piece, the fragment function). Worth a base part (`LiveRegion` with the event's name and the part's address, flash on what changed). Also `LiveFeed` opens a stream of its own (`Stream`), so a page with a feed and regions has two of the four streams a person may have; a feed that takes its rows from the page's stream, or a shared source, would halve that.
28. `NumberBox` takes a whole number and has no change: the statistics need a text value ("1.3 GB", "9.5 %") and the change against the period before ("+12 %", an arrow, a tone). Written as `StatBox` (stopgap, the same markup).
29. `Chart` colours are the ten categories only: a layer cannot be "ok", "warn" or "danger", so the server errors of the statistics are coral, not the app's raspberry; and the chart's layers cannot be switched in the browser (the base's own decision D1).
30. No chooser for a span counted back from now (24 hours, 7 days, 30 days, 90 days, a year, all): `PeriodStepper` steps through months, quarters and years. The pilot uses `Chips` (links), which is enough; a stepper that steps by a given span would serve other apps too.
31. `MenuBadge` comes only from the page's own read: the badges of Domains (certificates, DDNS) and Protection (a new block) show only while the overview is shown. 0.x showed them on every page, fed by the stream. A badge that follows the live channel (the same signal as a region) has no place.
32. `Deferred` is at most 800 px and a multiple of 40; the statistics part is about 1 700 px wide and 2 400 px on a phone, so the skeleton is shorter than the part, and whatever lies below it moves (the pilot puts the live log above on a phone for that reason). A taller skeleton, or a part that can say its height class, would do.
33. A `FeedItem` is plain strings (title, sub, time, meta): the 0.x row of the live log (a bold host, a monospaced path, the method in grey) is one line of text now.
34. `PageContext` has no `TextSet`, so a page cannot make a `FeedItem` that needs words (a revision's title in the language of the request): `RecentChanges` writes it in a component's `Write`, where `h.Texts` is at hand. A way to get the request's texts in `Load`/`Define` would remove the wrapper.
35. `Meter` takes ints (`value`, `max`): a share of a count of millions is scaled to a thousand by hand.
36. After a refusal that `PageResult.Again` shows (a post answered with the form again) `Load` runs once more, with the address of the post; the guide (finding A6) says a post renders without `Load`. The block question had to carry its address in the address of the post for that reason. The guide should say which it is.

## Group A: Domains and the DNS tab


Branch `v1-pilot-a` (from the pilot's `migrate-1.0`; the branch `v1-pilot` named in the brief did not hold phase 1). What was built, what is left, what was not checked.

## Pages

| Address | Permission | What it is |
|---|---|---|
| `/domains` | proxy.read | the list: ring of the days to the certificate that runs out first, plan and proof, certificate, routes, jobs; 25 to a page |
| `/domains/new`, `/domains/{id}/edit`, `/delete` | proxy.write | the domain as dialog pages; "Disable"/"Enable" is a button of the edit form |
| `/domains/{id}` | proxy.read | leads to the first tab |
| `/domains/{id}/dns` | dns.read | head, tabs, search, the changes that wait, the records as a part |
| `/domains/{id}/dns/records` (part) | dns.read | the records at the provider (50 to a page, search), the deleted ones of the last day with "Undo", the unclear ones with "Resolve" |
| `/domains/{id}/dns/new`, `/records/{rid}/edit`, `/records/{rid}/delete` | dns.write | stage a change (nothing is sent) |
| `/domains/{id}/dns/review` (post), `/unstage`, `/discard` (post only) | dns.write | preview, apply, result; take one back; discard all |
| `/domains/{id}/dns/history`, `/undo/{change}`, `/clear/{change}` | dns.read / dns.write | the timeline; undo through a question, a preview and an apply; resolve an unclear change |
| `/domains/{id}/certs`, `/ddns`, `/routes` | proxy.read / dns.read | the other tabs (check now and extra wildcards; jobs, paged; the domain's routes, read only) |
| `/domains/{id}/ddns/new`, `/ddns/{id}`, `/ddns/{id}/delete`, `/ddns/{id}/enabled` (post only) | dns.write | the DDNS dialogs, with the first-run look as a post |

Measured with `DomainPageBudgetTests` (300 domains, 6 000 routes, 5 000 changes, 200 jobs under one domain, 40 changes waiting, a zone of 5 000 records at the fake provider; default budget 3 calls, 3 trips, 100 kB; the trips include the session's):

| Page | calls | trips | kB |
|---|---|---|---|
| `/domains` (first and second page) | 1 | 2 | 44 |
| `/domains/new` | 1 | 2 | 12 |
| `/domains/{d}/edit` | 2 | 3 | 13 |
| `/domains/{d}/delete` | 1 | 2 | 9 |
| `/domains/{d}/dns` (40 changes waiting) | 1 | 2 | 32 |
| `/domains/{d}/certs` | 1 | 2 | 18 |
| `/domains/{d}/ddns` (25 of 200 jobs) | 1 | 2 | 59 |
| `/domains/{d}/routes` | 1 | 2 | 20 |
| `/domains/{d}/dns/history` | 1 | 2 | 36 |
| part `/domains/{d}/dns/records` (first page with 40 new rows, a later page, a search) | 2 | 2 | 79, 56, 25 |
| `/domains/{d}/dns/new`, `/records/{id}/edit` | 2 | 2 | 10 |
| `/domains/{d}/dns/records/{id}/delete` | 1 | 1 | 10 |
| `/domains/{d}/ddns/new`, `/ddns/{job}`, `/ddns/{job}/delete` | 1 | 2 | 9 to 11 |

The provider was read once for all the part's requests (the list of the last minute). Times in ms are the walkthrough's (see below).

## Services converted

New or converted to `Op.Read` / `Op.Write` over the request's connection (one trip per read): 11 reads (`ReadDomainList`, `ReadDomain`, `ReadDomainCerts`, `ReadDomainRoutes`, `ReadDomainDdns`, `ReadDnsTab`, `ReadDnsStaged`, `ReadDnsTabState`, `ReadDnsChanges`, `ReadDnsChange`, `ReadDdnsJob`) and 11 writes (`CreateDomain`, `UpdateDomain`, `DeleteDomain` (wrappers before), `SetDomainEnabled`, `StageDnsRecord`, `StageDnsDelete`, `UnstageDns`, `ClearStagedDns`, `RestageDnsChange`, `DismissDnsChange`) plus the three DDNS writes that were wrappers (`UpdateDdnsJob`, `DeleteDdnsJob`, `ResumeDdnsJob`; the runner is woken after the commit by a subscriber of the write notifier in `CaddyHost`). So 3 + 3 wrappers became real services and 19 services are new. Left as `Op.Execute` on purpose (they call the provider, the address services or the proxy): `ReadDnsListed`, `ReadListedRecord` (memory only), `PreviewDnsChange`, `ApplyDnsChange`, `PreviewDnsUndo`, `UndoDnsChange`, `PreviewDdnsJob`, `CreateDdnsJob`, `CheckCertificates`. Still wrappers of phase 1 and not used by group A's pages: the JSON reads `ReadDnsRecords`, `ReadDnsHistory`, `ReadDdnsJobs`, `ReadDomains` (the Routes pages need it) and the rest of the 60.

## The tests, 0.x to 1.0 (this group)

| 0.x (a test, or behaviour of the JavaScript pages that had none) | 1.0 |
|---|---|
| domain endpoints demand the administrator (`EndpointTests`, ported in phase 1) | `ServiceTests` with the new reads on its open list; `DomainPageTests.Every_page_and_every_post_of_the_domains_refuses_...` (no session, a role without the permission, a post without the token or from another origin) |
| the domain dialog: create, edit, switch off, delete; field errors | `DomainPageTests` (create/edit/toggle/delete through forms; the wrong fields named; the name that exists) |
| the page of a domain with its tabs, the certificate list, the list's ring | `DomainPageTests.Every_tab_...`, `...list_of_domains_pages_by_cursor...` |
| the staged changes in the browser (no test) | `DnsPageTests` (staged per person, preview, stale digest, tick on names, apply, clear; 24 hours; discard; domain deleted) |
| the 60 s cache and the serial queue of the browser (no test) | `DnsPageTests.No_get_calls_the_provider_...` |
| a record a route answers on (browser only) | `DnsPageTests.A_record_a_route_answers_on_...` (now checked by the service too) |
| undo, history, "Resolve" and the forgotten list in `localStorage` (no test) | `DnsPageTests` (history and undo; unconfirmed: look, send again, forget; deleted rows; no provider; inside another zone; every DNS page and post refused) |
| `rowsOf` and `hangOf` in `dns.js` | `DnsRowsTests` (5 pure tests: gone rows, unclear rows, jobs, waiting changes, paging) |
| the DDNS dialog with its live preview (no test) | `DdnsPageTests` (3: first-run look and confirm, pause/edit/delete, changed elsewhere) |
| page budgets | `DomainPageBudgetTests` with `budget-seed-domains.sql` |

Tests `DnsServiceTests`, `DdnsTests`, `DnsRuleTests`, `CertificateTests` and the store tests are unchanged and green.

## Group E: Protection and the block lists


Pages (every one a page of its own, no script needed): `/protection` (blocks: the head with the span in the address, the four numbers, the chart and the bar about the proxy's guard as parts, the addresses the limiter refuses on its own, the blocks in force by cursor with the table's selection for releasing several), `/protection/suggestions`, `/protection/events`, `/protection/rules` and `/protection/rules/{rule}` (its numbers, action, length; the row's switch is a post), `/protection/lists` and `/protection/countries` (the shield: 0.x's "Lists & countries"), `/protection/exceptions`; the forms and questions `/protection/blocks/new` (also the target of a suggestion, filled in), `/protection/blocks/{id}/never`, `/protection/reload`, `/protection/exceptions/new`; post-only `/protection/blocks/{id}/release`, `/protection/blocks/bulk`, `/protection/rules/{id}/active`, `/protection/exceptions/remove`, `/protection/lists/refresh`; parts `/protection/chart` and `/protection/guard`. The menu has one entry, Protection. Decisions with their reasons: `docs/DECISIONS.md`, "Protection and the block lists".

Services (new, `Service/ProtectionPageServices.cs`): Read on the request's connection `ReadBlocksPage`, `ReadProtectionChart`, `ReadEventsPage`, `ReadSuggestions`, `ReadRules`, `ReadRule`, `ReadExceptions`, `ReadBlock` (**8**); Execute `ReadGuardState` (asks the proxy), `ReleaseBlocks`, `RemoveAllowed`, `SaveProtectionSettings`, `SaveShieldSettings` (**5**). The JSON services of 0.x (`ReadProtection`, `ReadBlocks`, `ReadTrusted`, `CreateBlock`, ...) stay for their addresses and for the pages that write (`CreateBlock`, `ReleaseBlock`, `TrustBlockedAddress`, `AddTrusted`, `RemoveTrusted`, `ReloadLimiter`, `ReadShield`, `RefreshShield`: Execute over the stores that own their connections and the guard's file, see the decision). `ProtectionService.Suggestions` and `BlockService.ReleaseManyAsync` are the two additions to the stores (a getter, and one statement for a bulk release). No rule of blocking moved: the checks of a block by hand (the address the person is using now by `c.Client.Ip`, the owner's addresses, the exceptions, the list in the settings, a block that exists, the cap of a length) are the store's, and the page shows each answer at its field or at the top of the form.

Measured with `budget-seed-protection.sql` (20 000 events over 69 days, 5 000 blocks, 500 addresses on the never-block list, 50 lines of the list in the settings), default budget (3 calls, 3 trips, 100 kB), a debug build in the test server, median of seven warm requests; trips include the session:

| Page | Calls | Trips | HTML | Time |
|---|---|---|---|---|
| `/protection` (25 blocks, the head; spans 7d, 90d the same) | 1 | 2 | 64 kB | 13 ms |
| `/protection?after=` (the next 25) | 1 | 2 | 63 kB | 13 ms |
| part `/protection/chart` (today, 90 days) | 1 | 2 | 1.7, 19.9 kB | 3.9, 15.5 ms |
| part `/protection/guard` (asks the proxy: Execute) | 1 | 1 | 0.3 kB | 11 ms |
| `/protection/suggestions` | 1 | 2 | 10 kB | 2.5 ms |
| `/protection/events` (25 of 20 000), next page | 1 | 2 | 24.6, 24.9 kB | 2.3, 2.7 ms |
| `/protection/rules`, `/rules/limiter`, `/rules/rate`, `/rules/scanner` | 1 | 2 | 18.1, 11.2, 18.7, 18.3 kB | 1.7 to 4 ms |
| `/protection/lists`, `/protection/countries` (Execute) | 1 | 1 | 11.9, 22.2 kB | 5.1, 6.1 ms |
| `/protection/exceptions` (the 50 of the list, 20 of 500), next page | 1 | 2 | 69.4, 26.8 kB | 3.1, 2.1 ms |
| `/protection/blocks/new`, `/exceptions/new`, `/reload`, `/blocks/{id}/never` | 0 to 1 | 1 to 2 | 10 kB | 1.1 to 1.5 ms |

What I chose to stay inside the budget: 25 blocks to a page (a row is 2.5 kB with its box and its buttons), 25 events, 20 addresses of the never-block list next to the (at most fifty) lines of the list in the settings; the chart and the guard bar as parts. "50 lists" of the task is the list in the settings (the rule allows fifty lines); the shield has two lists by its table. A bulk release is for the rows of one page (the table's selection).

### Tests, 0.x to 1.0 (these features)

The 94 tests of 0.x below the endpoints are unchanged in meaning: `BlockTests` (25: a block by hand, for ever, the reason, the address in use in another spelling, the owner's addresses, a second block, an ended block, never-block, automatic blocks and their caps, events read once, rules and their actions, the allow list and the exceptions as "always" lines, the span counted like today, the poisoned event line, administrators' addresses, 90 days), `ProtectionTests` (26: the rules, the block file, the log tail, the client counters), `ShieldTests` (22: networks, parsers, the builder's checks) and `ShieldDbTests` (21: the fetch, the stores, the applier) with the fetcher's tests. The endpoint-level rows of `ServiceTests` (every service that changes something demands the administrator, the known permissions, the JSON addresses) read the new services as they read all of them. New, going through the pages with the browser's own forms and no script:

| 0.x | 1.0 | Same meaning |
|---|---|---|
| (the pages were untested JavaScript: the blocks table, the dialogs, the rules' sentences, the lists and countries cards) | `ProtectionPageTests` (13) | new, stricter than 0.x |
| permission on every endpoint (`EndpointTests`) | `Every_page_and_every_post_of_protection_demands_the_permission_and_a_session`: 16 pages and 13 posts, another role refused before anything is read or changed, no session refused, a post with a wrong token refused, no block made by any of it | yes, for the pages and posts |
| the block by hand with its checks (`BlockTests` at the store) | `A_block_by_hand_names_every_wrong_field...`: a wrong address and an empty reason at their fields at once, a length out of the range or a word, the self-block (`block.yourself`, through `c.Client.Ip`), the owner's address, an exception, the list in the settings, the same address twice, a block for a time and for ever | the same rules, now through the form |
| release, bulk (one request for each row in 0.x) | `A_release_ends_the_block...` (back to where the person was, only a path of this server, a block already released is 404, a get is 405), the bulk release (what is not an id dropped, none chosen or an action it does not know is nothing) | stricter: all or none |
| "never block again" (`BlockTests`) | `Never_block_this_address_again_asks_first...` (the question names the address, a get changes nothing, the post keeps the address out of every block) | yes |
| the list of the blocks (all of them, 100 at most) | `The_first_tab_shows_the_numbers_of_the_span...`, `The_blocks_go_on_by_cursor...` (60 blocks, 25 to a page, the last page without a link, a bad cursor is the first page) | stricter |
| the events (the last 15) | `The_events_come_newest_first...` (25 to a page by cursor, two events of the same moment are not lost at a border) | stricter |
| the chart, today's numbers, the guard bar | `The_chart_is_a_part...`, `The_guard_bar_says_when_the_proxy_cannot_be_read` | new |
| suggestions (`BlockTests`) | `A_rule_that_only_suggests_lists_its_addresses...` (the form to block is filled in with the rule's own length, an exception is never suggested) | yes |
| rule settings (saved on change, checked in the browser) | `The_rules_show_their_numbers...` (a number out of its range or a word at its field, a length that is none of the choices, the limiter's floor and window, the scanner's paths, defaults not stored, a key of another area in the form changes nothing) | the checks are the settings' rules, not the page's |
| exceptions (`BlockTests`) | `The_exceptions_list_what_is_never_blocked...` (20 to a page by cursor, add with each wrong field, remove from either list, an unknown line is 404, a line that cannot be removed is refused) | yes |
| the reload (`ReloadLimiter`) | `The_reload_asks_first...` | yes |
| the shield's cards | `ShieldPageTests` (4): the lists and their switches (a switch not posted is off, a key of another area changes nothing), "Fetch now" through a fetcher that never opens a connection (the 404 of one source is said in words, the other list is kept, no second fetch within the hour), the countries as one form (what is stored, a code that is none is not, a mode that is none is refused, "off" takes the setting away), the permission, the credit of DB-IP next to the countries | new |
| the page budget (`PageBudgetTests`, 10 000 rows of `budget-seed.sql`) | the same test asks every fixed page of protection too; `ProtectionPageBudgetTests` (1) asks every page above with the rows of `budget-seed-protection.sql` and the cursor pages | new |

## The dev scripts

`dev/login.sh` signs in through the 1.0 forms and prints the cookie jar. `dev/forms.sh` (sourced) posts the pages' forms (the app's `Origin`, `X-Base: 1`, the session), `step_up`, `ids`, `route_id`, `setting`/`unsetting` (a card of the proxy's settings), `seed_basic`. Moved: `smoke.sh`, `smoke-gate.sh`, the set-up of `measure.sh`. Not moved (their set-up uses `/api/instance-settings`, `/api/dns-providers`, `/api/domains`, `/api/routes`, `/api/app-grants`, `/api/ddns-jobs`, and the protection settings that are now forms of the Protection pages): `smoke-dns.sh`, `smoke-lists.sh`, `smoke-protection.sh`, `smoke-apps.sh`, `demo.sh`. None was run (no test proxy was started); `dev/forms.sh` was only syntax-checked.

## Findings for the base (one list; struck off = fixed in dev.2 or dev.3)

Phase 1: 1 to 10, 12, 14 fixed in dev.2 (struck off in the history of this file). Open: 11 (the step-up comes before the input check; the guide could say so), 13 (generated stubs name a service from the path), 22 fixed in dev.3 (`check.sh` takes the pre-release line), 23 fixed in dev.3 (`StartAsync(background: false)` also leaves out a factory-registered service; a factory returning `IHostedService` still cannot be named), 25 fixed in dev.3 (the colour step looks for the appearance card).

Group A: A1 ring label ~~fixed in dev.3 (`LabelKey`, `TextKey`)~~; A2 ~~timeline entry with keys: keys fixed, but not for values and zone~~ see 15; A3 ~~one-button form: fixed (`PostButton`)~~; A4 ~~hint with values: fixed~~; A5 `formaction` ~~fixed (`Button.FormAction`), not needed here~~; A6 a post renders without `Load` (the guide has it now); A7 ~~page head wraps: fixed, the bars moved back to the head~~; A9 no cap of the DB reads in `Table` (open).

Group B and merge: 15 a `Timeline` entry takes plain strings (closed with base 1.0.1: `TitleParts`, `MetaParts`, `Words`; `TimelineWords` is gone); 16 a service error that names a field cannot also carry a notice (open); 17 ~~no switch / no check box on a row: fixed (`Has`, `Choosable`)~~; 18 ~~`NewTab`: fixed~~; 19 `PgApplyLock` is one lock for the database (open); 20 ~~a read over the request's connection for settings: fixed (`SettingsRead`); a read that calls something outside still has no place~~; 21 `TableGroup.Count` (open); 24 seed ids per author (a line in the guide).

Group C: 26 live topic from the caller alone; 27 no live region part; 28 `NumberBox` takes a whole number; 29 chart colours are categories only; 30 no span chooser counted back from now; 31 `MenuBadge` only from the page's own read; 32 `Deferred` at most 800 px (the statistics part is 1 700 to 2 400 px; the 0.039 shift not reproduced); 33 `FeedItem` is plain strings; 34 `PageContext` has no `TextSet`; 35 `Meter` takes ints; 36 `Load` runs again after `Again`. All open.

Group D: D1 door card internal; D2 no list field in `SettingsGroup`; D3 `FormState.Value` for several forms; D4 no check list; D5 the walkthrough cannot expect a 4xx page by design; D6 a POST without `Content-Type` answers 500; D7 the sign-in card cannot carry a line of the app; D8 icon buttons of a row on a phone. All open.

Group E: E1 ~~chart labels~~ open (no text keys for chart series); E2 table ids are `Guid` only; E3 no multiple choice as a plain form; E4 ~~one-button form~~ fixed (`PostButton`); E5 a deferred bar whose text can wrap; E6 `Choice` with number and unit; E7 `--pictures` window; E8 country names as a base data set.

New in the closing round: **N1** a timeline entry needs the moment itself (`At`) and a title key with values, else every page with language-dependent words wraps it (= 15, 34). **N2** `Deferred` cannot be taller than 800 px (= 32). **N3** the proxy's settings cards: a card is posted as a whole and a field left out is reset; a script that sets one setting must post the whole card (`dev/forms.sh` keeps the card's keys).

## Not checked

- The app was never started against a copy of the live database (migration 017 on old data); no real provider, proxy or certificate; the gate and the apps' door were tested by tests only, not through a proxy; no smoke script was run.
- Live regions and the live log were never seen changing under real traffic; the statistics page was looked at with a made-up file only in group C's run, not in the closing walkthrough (an empty file).
- The step-up round trip was driven in tests, not in a browser; the settings were saved through the page in tests, not by hand in a browser.
- Memory under 192 MB was not measured (the Docker image builds, see the check section; it was not run).
- The German texts of the new pages were written, not reread by the owner; keyboard use and a screen reader were not tried.

New in the last round (base findings; N4 to N5 for the base, N6 for the Protection pages):

- **N4** `SettingsGroup` writes its own `Form`, so a page of several cards cannot give each an `Id` (the page passes `FormState.Empty` to the cards it did not post).
- **N5** `SpanChooser` offers all six spans and cannot offer a subset; Protection's "today" is a calendar day, not the last 24 hours.
- **N6** `guard.trustedProxy` and `protection.allowlist` had no form on any page: **closed** (see Stopgaps).
- **N7** A table's main action text widens its row and clips the quiet second line on a phone; a cell that must stay readable (DDNS jobs) cannot have one.
- **N8** There is no per-block page, so a block's row on a phone leads nowhere (its main action Release stays); the same for an exception's row.
- "A card is posted as a whole, so a field left out is reset" (N3) is **not gone and cannot be**: a browser always posts every field of a form, and `SettingsGroup.Read` takes a switch that is not posted as off and an empty text as the default. A script must post the whole card (`dev/forms.sh` keeps the keys it set). What is gone is the page blanking other cards after a wrong post.
- Fixed in dev.4 and used: 26 (`LiveCall.Language`, declared values), 27 (`LiveRegion`, one stream), 28 (`NumberBox` text and change), 29 (`ChartSeries.Tone`), 30 (`SpanChooser`), 31 (`IMenuBadges`), 32 (`Deferred` to 3 200 px), 35 (`Meter` fractions), D1 (`AuthCard`), D2 (list kind), D4 (`CheckList`), D7 (`SignInHost`), D3 and the several-forms finding (`Form.Id`, for forms we write ourselves). Still open: 15, 16, 21, 33, 34, E1, E2, A9.

## Trial of 0.5.0 against a copy of the live database (2026-12-04)

The same sealed trial as for 0.4.0: a fresh dump of live (`pre-050.dump` in the volume `caddy_rehearsal_dump`, also the backup before the update) restored into a `postgres:18.6` without network, a copy of the app's data volume, the 0.5.0 image on the database's loopback. Result: `Database ready, 1 migration(s) applied` (40 to 41), healthy, no warning or error; every table has the exact row count of live, only `schema_migrations` grew and the two new tables of the route tools (`tool_staged`, `tool_apply_stamp`) are empty. Not checked: the pages on the copy and the first apply to the real proxy. The deploy is the JulOS chief's (guard, Dockhand).

**The real update to 0.5.0 (2026-12-04, about 20:20 German time),** by the JulOS chief: a fresh dump (`pre-050b.dump` in the same volume), the guard with the 0.4.1 stack file (checked by its sha256) and the deploy through Dockhand; six healthy checks in a row (`GUARD-OK`), the guard removed. The app reports 0.5.0 on base 1.3.1 with 41 migrations, both containers healthy, the proxied sites answer, no warning or error at the start. Not checked: the pages after a sign-in and the first apply through the route tools; "Gesperrte Hosts" must be filled in before the AI uses them. The way back: the 0.4.1 images and `pre-050b.dump`.
