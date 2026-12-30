# State

As of 30 Dec 2026.

## What runs

- Last release: v1.0.0-dev.40 (30 Dec), the version `deploy/stack` pins.
- App and proxy container: domains and DNS, routes, protection, shield, sign-in gate, apps door, statistics, AI tools.

## Built, not released

- Logs of the proxy without headers and query; protected targets compared by what they reach; stricter identity headers and sign-out at protected hosts; all tests on GitHub, a weekly look for known holes (`CHANGELOG.md`).
- After the release, on the server: pull both images; then "Apply" once (the overview asks for it); delete or rotate the old access logs and the old container log of the proxy, which still hold what was written before.

## Open, in this order

1. Stopgaps that wait for base parts (marked `stopgap` in the code): switch as each lands.
2. The stores onto the request's connection (`docs/PLAN-STORES.md`): waits for a shared read interface in base.
3. The route tools into base's part for AI changes.
4. The proxy is built without Caddy's ACME server (`caddypki/acmeserver`, `caddy/main.go`): nothing here is a certificate authority for others. An own configuration cannot use an `acme_server` handler. Four holes of `go-jose` v3 without a fixed version stay as named exceptions of the weekly look (`.github/workflows/vulnerabilities.yml`).
5. Renew the screenshots, then 1.0 with the owner's yes, the public repository from a fresh history after a scan.

## Not seen

- A published port of a container reached through the host's own LAN address is not recognised as that container (ARCHITECTURE.md, section 13).

## Not checked

- Undo links and at-once apply in a real browser against a real proxy, Caddy inside a JulOS window.
- A fresh install from the store (refused by design: the fixed addresses come from the running stack).
- The unreleased changes against a real installation and with `dev/smoke*.sh`. The check on GitHub loads the builder's document into the real proxy image, with a stand-in for the gate: logs, user and identity headers.
