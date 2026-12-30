# The switch: from the old proxy to this app (milestone 6)

The runbook for the day the old installation (the old Caddy UI and its Caddy) is replaced by this app and its Caddy. Everything here is written and tried on the **test stack with made-up data**; nothing was done on the real installation. Steps marked **OWNER** are his alone: they need his yes, his credentials, or knowledge only he has.

## In short

1. Before the day: images released, stack files ready, the old installation exported read-only, the import tried as a dry run, routes compared, one certificate tried against Let's Encrypt staging.
2. The day: the old Caddy stops, the new Caddy takes ports 80 and 443. The gap is a few seconds (measured on the test stack, see "Tried on the test stack").
3. After: the checks below. If anything is wrong: **the way back** (old Caddy starts again on the same ports; the new stack stays as it is for a second try).

## Before the day

1. **OWNER: yes to the switch** and a time with little traffic. Nothing below touches the real installation without it.
2. **Images.** A tag `vX.Y.Z` equal to `Directory.Build.props` runs the tests of `build.yml` and, when they are green, builds and pushes `ghcr.io/juloc/caddy` and `ghcr.io/juloc/caddy-proxy` (`.github/workflows/release.yml`). **OWNER: yes to the release** (releases only with his explicit yes each time).
3. **The stack file** `deploy/stack/docker-compose.yml` goes into the owner's stack repository with the two tags set to that version. Only Caddy publishes ports (80, 443, 443/udp), on IPv4 only (`0.0.0.0:...`): an IPv6 client would arrive through Docker's userland proxy with the gateway address of the Docker network instead of its own; the app has no published port.
4. **OWNER: the Docker networks of the old upstreams.** Caddy must reach every upstream the routes name. In the stack file, attach the `caddy` service to each network the old Caddy used (next to `default`, `proxy` and `julos-edge` in its `networks:`) and declare them `external`. Only the owner knows which stacks those are; the import shows every upstream host name, which helps to find them.
5. **Read-only export of the old installation.** The orchestrator hands over the export (database dump of the old app's schema `caddy_ui` and the Caddyfile the old app generated) outside every repository. Nothing private goes into this repository.
6. **Import, dry run first** (`docs/ARCHITECTURE.md`, section 7). On a throw-away database restored from the export: Einstellungen (after the redesign; today the import dialog on Routen) → Import with a read-only connection string; the dry run lists what would be created, updated, skipped. Read it fully; skipped items are named with the reason. Then the real run into the new app (idempotent: a second run updates, never duplicates).
7. **Compare the routes** against the real old Caddyfile: `scripts/compare-routes.sh /path/to/old/Caddyfile` starts a throw-away reference Caddy with the old file and asks it and the new Caddy the same requests (status, `Location`, body). Every difference is either explained (written next to the route) or fixed before the day.
8. **One certificate on Let's Encrypt staging.** In the new app: Einstellungen → Zertifikate → Test-Zertifikate (staging) on, one throw-away name (e.g. `switch-test.<domain>`) as a route, apply, and see the staging certificate arrive (DNS challenge through the provider, or HTTP when port 80 already points here). Then staging off and the throw-away route deleted. This proves the provider credentials and the challenge without touching Let's Encrypt's production limits.
9. **OWNER: the DNS provider's credentials** are typed into the new app by the owner himself (Anbieter → Neuer Anbieter); they are stored encrypted and never shown again. Nobody else types them.
10. **OWNER: the first sign-in.** The app has no published port: reach it through Caddy on its own host (the route the import made for the app, or one added in the dry run), or from the host with `docker compose exec caddy-app` and the setup code from `docker compose logs caddy-app`.
11. **Backups:** the old installation's volumes (Caddy's data with the certificates, the old app's database) are copied before the day. The new stack's volumes `data`, `db` and `caddy` are the ones to back up afterwards (`shared` holds only sockets, secret files made by the app and logs). The step-by-step move of an installation that runs the earlier stack file is `docs/MIGRATE-STACK.md`.

## The day

1. The new stack is up **without** ports 80/443 bound to the host yet (comment them out for the start) and with the imported, applied configuration; `docker compose exec app dotnet Caddy.dll health` is OK.
2. Stop the old Caddy (`docker stop` of its container; the old app may stay stopped too).
3. Enable the ports of the new `caddy` service and `docker compose up -d caddy`. Caddy starts with `--resume` from its saved configuration and answers at once; certificates it already has stay, missing ones are ordered in the background.
4. **The gap** is the time from step 2 to the first answer of the new Caddy: on the test stack a few seconds (see below). Requests in that gap get no answer (connection refused).

## Checks after

- `scripts/compare-routes.sh` again, now against the live new Caddy (all hosts answer as before).
- In the app: Übersicht shows "Läuft", no change waits, the certificate list has every name, no certificate warning.
- Statistik counts requests (the access log is read).
- Schutz: the block list is the imported one; your own address is under Ausnahmen.
- DDNS jobs, if any, ran once and found the address unchanged.
- Open each host from outside once (phone on mobile data).

## The way back

If any check fails and cannot be fixed within minutes:

1. Stop the new `caddy` service (`docker compose stop caddy`; the rest of the new stack keeps running, nothing is deleted).
2. Start the old Caddy again (`docker start <old caddy container>`). It still has its configuration and certificates; it answers within a few seconds.
3. Note what failed. The new stack is unharmed and ready for a second try; fix, run the import again if needed (it updates), compare again.

## Tried on the test stack

`dev/switch-trial.sh` (with `dev/switch-trial.yml`) plays the whole day with the made-up fixture: the fixture is imported and applied to the new Caddy; an **old** Caddy running the Caddyfile the old app generated for the fixture holds a stand-in production port (19443); a prober asks ten times a second; the old Caddy stops, the new one takes the port (the switch); then the new one lets go and the old one comes back (the way back). It compares six requests before, after the switch and after the way back.

**Result, 2026-11-26** (fresh test stack, one run; `ALL OK`):

| Step | Observed |
|---|---|
| Import of the fixture and apply on the new Caddy | applied |
| Old Caddy on 19443, six requests | all answered (200 ×3 through the stub upstream, 301 with `Location`, 200 fixed text, 502 for an upstream that does not exist in the fixture) |
| **Switch:** stop of the old Caddy to the first answer of the new one | **1 831 ms** |
| The six requests after the switch | answered exactly as before (status, `Location`, body) |
| App health and apply history after the switch | OK |
| **Way back:** the new Caddy lets go, the old one starts again, to its first answer | **1 824 ms** |
| The six requests after the way back | answered exactly as before the switch |
| The new Caddy on its own port after the way back | still answers (a second try is possible at once) |
| The prober (10 per second on one host) | 101 requests, 22 without an answer, in two gaps of about 1.7 s and 1.1 s |

So on the test stack each move costs **about two seconds without answers**. On the real host it can be longer (Caddy loads real certificates from its volume; first requests to a name whose certificate is missing wait for the order). The script's own fault on the first tries (it killed its process group through `kill 0` before printing anything) is fixed.

## What only the owner does or decides

- His yes to the switch, the time, and each release.
- Which Docker networks Caddy joins for the old upstreams.
- Typing the DNS provider's credentials.
- The first sign-in and the second factor.
- Whether a difference found by the comparison is acceptable.

## Done on the real installation (2026-11-27)

Done as above, with these differences: the stack is named `proxy` (the old one is `caddy`); the import read a copy of only the five tables it needs (the old schema held 3.7 GB of statistics); the staging certificate was skipped because the provider test (read and write) passed, and the first real orders showed the Netcup wait problem fixed in 0.1.1; the switch ran detached on the host (`~/proxy/switch.sh`, with an automatic way back after 60 s without an answer), because the terminal used for it itself went through the proxy. Gap: 12.8 s. Details in STATE.md.
