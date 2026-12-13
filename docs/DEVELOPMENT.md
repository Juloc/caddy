# Working on Caddy

## How it is built

- **A family of apps.** Caddy is one of a set of small apps on a shared base (`base/`: accounts, sign-in, settings, the look, the PWA shell, rules in [base/RULES.md](../base/RULES.md)). The base is copied into this repository and is never edited here.
- **.NET 10 on base 1.0, PostgreSQL** for data (numbered SQL scripts in `src/Caddy/Migrations/`), **DuckDB** for the statistics file. **Pages are rendered by the server** from C# components (`src/Caddy/Pages/`, a `.css` beside the page that needs it), every operation is a service (`src/Caddy/Service/<Topic>/`), the rules and statements live in `Logic/`; no build step, no script that a page needs (the few parts that follow a live stream bring a small plain module), texts in `Texts/de.txt` and `en.txt`. `wwwroot/` holds only the app's icons.
- **Caddy with two modules** (`caddy/`): `guard` (rate limiter and block list, reads blocks from a file the app writes) and `netcp` (DNS challenge for the provider). The app talks to Caddy over its admin socket, builds the whole configuration itself from its data, and never leaves a half-applied state.
- The design, step by step: [ARCHITECTURE.md](ARCHITECTURE.md); the scope: [SCOPE.md](SCOPE.md); where it stands: [STATE.md](STATE.md); decisions: [DECISIONS.md](DECISIONS.md).

## Develop

The rules for working here are in [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). Development never touches a real proxy: it uses a **test stack** with a test Caddy (internal certificate authority), a fake DNS provider, a stub upstream and block-list fixtures. Everything listens on 127.0.0.1.

```bash
docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build   # the app on :8080, the test proxy on :18443
base/tools/check.sh --quick                                                 # build, file rules, unit and database tests: the check starts a throwaway PostgreSQL and sets BASE_TEST_DB itself (TEST-01); a set `BASE_TEST_DB` (e.g. the test stack on 127.0.0.1:15432) names another database for a plain `dotnet test tests/Caddy.Tests`
base/tools/check.sh                                                         # the one check before a push: build, file rules, tests (page budgets), walkthrough (needs Docker and Chromium)
dev/smoke.sh                                                                # the proof by running, one script per area:
dev/smoke-gate.sh; dev/smoke-protection.sh; dev/smoke-lists.sh; dev/smoke-apps.sh; dev/smoke-dns.sh
dev/login.sh                                                                # a throw-away owner session for curl and the screenshots (1.0: the setup page and the sign-in form, as a browser sends them; BASE_URL and SETUP_CODE name a local instance)
```

The dev scripts on base 1.0 make their data through the pages' own forms: `dev/login.sh` signs in with a throwaway account (the setup page, later the sign-in form) and prints the cookie jar; `dev/forms.sh` (sourced by a script after the login) posts a form as a browser would (the app's `Origin`, `X-Base: 1`, the session, and always a body, `_=1` when a form has no field: a post without a form body is a 400), confirms the person for the pages that ask (`step_up`), finds ids on the lists (`ids`, `row_id`, `route_id`, `domain_id`), sets the proxy's settings (`setting`, `unsetting`) and has one helper for each thing the scripts make: `provider_make`, `domain_make`, `route_make`, `route_delete`, `rule_post` and `rules_default` (the Protection rules), `lists_set`, `countries_set`, `never_add`, `block_release`, `ddns_make`, `ddns_do`, `grant_make`, `grant_rotate`. It adds no address to the server and weakens no check. Every smoke script (`smoke.sh`, `smoke-gate.sh`, `smoke-lists.sh`, `smoke-protection.sh`, `smoke-apps.sh`, `smoke-dns.sh`), `demo.sh` and the set-up of `measure.sh` use it; the JSON addresses that services keep (the apply, the status, the revisions, `/api/blocks`, `/api/shield*`, `/api/dns/*`, `/api/ddns-jobs`, the apps' door) are called as before. The two settings of the guard have pages on 1.0 and the scripts use them: `proxies_set` (the front proxies, `/protection/proxies`), `allow_set` and `allow_clear` (the own addresses, `/protection/exceptions/own` and the remove buttons of the exceptions page).

To run them next to another stack on the machine, give the stack its own project name and the files: `COMPOSE_PROJECT_NAME=caddy-pilot COMPOSE_FILE=docker-compose.yml:dev/test-caddy.yml` (the scripts call `docker compose exec`), and a login folder of its own (`DEV_LOGIN_DIR`). The ports are fixed (8080, 18443, 18080, 15432, 18053), so only one stack runs at a time. **Run each script on a fresh stack** (`docker compose down -v`, then `up -d`): they share the domain `example.com` and the settings, and a script that finds another's leftovers (for instance `smoke-gate.sh` after `smoke.sh`, or `smoke-dns.sh` after a script that made the domain without a provider) fails for that, not for a fault. The test stack of the last round started its proxy, fake DNS and stub from the images that exist locally (a Compose override that names `image:` instead of `build:`), so nothing had to be rebuilt but the app.

`dev/demo.sh` fills a fresh test stack with a home-lab demo (domains, routes, DDNS jobs, blocks, lists, an app, two weeks of traffic) and `dev/screenshots.sh` takes the screenshots of the README from it; see [screenshots/README.md](screenshots/README.md). The parts of the interface are shown in the catalogue at `http://localhost:8080/base/catalog.html`. Without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Caddy`.

## The README

The README is the product page (DOC-01 to DOC-04 of the base): what Caddy is and does, screenshots with made-up data, how to install it, links here. Work notes, plans, decisions and structure stay in `docs/`.
