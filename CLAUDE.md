# Caddy: start here

Gives every service on the owner's home server a web address with a certificate, keeps strangers out and shows who knocks; a face for the Caddy web server.

Built on the shared framework. base version: **2.0.1-dev.135** (the copy in `base/`, never edited here).

**Read first:** [base/START.md](base/START.md) (how an app is built; until this copy has it, [base/RULES-INDEX.md](base/RULES-INDEX.md)), then [docs/STATE.md](docs/STATE.md) (what runs, what is open).

## Special here

- Every site hangs on this proxy: a broken apply takes everything offline. Changes are staged and applied, and there is always a way back to the last good config.
- The proxy runs in its own container with its own Go plugins (`caddy/`) and version; it needs its fixed addresses, or another container takes them.
- Certificates are precious: a test proxy on the staging issuer can order certificates for every real name (`docs/LESSONS.md`).
- Protection and sign-in are security borders: a staged change near a host with sign-in or access group needs the owner.
- Other apps and installers rely on the apps door `/api/apps/v1`.

## Where things are

| Path | What |
|---|---|
| `src/Caddy/Logic` | apply, routes, DNS, protection, gate, statistics |
| `src/Caddy/Service` | one class per operation, also the AI tools |
| `caddy` | the proxy image: Go plugins and notice |
| `dev` | test stack: demo, smoke and switch scripts |
| `deploy/stack` | the production stack |

## Look up when needed

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): design and security; read by section
- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are
- [docs/SCOPE.md](docs/SCOPE.md): what it is and is not
- [docs/SWITCH.md](docs/SWITCH.md), [docs/MIGRATE-STACK.md](docs/MIGRATE-STACK.md): moving the stack and the way back
- [docs/PLAN-STORES.md](docs/PLAN-STORES.md): stores onto the request's connection, open
- [docs/REDESIGN.md](docs/REDESIGN.md), [docs/BUILD-PLAN.md](docs/BUILD-PLAN.md), [docs/migration-1.0.md](docs/migration-1.0.md): older plans the code points to
- [docs/LESSONS.md](docs/LESSONS.md): mishaps, read before touching the proxy
