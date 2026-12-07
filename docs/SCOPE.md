# Scope: what we build now

One page, to keep us on track. **This file says what we build right now and wins whenever a wish and this page disagree.** A new idea goes into [IDEAS.md](IDEAS.md), not into code. Agreed with the owner on 2026-11-24 (asked one by one; his answers are at the end).

Status: **scope agreed, nothing built.** The repository holds only the start project of the base. The next step is the design in `docs/ARCHITECTURE.md`; no feature code before it.

## What this app is

`caddy` manages a Caddy reverse proxy: domains, routes and certificates, who may pass a route, what is blocked, and what hits the proxy. Caddy itself stays the engine; this app writes its configuration and reads its logs. It replaces the owner's existing proxy interface (an older app of his own, called "the old app" below).

## Goal

**From the phone or the desktop, opened through the hub with one sign-in, I add a route, get its certificate, protect it and see what hits it, in an app that looks and works like the rest of the family, shows only what I use, and never breaks the running proxy.**

The four things the old app does badly, in the owner's words, are the aims of version 1.0:

1. **Look and phone:** it looks unlike everything else and is tedious on a phone. Here: the look of the base, phone first.
2. **Its own sign-in:** an extra account and an extra login. Here: the base's accounts and "Sign in with the hub".
3. **Too much, hard to overview:** too many pages and options for what is actually done. Here: every page has to earn its place (the list under "Out of scope" is part of the goal, not a leftover).
4. **Load and reliability:** statistics cost CPU, applying a change feels unsafe, errors are hard to read. Here: a measured budget, and an apply that cannot leave the proxy broken.

## The way

- **A new app next to the old one**, built on the base, developed and tried only against **its own test Caddy** on the development machine.
- The old app keeps running the real proxy until this one can do everything in "Version 1.0" below.
- **The switch happens only with the owner's yes**, takes the existing data over (domains, routes, access groups, blocks; read-only from the old database) and keeps the old app as the way back until the owner says it can go.

## Version 1.0: the app that replaces the old one

One milestone is open at a time. Each ends in something that runs against the test Caddy and can be shown.

| # | Milestone | Done when |
|---|---|---|
| 1 | **Core: domains, routes, certificates** | A domain with its certificate plan (wildcard or single name, DNS challenge through the provider module that exists today). One list of all certificates with what they cover and **when they run out**, and a clear warning in the app before one does. Routes of four kinds: reverse proxy, redirect, fixed answer, and **custom** (free Caddy text for one route, checked with the whole configuration before anything is applied, visible in the diff, administrator only); a path prefix where needed. Per route the certificate is inherited from the domain, the wildcard, or one of its own. Every change goes **preview with diff, validate, apply in one step, verify, roll back by itself when the verify fails**. A list of what was applied, with "back to this one". The routes and domains of the old app can be read in (read-only) and look the same afterwards. |
| 2 | **Access protection for routes** | A route can require a sign-in before it. Version 1.0 has one person, the owner (administrator); groups stay in the data model for later and get no interface beyond what is needed. The owner signs in with **an account of this app or with the hub** (both, so protected routes stay reachable when the hub is down). Sessions as in the base; sign-out everywhere ends them. |
| 3 | **DNS and DDNS** | Records at the DNS provider can be listed and changed; a DDNS job keeps a name on the current public address; every connection has an explicit test. Provider secrets are stored encrypted. |
| 4 | **Protection** | Bot detection, risk rating and blocks for addresses, limits against floods, with the **two existing Caddy modules kept as they are** (not rewritten). A block can be set by hand, expires, and says why it exists. |
| 5 | **Statistics** | Requests, page views, traffic, error rate and a live log, per host and period. **No time limit, but condensed under a storage ceiling:** single requests are kept only briefly, above them sums per host and hour, above them sums per day forever; a ceiling the owner can set makes the finest level condense earlier. Within the CPU budget below, with the page closed and open. |
| 6 | **The switch** | Everything of the old installation is taken over and compared (same hosts answer the same way on the test Caddy). The way back is written down **and tried once**. Then the owner's yes. |
| 7 | **Routes asked for by an app of the family** (after the switch, version 1.1) | An app the owner has connected (first: `pages`, opened through the hub) asks for a host name; this app creates the route and the certificate **by itself, inside limits the owner set once** (which domain, which name pattern, only to that app's own address, public or protected), shows it in the list as "made by <app>", and takes it away when the app says so. Each app has its own key; every such change is in the history and can be rolled back like any other. |
| 8 | **Finish and polish for 1.0** (the owner, 2026-11-28) | (1) **Full width** on wide screens (statistics in more columns; base 0.4.2 does it for every app). (2) **A page of its own per domain** instead of folding open: DNS records seen and edited properly, DDNS, certificates, extra wildcards, its routes (three drafts first). (3) **Known bad networks blocked by lists:** Spamhaus DROP and FireHOL Level 1, fetched daily, shown as blocks with their source; not Tor, not AbuseIPDB (decided). (4) **Countries:** each address shows its country (flag) from a free offline database refreshed monthly; whole countries or continents can be blocked. Lists and countries are matched by Caddy's own address matcher on networks, the two modules stay unchanged. (5) **Statistics:** the most asked paths with their host; a switch "Meine Zugriffe ausblenden" (the owner's own addresses and signed-in devices; on by default). (6) **No init containers** in the stack (the password and the folders made without a separate step). (7) **A README** with realistic demo screenshots. Done when all of this runs on the test stack and on the phone and the desktop, and 1.0 is released as a real GitHub release. |

