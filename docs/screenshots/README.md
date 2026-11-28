# Screenshots

The pictures in the main README. Everything on them is made up: the domains are `example.com` and `example.org`, the services are private addresses of an invented LAN (`192.168.10.x`), the visitors are documentation addresses (`198.51.100.x`, `203.0.113.x`, `192.0.2.x`, `2001:db8::`), the DNS provider is the fake of the test stack and the block lists and country data are the small fixtures of the test stack (hence "test fixture" in the Spamhaus line and the few networks). Names, addresses and the account (`dev`) are the throw-away values of the test stack; nothing here is from a real installation (SEC-06).

| File | Shows |
|---|---|
| `overview-wide-light.png` | Overview (1600x1000, light): status, requests today, protection, certificates, DDNS, recent changes. The hero of the README |
| `routes-wide-light.png` | Routes grouped by domain, with the routes an app asked for, one with sign-in, a redirect and a fixed answer |
| `domain-dns-wide-light.png` | The page of a domain, tab DNS records (records a DDNS job keeps are read-only) |
| `protection-wide-light.png` | Protection: refused requests per hour, the blocks with reasons and country flags |
| `protection-lists-wide-light.png` | Protection, tab Lists & countries: the two block lists and the country rule (block China and Russia) |
| `stats-wide-light.png` | Statistics, 24 hours: requests, page views, traffic, errors, hosts and busiest paths |
| `apps-wide-light.png` | Apps: the grant "Pages" opened, with its two routes and its last calls |
| `settings-wide-light.png` | Settings |
| `overview-phone-dark.png`, `routes-phone-dark.png` | Overview and routes on a phone (390x844, dark) |

## How they were made

On a fresh test stack, with headless Chromium and no packages:

```bash
docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v
docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build
dev/demo.sh                      # the demo data, about ten minutes (see docs/STATE.md, "The demo")
node dev/screenshots.mjs         # all pictures; or name some: node dev/screenshots.mjs overview-wide-light
```

`dev/screenshots.mjs` signs in with the cookie of `dev/login.sh`, sets English and the light or dark scheme, takes the picture and quantizes it with ImageMagick (each file well below 400 KB). **One thing is changed on the way:** the test proxy's own certificate authority issues certificates that live 12 hours, which the app rightly calls "running out". The script sits as a small proxy between browser and app and shows them as certificates of about 40 to 60 days left (only the answers to the browser are rewritten, nothing is stored). Everything else is what the app shows.

The statistics curves come from access-log lines of the last 14 days that `dev/demo-traffic.py` writes (a daily and a weekly rhythm, bots, one scanner burst, one bad hour of one service) and put into the test proxy's log; the protection chart from the same kind of lines for the guard's event log. The newest few requests are real ones through the test proxy.

Not shown: dialogs and sheets, the history tab, the fault states, dark mode wide, light mode on a phone.
