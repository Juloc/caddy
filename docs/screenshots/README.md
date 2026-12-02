# Screenshots

The pictures in the main README, in the look of base 1.1 (English; wide ones 1440x900 in light, phone ones 390x844 in dark; the window as it is, not the whole page). Everything on them is made up: the domains are `example.com` and `example.org`, the services are private addresses of an invented LAN (`192.168.10.x`), the visitors are documentation addresses (`198.51.100.x`, `203.0.113.x`, `192.0.2.x`, `2001:db8::`), the DNS provider is the fake of the test stack and the country data is the small fixture of the test stack (hence the few networks). Names, addresses and the account (`dev`) are the throw-away values of the test stack; nothing here is from a real installation (SEC-06).

| File | Shows |
|---|---|
| `overview-wide-light.png` | Overview: "Running", requests today with the busiest hosts, protection with the active blocks, certificates, DDNS, recent changes. The hero of the README |
| `routes-wide-light.png` | Routes grouped by domain: services, a route an app asked for ("from Pages"), one with sign-in, a fixed answer |
| `domain-dns-wide-light.png` | The page of a domain, tab DNS records (records a DDNS job keeps are marked) |
| `protection-wide-light.png` | Protection, tab Blocks: refused requests per hour, the four blocks with reasons, country flags and time left |
| `protection-countries-wide-light.png` | Protection, tab Countries: the country rule "block the list" with China and Russia |
| `stats-wide-light.png` | Statistics, 24 hours: requests, page views, traffic, errors, hosts, busiest paths and the live log |
| `apps-wide-light.png` | Apps: the grant "Pages" with what it may do, its two routes and its last calls |
| `overview-phone-dark.png`, `routes-phone-dark.png` | Overview and routes on a phone |

## How they were made

On a fresh test stack, with headless Chromium and no packages (`dev/screenshots.sh`, with `dev/screenshots.mjs` as the driver). Use an own project name so a stack of yours is never touched (`COMPOSE_PROJECT_NAME`), and a folder of your own for the throw-away sign-in (`DEV_LOGIN_DIR`):

```bash
export COMPOSE_PROJECT_NAME=caddy-shots DEV_LOGIN_DIR=$(mktemp -d)
docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build
dev/demo.sh                      # the demo data and the traffic, about ten minutes (see docs/STATE.md, "The demo")
dev/screenshots.sh               # all pictures; or name some: dev/screenshots.sh overview-wide-light
docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v      # and remove the images it built
```

`dev/screenshots.sh` signs in with the account of `dev/login.sh`, sets its language to English and opens each page in a headless Chromium (script on, the window at the size above, the colour scheme of the picture; a page wider than its window is reported). **One thing is changed on the way, in the test stack's database only:** the test proxy's own certificate authority issues certificates that live 12 hours, which the app rightly calls "running out". The stored results of the certificate check are set to 30 to 70 days left under a public issuer's name; the app's own check refreshes them only every six hours, so the pictures are taken at once. Everything else is what the app shows.

The statistics curves come from access-log lines of the last 14 days that `dev/demo-traffic.py` writes (a daily and a weekly rhythm, bots, one scanner burst, one bad hour of one service) and put into the test proxy's log; the protection chart from the same kind of lines for the guard's event log. The newest few requests are real ones through the test proxy. The traffic ends when the demo ends, so take the pictures soon after it (the last hour of a chart is otherwise empty).

Not shown: dialogs and sheets, the history tab, the fault states, dark mode wide, light mode on a phone, the settings pages (they show the test stack's own addresses).
