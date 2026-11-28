# Caddy

One container plus PostgreSQL, built on the shared base (version 0.2.1, a copy in `base/`).

## Start

```bash
docker compose up -d --build
```

```bash
docker compose logs caddy-app
```

Open `http://localhost:8080`. At the first start the setup assistant asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the Compose file has no variables, settings live in the app.

Everything that must be kept is in two volumes: `data` (the server's key file, the statistics) and `db` (the database). Back up both.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

## Develop

- Rules: [CLAUDE.md](CLAUDE.md) and [base/RULES.md](base/RULES.md).
- The app's own code is in `src/Caddy/`; `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog.html`.
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Caddy`.

## If you locked yourself out with a block

The guard runs on this app's own address too. The addresses you were seen at in the last 30 days are never blocked, but if it happened anyway (a new address, a block made before this rule), from the machine that runs the containers:

```bash
docker compose exec caddy-app dotnet Caddy.dll blocks release-all
```

That releases every block and rewrites the proxy's block list empty; the proxy reads the file again within two seconds. Blocks the limiter made by itself (after repeated violations) live in the proxy's memory: apply once on the Routes page, or restart the proxy (`docker compose restart caddy`), to clear them.
