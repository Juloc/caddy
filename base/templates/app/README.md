# {{TITLE}}

{{TITLE}} is a small self-hosted list of things to remember, for you and the people you invite: on your phone or in any browser.

## What it does

- **Write it down in seconds.** A thing to remember has a title and a note; the list shows the newest first.
- **Find it again.** Open any entry for its details, change it or delete it.
- **Share the app safely.** You invite people by a link; everyone signs in with a password and an authenticator app.
- **Use it like an app.** Install it on the home screen of your phone; it follows your light or dark setting and speaks German and English.

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app.

For anything but this machine, put a reverse proxy with HTTPS in front and tell the app which one it is: `BASE_PROXY_TRUSTED: caddy` (the proxy's service name or address; see the comment in `docker-compose.yml`) or the same in the app (Settings, Installation, trusted proxies). Without it the app believes `X-Forwarded-*` only from this machine, so behind a proxy in another container every request seems to come from the proxy over plain http. A proxy that connects from 127.0.0.1 needs nothing; a proxy on the host usually reaches a published port from the Docker bridge address, name that.

**If nobody can sign in** (for example the hub took the administrator's role): create an empty file `emergency` in the data folder and restart the app, `docker compose exec app touch /data/emergency && docker compose restart app`. Read the emergency code in the log (`docker compose logs app`), open `/emergency` within 30 minutes and make a new administrator. The file is deleted at the start and the code works once.

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.

## More

- Working on {{TITLE}}: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
