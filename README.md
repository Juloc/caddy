# Caddy

Give every service on your home server a proper web address with a lock in the browser, keep strangers out, and see who knocks, all from your phone or desktop. It is a friendly face for the [Caddy](https://caddyserver.com) web server: you click, it checks the change and puts it live.

![The overview page: the proxy is running, requests today, protection, certificates and DDNS](docs/screenshots/overview-wide-light.png)

*Screenshots show a made-up setup (example.com, example.org, documentation addresses).*

## What it does

- **A web address for every service.** `photos.example.com` opens your photo app, `media.example.com` your media server. Add one in under a minute; the lock in the browser comes by itself and is renewed before it runs out.
- **Nothing breaks by accident.** You see in plain words what will change before it goes live. If something goes wrong, the old state comes back by itself, and you can return to any earlier state with one tap.
- **Only you get in, where you want that.** Put a sign-in in front of any address, or open it to your home network only: everyone else is turned away.
- **Keep unwanted visitors out.** Block an address for a while or for good, let the app suggest blocks for scanners and floods, switch on well-known lists of bad networks, or block whole countries. Your own devices always get through.
- **See who visits.** Requests, errors and traffic per day and per service, the busiest pages, the slowest answers, where visitors come from, and a live view of what is happening right now.
- **Your home address, always right.** If your internet provider changes your home address, the app updates your domain's records by itself. You can also see and change those records here.
- **Works with your other apps.** Apps you install can ask for their own web address, only within the limits you set, and you see at once which service does not answer.
- **On the phone and the desktop**, light and dark, in German and English.

<p>
  <img src="docs/screenshots/routes-wide-light.png" alt="Routes grouped by domain, with the routes an app asked for, one with sign-in and a fixed answer" width="49%">
  <img src="docs/screenshots/domain-dns-wide-light.png" alt="The DNS records of a domain, with the records a DDNS job keeps" width="49%">
</p>
<p>
  <img src="docs/screenshots/protection-wide-light.png" alt="Protection: refused requests per hour and the blocks with their reasons" width="49%">
  <img src="docs/screenshots/stats-wide-light.png" alt="Statistics: requests per hour, hosts and busiest paths" width="49%">
</p>
<p>
  <img src="docs/screenshots/protection-countries-wide-light.png" alt="Country rules: block China and Russia" width="49%">
  <img src="docs/screenshots/apps-wide-light.png" alt="Apps and the routes they asked for" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/overview-phone-dark.png" alt="The overview on a phone, dark" width="24%">
  &nbsp;
  <img src="docs/screenshots/routes-phone-dark.png" alt="The routes on a phone, dark" width="24%">
</p>

## Install

You need a machine with Docker and Compose, and a domain whose records you can change. Clone this repository, save this as `docker-compose.yml` in it and start it. It runs three containers: the app, its database and the proxy.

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
    ports:     # IPv4 only: an IPv6 client would arrive through Docker's userland proxy without its own address
      - "0.0.0.0:80:80"
      - "0.0.0.0:443:443"
      - "0.0.0.0:443:443/udp"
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
2. **Connect a DNS provider** (page Providers), or go without one (see below): choose the provider and give it what it needs (the list below). The app reads and writes records with it, and proves names for a wildcard certificate. "Test" on the Providers page checks the login and every domain that uses the account before you trust it.
3. **Add a domain** (page Domains), choose "wildcard" or "single", and set an e-mail for the certificate authority in Settings.
4. **Add a route** (the button on the Routes page), then **review and apply**. The first apply also starts the certificate order.

**Variables** (all optional, in the `environment` of `caddy-app`; nothing here is needed for the steps above):

| Variable | What it does |
|---|---|
| `CADDY_BOOT_UPSTREAM` | `host:port`. At the first start, while you have no domain, a visit to the server by its IP address is passed to this address (over https with a certificate of the proxy's own authority for the address, and port 80 leads to https). With the first domain it is over. |
| `CADDY_BOOT_ROUTES` | A comma list of `name=host:port`, for example `julos.local=julos:8080,caddy.julos.local=caddy-app:8080`. Read by `caddy-app` (the service with the database), at the first start. Each entry becomes a route of yours, served with the proxy's own authority, which you see on the routes pages and can change or delete. Entries that are not valid are left out and named in the log. |
| `CADDY_ACME_ISSUER` | `internal` or `acme`. At the first start, chooses the certificate authority (`internal` is the proxy's own, for tests); you can change it in Settings afterwards. |
| `CADDY_DNS_CHECK` | `off` makes the status of a first setup say every name points to the server, without asking DNS (tests). |
| `BASE_DB`, `BASE_DATA` | The database and the data folder; the compose file above sets the first. |

**Set up from JulOS:** on a new server, JulOS can hand Caddy your domain and the first names once, and Caddy does the rest: it connects your DNS provider (today netcup only) for a wildcard certificate, or orders one certificate per name, makes the first three routes and tells JulOS how far each name is (its address in DNS, its certificate, its route). The key JulOS uses for this does nothing else and works once; afterwards it is the key of an installation on that domain, like any other.

**DNS providers.** One account per provider; you choose the kind when you make it and it stays. Make a token of its own for Caddy with the least rights from the list, so a leaked one can do little.

| Provider | What you give Caddy | Least rights |
|---|---|---|
| [netcup](https://www.netcup.com) | customer number, API key and API password | the account's own (netcup shows no narrower key) |
| [Cloudflare](https://www.cloudflare.com) | an API token (My Profile, API Tokens, "Create Token") | "Zone: Read" and "DNS: Edit", for the one zone |
| [deSEC](https://desec.io) | a token (your account, token management) | a token of its own for Caddy, with the default rights |
| [Hetzner](https://www.hetzner.com) | an API token of the Cloud project that holds the DNS zone (the DNS part of the Cloud API; the old DNS Console API is shut down) | "Read & Write" for that project |
| [IONOS](https://www.ionos.com) | the API key of the hosting DNS API, written `prefix.secret`, for domains registered at IONOS | a key made only for Caddy |

**Strato** has no DNS API, so Caddy cannot use it as a provider. Use the way below, or make a CNAME of `_acme-challenge.your-name` to a name in a zone you hold at one of the providers above.

**Without a DNS provider.** At your registrar, set one `*` record (and the domain itself) to your server's address, once. Every new name you add as a route then already points to you and works with no provider: choose "single name" with the HTTP proof for the domain, and each name gets its own certificate (port 80 must reach the proxy). What needs a provider: a wildcard certificate (the DNS proof), editing records in the app, and DDNS, which changes the address when your home address changes. Without a provider DDNS has nothing to write to: give the records a fixed address.

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** everything that must be kept lives in four volumes: `data` (the app's key file and the statistics), `db` (the database), `caddy` (certificates, ACME account) and `shared` (the small folder both containers use). Back up `data`, `db` and `caddy`. Settings live in the app; the few variables below only matter at the first start.

The interface should not be open on the internet as plain HTTP. Make a route to the app itself (for example `caddy.example.com`, with a sign-in) and tell the app in Settings (Installation, trusted proxies) which front proxy addresses to believe. [deploy/stack/docker-compose.yml](deploy/stack/docker-compose.yml) is an example of a hardened setup with the release images and two networks; adapt it, do not copy it as it is. A lockout (you blocked yourself) is released from the machine: `docker compose exec caddy-app dotnet Caddy.dll blocks release-all`.

## More

- How each part works: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- Protection, certificates and DNS in detail: [docs/SCOPE.md](docs/SCOPE.md)
- A hardened setup for the internet: [deploy/stack/docker-compose.yml](deploy/stack/docker-compose.yml)
- Working on the code: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- Decisions and their reasons: [docs/DECISIONS.md](docs/DECISIONS.md)
- The screenshots and how they are made: [docs/screenshots](docs/screenshots/README.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)

## Licence and credits

MIT, see [LICENSE](LICENSE). The two Caddy modules in `caddy/` come from an earlier project of the author under the same licence; the notice is in [caddy/NOTICE](caddy/NOTICE). Caddy itself is Apache-2.0.

- **IP data by [DB-IP.com](https://db-ip.com)** (IP to Country Lite, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) gives the country of an address.
- Block lists: [Spamhaus DROP](https://www.spamhaus.org/drop/) (copyright The Spamhaus Project) and [FireHOL Level 1](https://iplists.firehol.org/). Both are fetched by your installation, never bundled.
