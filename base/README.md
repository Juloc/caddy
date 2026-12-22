# base

base is the shared foundation of a family of small self-hosted web apps: one command makes a new app that already signs people in safely, looks finished on a phone and on a wide screen, and runs as one container.

![The start app's list on a wide screen, light](docs/screenshots/start-wide-light.png)

## What it does

- **A new app runs in minutes:** one command writes a complete repository with a small working example, its tests and a Compose file; `docker compose up -d` starts it, and a script keeps its copy of the base up to date.
- **Pages that answer at once and work without script:** every page is made on the server and arrives finished, so a slow phone or a blocked script never leaves a page half there.
- **Signing in is safe from the first start:** a password with an authenticator app or a passkey, recovery codes, a list of devices, no default password, and invitations by a link that works once.
- **Every app looks and works the same, on a phone and on a PC:** one menu, one set of controls, rows, tables and dates, light and dark, German and English; a short change opens in a dialog over the page, a delete goes to a bin for 30 days with an Undo right away, and only a step that cannot be taken back asks first.
- **A desktop in the browser, if you want one:** an app can be a desk with icons, a taskbar, windows you move, snap and minimise, a start menu with search and notifications, and the other apps of the family open in its windows.
- **Each person makes it theirs:** a colour, light or dark, a language and a time zone, and every date and time on every page is shown in that zone.
- **An AI can work in an app for you, safely:** through an optional hub a model reads and changes things as you, through one door every app has; nothing is changed until you allow that tool or approve the exact values, and a page lists every call with a button to undo it.

| Phone, light | Phone, dark |
|---|---|
| ![The start app's list on a phone, light](docs/screenshots/start-phone-light.png) | ![The start app's settings on a phone, dark](docs/screenshots/settings-phone-dark.png) |

![The desk on a wide screen: icons, windows, widgets and the taskbar](docs/screenshots/desk-wide-light.png)

![The catalogue of the parts on a wide screen, dark](docs/screenshots/catalog-wide-dark.png)

## Install

You need git, Docker and the .NET SDK of `global.json`. From a copy of this repository:

```bash
scripts/new-app.sh notes ../notes --accent 152
```

```bash
cd ../notes && docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`, enter the setup code from the log and create the first account. The app runs; replace the example (a list of things to remember) by what the app is for. The parts of the interface with their code are at `/base/catalog` of every running app.

**From 1.x to 2.0:** [docs/UPGRADE-2.0.md](docs/UPGRADE-2.0.md) says what an app does to move, and the way back.

**Update:** `scripts/check-app.sh ../notes` shows how far an app is behind; `scripts/sync-base.sh ../notes` renews its copy of the base from the newest release. Read the changelog first, then build and look at the app.

**Backup:** the base keeps nothing of its own. An app keeps everything in its two volumes (`data` and `db`); back those up as its README says.

## More

- [docs/GUIDE.md](docs/GUIDE.md): how an app uses the base (options of `new-app.sh`, how a page, a service and a text are written, installing as an app, interfaces for devices, the AI).
- [docs/RULES.md](docs/RULES.md): the rulebook with its numbered rules; [docs/DECISIONS.md](docs/DECISIONS.md), [docs/LESSONS.md](docs/LESSONS.md).
- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md): working on the base itself (tests, versions, the pictures).
- [docs/SIGN-IN-WITH-HUB.md](docs/SIGN-IN-WITH-HUB.md), [docs/CONTRACT.md](docs/CONTRACT.md), [docs/AI-CLIENT.md](docs/AI-CLIENT.md): the hub.
- [docs/IDEAS.md](docs/IDEAS.md): what is not here yet. [CHANGELOG.md](CHANGELOG.md), [THIRD-PARTY.md](THIRD-PARTY.md).

Licence: [MIT](LICENSE).