### Done for 1.0 when all of this works, on the phone and on the desktop

1. Opened through the hub, I am signed in at once; without the hub I sign in with my own account and second factor.
2. I add a route with its certificate in under a minute and see the diff before it is applied.
3. A wrong change never reaches the running proxy: it fails at validate, or is rolled back after a failed verify, and the message says what was wrong in plain words.
4. I protect a route with a sign-in and decide who may pass.
5. I block an address or see why it was blocked, and unblock it.
6. I see what hits a host today: requests, errors, the slowest, the loudest clients.
7. A DNS record and a DDNS job can be set and tested.
8. The navigation has **seven entries** (Übersicht, Routen, Domains, Anbieter, Apps, Schutz, Statistik; settings in the person menu). It was "at most six"; the owner kept seven on 2026-11-30, see DECISIONS.md.

## Before 1.0: still to do (2026-11-29)

Nothing here is built until the owner says go (only two chats build at once). The owner's own notes of the same day are in [IDEAS.md](IDEAS.md).

**From the cleanup of all repos (the owner, passed on by the base chief):**
- **README (DOC-01 to DOC-05):** the README is the product page in English, in the user's words. "What it does" is still technical (DNS challenge, admin socket …): rewrite it for a person who runs a home server and move the details to `docs/`. Screenshots with made-up data in `docs/screenshots/`, made by a script (`dev/screenshots.sh`); work notes stay in `docs/`.
- **Every release:** read the README again, renew the screenshots when something visible changed, and publish a GitHub Release with notes for users from `CHANGELOG.md`. **1.0 is released that way.**
- **LICENSE** is missing although the README says MIT: create it like the base ("MIT License, Copyright (c) 2026 The JulOS authors").
- **Commits only as** `Juloc <25334456+Juloc@users.noreply.github.com>` (the repository's own `user.email` is set to it since 2026-11-29; older commits carry another address).
- **Nothing private anywhere** (`example.com`, `192.0.2.x`). Real domains and a personal path remain only in 6 old commits; the code is clean.
- **Actions pinned by hash** (done); **Dependabot monthly**, one grouped pull request per kind.
- **Base 0.4.12:** Compose truly minimal (app: no `environment`; db: only `POSTGRES_PASSWORD`; an existing database keeps `BASE_DB`; `TZ` can go; the database never gets a port). Read `base/LESSONS.md` and keep `docs/LESSONS.md`. Names in kebab-case. A missing shared part: a stopgap here, tell the base, hand it over. Versions looked up live. Npgsql stays on 10 (.NET 10 LTS).
- **Answers to the owner** end with: Other important / What you need to know / Open questions.

**Found while preparing the demo (2026-11-29):**
- ~~The navigation has seven entries~~: the owner keeps seven (2026-11-30).
- ~~"Zuletzt geändert" on the overview shows an English text ("asked for by pages: …")~~: fixed, the reason is stored as data and said in the reader's language (DECISIONS.md, "The reason of a revision").
- After signing in, the setup page stayed on screen until a reload.
- Signing in through the hub was never tried together with JulOS (item 1 of "Done for 1.0").

**The owner's decisions of 2026-11-30 (asked as a form):**
- **Before 1.0: what was refused, and by which rule.** List and country routes answer with a marker the app reads from the access log. Schutz: the chart splits refused requests into rate limit, blocks, block lists and countries (a click in the legend hides one), and in "Listen & Länder" every list and every country shows how many requests it refused. Statistik: "Blockiert" becomes a type of its own in the chart (out of 4xx), and a switch "Blockierte ausblenden" next to "Meine Zugriffe ausblenden" takes them out of numbers and lists too.
- **Base 0.4.12 before 1.0.**
- **1.0 waits for base 0.5.1** (switch, tables, chart axes on the phone), so it ships without Caddy's two stopgaps.

## Wave 1: addresses for installed apps (the owner's decisions of 2026-12-07)

The Docker app asks for an address when it installs an app of the family; Caddy proposes one (the app's id on the domain for proposals), makes route, certificate and protection when told, and the Docker app deletes it on uninstall. Built here: the installer grant, `GET /api/apps/v1/proposal/{app}`, `PUT` with upstream and reach, the home-only route, the setting `apps.proposalDomain`, the owner's pages for them (design: [ARCHITECTURE.md](ARCHITECTURE.md), section 13). Not built here: the confirmation in the Docker app and its catalog.

## Rules that are special to this app

They come on top of the rulebook of the base (`base/RULES.md`) and the working rules in [CLAUDE.md](../CLAUDE.md).

1. **The proxy in front of everything is production.** Nothing is applied without validate. A failed apply rolls back by itself. If this app is down, Caddy keeps serving its last good configuration.
2. **Development never touches the real proxy.** Only the test Caddy until milestone 6. Reading the old installation is allowed (read-only) once the owner has said yes to it.
3. **No Docker socket, no shell on the host.** The app talks to Caddy through the ways the design names, nothing else.
4. **Secrets** (provider credentials, proxy secrets) are encrypted at rest, never logged, never in the repository, never in an example with a real value.
5. **A budget for load:** with the interface closed the app is close to idle; reading logs is bounded (a slow or huge log never grows memory without limit). The numbers are fixed in the design and measured before milestone 5 is called done.
6. **Less is a feature.** A new page or option needs a line in this file first.
7. **Nothing private in the repository:** no real domain, address, host name or account, also not in screenshots, tests or imported sample data. Examples use `example.com`.

## Out of scope for 1.0

Said out loud so that "too much" does not come back: mini-sites in any form (they become a project of their own, `pages`, see below), health checks of upstreams with their own pages, notifications (later through the hub's push), a page for scheduled jobs, backups beyond what the base gives, separate interfaces for the local network and the internet, more roles than the base has, the import of the very old SQLite data, a design system of its own, rewriting Caddy or its two modules, more than one proxy server, changing how the family signs in.

## Open questions (each with a proposal; they do not block milestone 1)

1. **Mini-sites: decided 2026-11-24, a project of its own (`pages`).** It keeps and serves the small sites; this app only routes to it. What this app owes it is milestone 7 below. Before the switch (milestone 6) the one mini-site of the old installation must live somewhere: in `pages` if it exists by then, otherwise as a tiny container behind a normal route.
2. ~~Raw routes~~ decided 2026-11-24 (evening): they come, as the route kind `custom` (see the decisions).
3. ~~Roles~~ decided 2026-11-24 (evening): one administrator, the owner; no viewer.
4. **Old statistics:** proposal: start fresh; the old app stays readable for a while after the switch.
5. **Warnings** (a certificate about to expire, a failed apply, an attack): proposal: shown in the app in 1.0, as push through the hub later.
6. **The hub's view:** proposal: the app describes itself through the base's contract (`/api/about`); a card in the hub is the hub's work, later.

## How we work here

Scope first (this page), then the design in `docs/ARCHITECTURE.md` (the data in plain SQL, how a configuration is built, validated, applied and rolled back, how a protected route asks for a sign-in, what is read from the logs and how it is bounded, what is taken from the old app and what is not). Then one milestone at a time. Tests only for what is security-critical or pure logic; everything else is checked by running it against the test Caddy, on a phone-sized and a wide window. Docs change with behaviour, in the same commit.

## Decisions of the owner (2026-11-24, asked one by one)

- **What is wrong with the old app:** all four (look and phone, its own sign-in, too much, load and reliability). They are the aims above.
- **The way:** a new app next to the old one; switch only with his yes; data taken over; the old one stays as the way back.
- **In version 1.0, besides the core:** access protection for routes, bot protection and address blocks, statistics, DNS and DDNS. That is why 1.0 has six milestones and a long "out of scope"; milestone 7 is the first step after it.
- **Who signs in at a protected route:** both, an account of this app and the hub.
- **Certificates and wildcard** (asked again on 2026-11-24): in milestone 1, with a certificate list and expiry warnings. **Mini-sites:** the owner wants them as **a project of their own, with this app integrated and everything automatic through the hub** (he rejected "only a route kind here"): see milestone 7; the look of the app follows the base, which is being moved closer to the hub's look first.
- Earlier (2026-11-23): the app is called `caddy`; Caddy stays the engine and is not rebuilt; it keeps statistics, bot detection, flood protection, certificates and DDNS.

## Decisions of the owner (2026-11-24, evening; passed on by the orchestrator)

- **Route kind `custom` comes** as the fourth kind: free Caddy text per route, checked together with the whole configuration before anything is applied, shown in the diff, administrator only. It is no longer out of scope.
- **Statistics without a time limit, condensed under a storage ceiling:** single requests only briefly, sums per host and hour above them, sums per day forever; an adjustable ceiling above which the finest level is condensed earlier.
- **People: only the owner.** Version 1.0 has one administrator, no viewer role. Protected routes are for him only (own account of the app or the hub). Groups stay in the data model, with no interface of their own beyond what is needed.
- **The repository becomes public (MIT), the base too.** Write as if everyone reads along: no real names, addresses or domains, also not in tests and sample data.
- **Mini-sites** stay the project `pages` (later also a connection for agents). Milestone 7 is designed so that one key per app and clear limits are enough.
- **Look:** compact; light like the hub, dark with depth and fine borders; light and dark equal, following the system; it arrives with base 0.3.x. Parts needed from the kit: capsule group (filter All / Protected / Off), chips, tile rows, floating action bar ("2 changes · Apply"). What is missing (diff view, chart, live log, step sequence) is built in the app later with the same tokens.
