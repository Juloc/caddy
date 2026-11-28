# Caddy

A web interface for a [Caddy](https://caddyserver.com) reverse proxy in a home lab. You add a domain, a route and a certificate from your phone or your desktop, put a sign-in in front of what should not be public, and see what hits the proxy. Caddy stays the engine: this app writes its configuration, applies it safely and reads its logs.

![The overview page: the proxy is running, requests today, protection, certificates and DDNS](docs/screenshots/overview-wide-light.png)

*Screenshots show a made-up setup (example.com, example.org, documentation addresses) on the test stack, see [docs/screenshots](docs/screenshots/README.md).*

## What it does

- **Domains and certificates.** Add a domain with one certificate per name or a wildcard (and extra wildcards such as `*.os.example.com`). Wildcards are ordered by the DNS challenge through your DNS provider, so nothing has to be reachable from the internet. Expiry is watched and shown on the overview.
- **Routes.** A route is a host name that goes to a service (`photos.example.com` to `192.168.10.21:2283`), a redirect, a fixed answer or a few lines of your own Caddy text. Groups by domain, search, switch on and off, requests of the last 24 hours per route.
- **Apply without fear.** Changes are collected, shown as a plain-words preview and applied together. The app checks the result against the running proxy; if the check fails it rolls back by itself. Every apply is a revision you can go back to.
- **Sign-in in front of a route.** Mark a route "with login" and the proxy sends visitors to this app to sign in (accounts with authenticator app and recovery codes) before the service sees a request.
- **DNS and DDNS.** Read and edit the records of a domain at your provider (collected, previewed, applied, undo). DDNS jobs keep `@`, `*` and chosen names on your changing home address.
- **Protection.** A rate limiter and blocks by hand or by suggestion (request floods, error floods, scanners, bad user agents), two free block lists (Spamhaus DROP, FireHOL Level 1) and country rules (block these or allow only these, with continents). Your own addresses and signed-in devices always pass.
- **Statistics.** Requests, page views, traffic, errors per hour, busiest hosts and paths, slow requests, the clients with their country, a live log. Kept in a small file and read from the proxy's log without load.
- **Apps of the family ask for routes.** Another app can ask this one for its own host name through a key you hand out: only on the domains and names you allow, within limits, and every call is logged.
- **Phone first.** The same interface from 375 px up, light and dark, German and English.

<p>
  <img src="docs/screenshots/routes-wide-light.png" alt="Routes grouped by domain" width="49%">
  <img src="docs/screenshots/domain-dns-wide-light.png" alt="The DNS records of a domain, with the records a DDNS job keeps" width="49%">
</p>
<p>
  <img src="docs/screenshots/protection-wide-light.png" alt="Protection: refused requests per hour and the blocks with their reasons" width="49%">
  <img src="docs/screenshots/stats-wide-light.png" alt="Statistics: requests per hour, hosts and busiest paths" width="49%">
</p>
<p>
  <img src="docs/screenshots/protection-lists-wide-light.png" alt="Block lists and country rules" width="49%">
  <img src="docs/screenshots/apps-wide-light.png" alt="Apps and the routes they asked for" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/overview-phone-dark.png" alt="The overview on a phone, dark" width="24%">
  &nbsp;
  <img src="docs/screenshots/routes-phone-dark.png" alt="The routes on a phone, dark" width="24%">
</p>

## Run it

You need Docker with Compose. The stack is three containers: this app, its PostgreSQL, and Caddy itself in an image that has two extra modules (the limiter and the DNS challenge for the provider). Save this as `docker-compose.yml` in a clone of this repository and start it:

```yaml
name: caddy

services:
  caddy-app:
    build: .
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:8080"    # the interface; put it behind HTTPS (below)
    environment:
      BASE_DB: "Host=db;Database=app;Username=app;Password=caddy"
    volumes:
      - data:/data
      - shared:/run/caddy
    depends_on:
      - db

  db:
    image: postgres:18.6
    restart: unless-stopped
    environment:
      POSTGRES_DB: app
      POSTGRES_USER: app
      POSTGRES_PASSWORD: caddy     # the database has no published port
    volumes:
      - db:/var/lib/postgresql

  caddy:
    build:
      context: .
      dockerfile: caddy/Dockerfile
    restart: unless-stopped
    ports:
      - "80:80"
      - "443:443"
      - "443:443/udp"
    volumes:
      - caddy:/data
      - shared:/run/caddy

volumes:
  data:
  db:
  caddy:
  shared:
```

```bash
docker compose up -d --build
docker compose logs caddy-app     # the setup code is in here
```

1. Open `http://localhost:8080`. The setup assistant asks for the **setup code** from the log and creates the first account (password, authenticator app, recovery codes).
2. **Connect a DNS provider** (page Providers): the customer number and the API key and password of your provider. Today that is [netcup](https://www.netcup.com); the app tests the login and a harmless write before it trusts it. Wildcard certificates and the DNS pages need it.
3. **Add a domain** (page Domains), choose "wildcard" or "single", and set an e-mail for the certificate authority in Settings.
4. **Add a route** (the button on the Routes page), then **review and apply**. The first apply also starts the certificate order.

Everything that must be kept lives in four volumes: `data` (the app's key file and the statistics), `db` (the database), `caddy` (certificates, ACME account) and `shared` (the small folder both containers use). Back up `data`, `db` and `caddy`. Settings live in the app, there are no variables to set.

The interface should not be open on the internet as plain HTTP. Make a route to the app itself (for example `caddy.example.com`, with a sign-in) and tell the app in Settings (Installation, trusted proxies) which front proxy addresses to believe. [deploy/stack/docker-compose.yml](deploy/stack/docker-compose.yml) is the author's own stack file with the release images and two networks of his server; use it as an example of a hardened setup, not as a copy-paste. A lockout (you blocked yourself) is released from the machine: `docker compose exec caddy-app dotnet Caddy.dll blocks release-all`.

## How it is built

- **A family of apps.** Caddy is one of a set of small apps on a shared base (`base/`: accounts, sign-in, settings, the look, the PWA shell, rules in [base/RULES.md](base/RULES.md)). The base is copied into this repository and is never edited here.
- **.NET 10, minimal API, PostgreSQL** for data (numbered SQL scripts in `src/Caddy/Migrations/`), **DuckDB** for the statistics file. **No build step in the browser:** plain JavaScript modules in `src/Caddy/wwwroot/`, texts in German and English.
- **Caddy with two modules** (`caddy/`): `guard` (rate limiter and block list, reads blocks from a file the app writes) and `netcp` (DNS challenge for the provider). The app talks to Caddy over its admin socket, builds the whole configuration itself from its data, and never leaves a half-applied state.
- The design, step by step: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md); the scope: [docs/SCOPE.md](docs/SCOPE.md); where it stands: [docs/STATE.md](docs/STATE.md); decisions: [docs/DECISIONS.md](docs/DECISIONS.md).

## Develop

The rules for working here are in [CLAUDE.md](CLAUDE.md) and [base/RULES.md](base/RULES.md). Development never touches a real proxy: it uses a **test stack** with a test Caddy (internal certificate authority), a fake DNS provider, a stub upstream and block-list fixtures. Everything listens on 127.0.0.1.

```bash
docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build   # the app on :8080, the test proxy on :18443
scripts/test.sh                                                             # unit and database tests (the database of the test stack)
dev/smoke.sh                                                                # the proof by running, one script per area:
dev/smoke-gate.sh; dev/smoke-protection.sh; dev/smoke-lists.sh; dev/smoke-apps.sh; dev/smoke-dns.sh
dev/login.sh                                                                # a throw-away owner session for curl and the screenshots
```

`dev/demo.sh` fills a fresh test stack with a home-lab demo (domains, routes, DDNS jobs, blocks, lists, an app, two weeks of traffic) and `node dev/screenshots.mjs` takes the screenshots of this page from it; see [docs/screenshots/README.md](docs/screenshots/README.md). The parts of the interface are shown in the catalogue at `http://localhost:8080/base/catalog.html`. Without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Caddy`.

## Licence and credits

MIT. The two Caddy modules in `caddy/` come from an earlier project of the author under the same licence; the notice is in [caddy/NOTICE](caddy/NOTICE). Caddy itself is Apache-2.0.

- **IP data by [DB-IP.com](https://db-ip.com)** (IP to Country Lite, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) gives the country of an address.
- Block lists: [Spamhaus DROP](https://www.spamhaus.org/drop/) (copyright The Spamhaus Project) and [FireHOL Level 1](https://iplists.firehol.org/). Both are fetched by your installation, never bundled.
