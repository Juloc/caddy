# State: where caddy stands (hand-over page)

Updated 2026-11-24 by the project's own chat (design written). Every session updates this page at the end of its work.

## Where we are

- **Scope agreed:** [SCOPE.md](SCOPE.md). **Design accepted** by the orchestrator (2026-11-24), corrections worked in: [ARCHITECTURE.md](ARCHITECTURE.md). The repository is on base 0.3.1 and stays local until milestone 1 runs.
- **Milestone 1 is being built in slices** (1a test Caddy and proof, 1b data and the pure builder, 1c apply, 1d pages, 1e certificates, 1f custom routes, 1g import and compare). Each slice ends in something that runs against the test Caddy.
- **1a done (2026-11-24):** `caddy/` (the two Go modules copied unchanged, `NOTICE`, own `go.mod`, a Dockerfile with Caddy v2.11.4 pinned), `dev/test-caddy.yml` (test Caddy, fake DNS provider, stub upstream; ports on 127.0.0.1 only), `dev/confirm.sh`. The script proved on a throw-away Caddy: the socket by `CADDY_ADMIN` (mode 660, group 1900), a refused load leaves the running config untouched (the load-bearing claim), an identical load is a no-op and `Cache-Control: must-revalidate` forces it, `GET /config/` equals the canonical candidate, `--resume` after restart and re-creation, the admin block, the adapter shapes of the custom-route wrap and of forward auth, `{$X}` and `import` at adapt time, wildcard coverage without `skip_certificates`. Every "to confirm" in ARCHITECTURE.md is now "confirmed on 2026-11-24" or corrected. **Not verified:** a real certificate order, the DNS challenge (the fake provider only logs in and out), the real proxy.
- **1b done (2026-11-24):** migrations 002 to 004 and 006 (the example feature is gone), `src/Caddy/Proxy/` (model, canonical JSON, `ProxyValidator`, pure `ConfigBuilder`, `ProxyStore` in plain SQL, endpoints for domains, DNS providers and routes, the settings rules), `tests/Caddy.Tests` (41 tests, all pure; the test framework `xunit.v3` is a test-only package). Custom routes are built only from an already adapted text (the check itself is slice 1f). **Not verified yet:** the migrations and endpoints against a running database (comes with 1c).
- **1c done (2026-11-24):** `ProxyGateway` (admin API over the socket), `ApplyEngine` (lock, read live and drift, build, secrets, record, load, verify, seal, roll back, unknown outcome), `RevisionStore`, endpoints `/api/proxy/status|preview|apply` and `/api/revisions` (+ `back-to`), secret files (0440, group 1900), the pending-changes count. 59 tests (the state machine against a fake gateway that fails at every step; every changing endpoint demands the administrator). `dev/smoke.sh` ran green against the test Caddy: wildcard plan with the fake provider, one route of each of three kinds, a refused load changes nothing, a failed verify rolls back by itself, back to a revision, a changed secret forces a load, the proxy keeps serving with the app stopped. **Not verified:** a kill of the app in the middle of an apply (only the reconcile logic is tested, with a fake); the DNS challenge itself.
- **1d done (2026-11-24):** the pages on the base's kit (0.3.1): Overview, Routes (segmented filter, tile rows, pending mark, floating bar "N changes · Review", add/edit dialog with the three kinds, applied changes with "Back to this one"), Domains (domain and DNS provider dialogs, test connection), Review and apply (plain-words changes, warnings, JSON diff under details, steps and outcome), Settings (the base's cards plus the proxy card). German and English texts (243 keys, equal), error and field codes with texts. Looked at in the browser pane: desktop light, phone dark; added a route from the dialog, saw the field errors, reviewed, applied, and the proxy answered for it. Pictures: `/home/juloc/.config/Claude/side-session-notes/local_c4cf848f-94d6-47d0-b6c2-36494118292d/caddy-pictures/`. **Not verified:** the phone width in light mode and the wide width in dark mode (only the other two combinations were looked at), the route dialog for redirect and answer in the browser (the API side was), keyboard use.
- **1e done (2026-11-24):** `CertificateService` (a TLS handshake per name that has a certificate of its own, SNI by the rule "a wildcard is asked with a name below it", the served certificate must really cover the name), the one list on the Domains page (expires, days left, state, issuer), thresholds from the settings (21 and 7 days), a banner on every page for warning/critical, a check after every apply (now, +15 s, +60 s), every 6 hours and on "Check now". 72 tests (the pure rules). Seen in the browser: the test CA's 12-hour certificates are naturally "urgent", which is how the thresholds were exercised. **Not verified:** a certificate that is "missing" in the browser (only in the unit tests and in the acme mode of the smoke script, where the API said pending), warning (amber) state in the browser.
- **Run the proof again** after any change of the Caddy version or the image: `docker compose -f docker-compose.yml -f dev/test-caddy.yml build caddy-test && dev/confirm.sh`.
- **Old app** was read from a shallow clone in the scratchpad (nothing of it is in this repository).

## What the design must answer (from the scope)

1. The data in plain SQL (domains, certificate plans, routes of four kinds, access groups, blocks, DNS records and DDNS jobs, applied revisions, what an app of the family may ask for).
2. How a configuration is built from the data, shown as a diff, validated, applied in one step, verified and rolled back by itself; what Caddy keeps serving when this app is down.
3. How this app talks to Caddy (admin API, files plus reload, or both) and why; no Docker socket, no shell on the host.
4. How a protected route asks for a sign-in (own accounts and the hub), and what the proxy checks on every request.
5. The two existing Caddy modules (protection, DNS provider): what they do, how they are configured, what stays untouched.
6. Statistics: what is read from Caddy's logs, how it is bounded, the CPU budget and how it will be measured.
7. The import from the old app: what is read (read-only), what is not taken over.
8. The test Caddy on the development machine: how it is started next to the app and how "the same hosts answer the same way" is compared before the switch.

## Sources

- The old app is the owner's public repository `Juloc/caddy-ui` (MIT, .NET 10, Razor Pages, EF Core, PostgreSQL, two Go modules for Caddy). Clone it shallowly into your own scratchpad to read it (`gh repo clone Juloc/caddy-ui -- --depth 50`), never into this repository; take ideas and, where it fits, code with its notice. Its docs and examples may contain real names: never copy those here.
- The rulebook: `base/RULES.md`. The working rules: `CLAUDE.md`. The family's plan: the hub's repository, `docs/BASE.md` (sign-in, roles, the contract `/api/about`).

## Not decided yet (ask the owner when you get there; proposals are in the scope)

Old statistics, warnings, the hub's card (raw routes and roles are decided: route kind `custom`, one administrator). Where the one existing mini-site lives at the switch (the project `pages` or a tiny container).

## Who does what

The project's own chat works here on one milestone at a time. Releases, the GitHub repository, the image, the deployment and anything on the real proxy are the orchestrator's (the session in the hub's project) and need the owner's yes. Reading the real installation needs the owner's yes first.
