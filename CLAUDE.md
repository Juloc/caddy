# Caddy: rules of this repository

Gives every service on the owner's home server a web address with a certificate, keeps strangers out and shows who knocks: a face for the Caddy web server. Built on the shared framework, base version: **2.0.1-dev.192**.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- Every site hangs on this proxy: a broken apply takes everything offline. Changes are staged and applied, and there is always a way back to the last good config.
- The proxy runs in its own container with its own Go modules (`caddy/`) and image; it needs its fixed addresses, or another container takes them.
- Certificates are precious: a test proxy on the staging issuer can order certificates for every real name. Read [docs/LESSONS.md](docs/LESSONS.md) before touching the proxy.
- Protection and sign-in are security borders: a staged change near a host with a sign-in or an access group needs the owner. Targets are compared by what they reach (`Logic/Proxy/TargetReach.cs`), never by their text alone.
- The proxy's logs hold no headers and no query. A value the app needs from a request or an answer gets a field of its own (`ConfigBuilder`, `LogFields`).
- Other apps and installers rely on the apps door `/api/apps/v1`.
- The app has no styles of its own but its two colours.
- Nothing private in the repository, also not in tests and pictures.

## Where things are

`src/Caddy/`: `CaddyHost.cs` (what the app is), `Data/` (records), `Logic/` (apply, routes, DNS, protection, gate, statistics; a transaction is taken, never opened), `Service/` (one class per operation, also the AI tools), `Pages/`, `Workers/`, `Integrations/`, `Texts/` (de, en), `Migrations/` (numbered, only added). `caddy/` the proxy image, `dev/` the test stack (demo, smoke and switch scripts), `deploy/stack` the production stack.

[ARCHITECTURE](docs/ARCHITECTURE.md) (read by section), [SCOPE](docs/SCOPE.md), [DECISIONS](docs/DECISIONS.md), [DEVELOPMENT](docs/DEVELOPMENT.md), [ROUTE-TOOLS](docs/ROUTE-TOOLS.md), [SWITCH](docs/SWITCH.md) and [MIGRATE-STACK](docs/MIGRATE-STACK.md) (moving the stack and the way back), plans in [STATE](docs/STATE.md).

## Run and check

- Test what you changed: `devq nice -n 10 dotnet test --project tests/Caddy.Tests/Caddy.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All tests, of the app and of the Go modules, run on GitHub on every push; a release publishes its images only after they are green.
- The test stack: `dev/demo.sh` and the `dev/smoke*.sh` scripts (Docker).
- `dev/document-check.sh` loads the builder's document into the real proxy image (on GitHub with every push). After a change of the builder, write `caddy/testdata/document.json` again: the test `ProxyDocumentSampleTests` with `CADDY_WRITE_SAMPLE=1`.
- Keep `scripts/walkthrough-seed.sql` and `scripts/walkthrough-pages.txt` in step, so every list is walked with rows in it.
