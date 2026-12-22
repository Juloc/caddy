# Ideas (not agreed, not built)

Things found while apps moved onto the base. Nothing here is built until it gets a line in the changelog.

- **A settable name for the base's own tables beyond the migration table.** The first existing app had an unused table called `instance_settings` and renamed its own. An app that uses such a name could not. Possible: one prefix option for every table of the base.
- **The base sets JSON options for the whole app** (`null` values are left out). An existing app whose clients expect `null` fields had to write its old interface with options of its own. Possible: the base's options only for the base's own endpoints, or a documented way to keep the framework's defaults for a door.
- **A stricter analysis level in the base.** An app that builds with `latest-recommended` and warnings as errors finds 49 places in the base (mostly logging through `LoggerMessage`, the position of `CancellationToken` parameters, two names). The app now holds the copy to the base's own level; raising the base's level is a separate decision.
- **A brake on wrong keys at a door.** A door's check is the app's own; a shared limiter for wrong keys per address would save every app from writing one.
- **Backup and restore** with a recovery key the owner sees once and keeps outside: the server holds only what it needs to encrypt. Until then an app with backups keeps its passphrase outside the database.
- **Two administrators demoting each other in the same moment.** The last-administrator check and the change are one statement, but two such statements running at once can each still see two administrators. The window is tiny; a row lock on the administrators would close it.
- **The bottom bar on the phone lets the list shine through** (seen in the first app in dark mode: rows stay readable behind the labels of the bar). The bar is glass; a stronger fill for `.shell-tabs` would fix it for every app.
- **The session cookie without its `__Host-` prefix.** When an app does not see HTTPS (the proxy in front is not in the trusted list) the cookie is set under a plain name; a page on a sibling host of the same domain could then set a cookie of that name (lock-out, or fixation). Possible: say so loudly in the health answer and the settings page when the app is reached under a real host name without HTTPS, or refuse the plain cookie outside `localhost`.

## What is not here yet

Passkeys, notify and the pairing of hub and app (stage 2 waits for JulOS), the calls of stage 3, a test of the sign-in against the real JulOS, mail, push, background jobs, backup and restore, a test project for the made app. They come when an app needs them (see the changelog).

## The system plan (the owner's idea of 2026-12-01; a plan for decision, nothing built)

The owner described where JulOS and the family of apps should go: JulOS installs and runs everything, every app can be used by his AI, the machines are watched and updated, new apps are made inside. The complete plan is one page in the JulOS repository, `docs/SYSTEM-PLAN.md`, written at his order by another chat so that every chat knows the state and how to go on. This entry is the base's part of it, in short. He said it to another chat: for this chat it is information, not his yes. Ask him before anything is built or a rule changes.

**The one thought.** A service is already the right building block: one class, one operation, one permission. A page and the JSON door are two doors to it. The plan adds more doors to the same services, so a function is written once and the safety stays in one place.

**What the base would need** (the plan's section 6, with sketches in this repository's style):

- **A caller that knows through what it came:** a page, a token the administrator granted, JulOS acting for a named person, or a rule. JulOS's statement about the person is a third kind of the tokens the hub part already checks.
- **A tool door** (MCP): a service becomes a tool for an AI with one mark. The owner's rule for AI is allow-lists only ([AI-CLIENT.md](AI-CLIENT.md)), so nothing is a tool by default; the check reports every service that carries neither the mark nor "no tool", so nothing is forgotten. Each app marks about ten plain main tools; the rest is found by search, because a model that is handed hundreds of tools chooses badly.
- **Danger in the service** (none, routine, dangerous, critical), read by the page, the tool door, the hub and rules; with the name of the service that undoes it and of the read that previews it.
- **Events:** a write says what happened, stored in its transaction, with an id and no content, delivered after the commit. The outbox planned for `notify` would carry them.
- **Workers:** background work that calls a service of the area `System`, with a lock row and a run history. The area exists; nothing uses it yet.
- **Marks that make the description:** widget, search, capture, capability, launcher. The keyed description for the hub and a file for an installer's catalog come from them; the open `/api/about` stays as small as it is.
- **Running on a shared PostgreSQL:** `BASE_DB` and `BASE_DB_PASSWORD_FILE` already allow it. Missing is a pool size: none is set today, so the driver's default of up to 100 connections per pool applies, and there are two pools. On a server with a limit per app the pools must be smaller than the limit.
- **A trial flag, backup hooks, working without a network, passkeys:** each named in the plan with its reason.

**What the planned apps already ask of the base** (from their scope notes): a file part (five apps and the plan's "capture" wait for it), pictures (a new package, the owner's decision), sharing a row, a door for people without an account, connections to outside accounts, a third language, one vendored script for something large, a shared learning engine, mail.

**Rules of this repository the plan would change.** Only the owner changes a rule; the draft texts are in the plan's section 9.2.

- **SEC-07** says a door sets no identity and that a person's session and a key never mix. The tool door's caller is a person, so it is a third way to be a person and needs its own rule.
- **OPS-01 and OPS-02:** a second allowed shape, the app alone with its database on a shared server of the same machine. An app installed alone is unchanged.
- **OPS-03:** one more file an app reads from outside, the one-time code a freshly installed app links itself with.
- **I18N-01:** descriptions of tools are written for a model, in English only; what a person sees stays in both languages.
- **The contract** ([CONTRACT.md](CONTRACT.md), section 3 and "not now"): the hub never updates, restarts or restores an app; no catalogue; no event bus.
- New: the area **TOOL** (five rules) and two additions to **SVC** (danger, events).

**What must stay as it is:** CODE-01, CODE-02, CODE-03, CODE-06, DATA-03, the speed rules, no shared database (separate databases on one server keep that true), and "an app key acts for the app, never as a person" (AI-01).

**The smallest first build,** once the owner has decided the allow-list and the SEC-07 point: the tool door with reads only and a granted token, tried with the first app on 1.0. It needs nothing from JulOS. Done when an AI client answers "what is due today" from that app, and a test proves that person B never gets a row of person A through this door.

**Not checked:** the plan was written from the docs, not from a running system, and against the first lines of the rules only. Read the plan's section 13 before trusting it.
