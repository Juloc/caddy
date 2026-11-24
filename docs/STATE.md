# State: where caddy stands (hand-over page)

Updated 2026-11-24 by the project's own chat (design written). Every session updates this page at the end of its work.

## Where we are

- **Scope agreed** with the owner: [SCOPE.md](SCOPE.md). **Nothing is built.** The repository is the start project of the base 0.2.1 (the example feature "things to remember" is still in `src/Caddy/Items/`); it is local only, there is no GitHub repository yet.
- **Design drafted, for the orchestrator's read-through (the owner is not asked to approve it):** [ARCHITECTURE.md](ARCHITECTURE.md) answers the eight points, details milestone 1 and ends with open points for the orchestrator (each with a proposal). Evening decisions of 2026-11-24 are worked in (custom routes, statistics levels under a ceiling, one person, public repository). No feature code before the orchestrator's order for milestone 1. The old app was read from a shallow clone in the scratchpad (nothing of it is in this repository).
- **Next step:** the owner's answers; then, after the base sync (new look), milestone 1 as described in "Milestone 1 in detail".
- **The look is changing:** the base's UI kit is being reworked (0.3.x: closer to the hub's look, dark mode with the depth and fine borders of the owner's media app, compact rows, capsule groups, chips, a floating action bar). When the owner has approved it, this repository gets it with the base's `scripts/sync-base.sh`. Do not design pages against the old look, and do not build the clickable prototype before the sync.

## What the design must answer (from the scope)

1. The data in plain SQL (domains, certificate plans, routes of three kinds, access groups, blocks, DNS records and DDNS jobs, applied revisions, what an app of the family may ask for).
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
