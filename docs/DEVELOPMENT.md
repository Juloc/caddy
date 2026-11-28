# Working on Caddy

## How it is built

- **A family of apps.** Caddy is one of a set of small apps on a shared base (`base/`: accounts, sign-in, settings, the look, the PWA shell, rules in [base/RULES.md](../base/RULES.md)). The base is copied into this repository and is never edited here.
- **.NET 10, minimal API, PostgreSQL** for data (numbered SQL scripts in `src/Caddy/Migrations/`), **DuckDB** for the statistics file. **No build step in the browser:** plain JavaScript modules in `src/Caddy/wwwroot/`, texts in German and English.
- **Caddy with two modules** (`caddy/`): `guard` (rate limiter and block list, reads blocks from a file the app writes) and `netcp` (DNS challenge for the provider). The app talks to Caddy over its admin socket, builds the whole configuration itself from its data, and never leaves a half-applied state.
- The design, step by step: [ARCHITECTURE.md](ARCHITECTURE.md); the scope: [SCOPE.md](SCOPE.md); where it stands: [STATE.md](STATE.md); decisions: [DECISIONS.md](DECISIONS.md).

## Develop

The rules for working here are in [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). Development never touches a real proxy: it uses a **test stack** with a test Caddy (internal certificate authority), a fake DNS provider, a stub upstream and block-list fixtures. Everything listens on 127.0.0.1.

```bash
docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build   # the app on :8080, the test proxy on :18443
scripts/test.sh                                                             # unit and database tests (the database of the test stack)
dev/smoke.sh                                                                # the proof by running, one script per area:
dev/smoke-gate.sh; dev/smoke-protection.sh; dev/smoke-lists.sh; dev/smoke-apps.sh; dev/smoke-dns.sh
dev/login.sh                                                                # a throw-away owner session for curl and the screenshots
```

`dev/demo.sh` fills a fresh test stack with a home-lab demo (domains, routes, DDNS jobs, blocks, lists, an app, two weeks of traffic) and `node dev/screenshots.mjs` takes the screenshots of the README from it; see [screenshots/README.md](screenshots/README.md). The parts of the interface are shown in the catalogue at `http://localhost:8080/base/catalog.html`. Without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Caddy`.

## The README

The README is the product page (DOC-01 to DOC-04 of the base): what Caddy is and does, screenshots with made-up data, how to install it, links here. Work notes, plans, decisions and structure stay in `docs/`.
