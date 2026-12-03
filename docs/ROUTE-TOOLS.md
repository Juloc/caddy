# Route write tools (design, 2026-12-03)

Status: **design only, nothing built.** Owner's decision of 2026-12-03 (JulOS `docs/DECISIONS.md`): Caddy gets tools to add, change and
remove routes and to apply them, with its own check; the owner frees them for the chief's agent key. Caddy is the owner's only way to
the server (JulOS sits behind it), so **a bad apply must never cut him off**.

## What exists today (read in the code)

- The writes exist as services (`CreateRoute`, `UpdateRoute`, `SetRouteActive`, `DeleteRoute`, `Apply`, `PreviewApply`, `PreviewBackTo`), all
  marked `[NoTool("... a person decides")]`, `Danger.Dangerous` where they delete or apply. The read tools (`ReadRoutes`, `ReadRoute`,
  `ReadRevisions`, `ReadRevision`, `ReadProxyStatus`) are `[Tool]` already.
- The model is already "stage, then apply" (ARCHITECTURE section 2): an edit changes the database only (a draft); only an apply changes
  Caddy. Apply = lock, read live, build and validate, record, `POST /load` (Caddy provisions everything before it replaces the running
  config), verify (digest + canary + TLS handshake of up to 20 changed routes), seal, or **rollback** to the last applied revision.
- What is missing for tools: (1) the tool door for these services, (2) a definition of "protected route", (3) a probe of the protected
  routes after the apply, (4) a rollback that fires on its own after the apply has sealed (today only inside the apply), (5) the history line.

## Tools

Names follow the read tools (`proxy.*`). "Stage" tools change the draft only: the live proxy is untouched, so they are safe to call freely.

| Tool | Input | Kind | Danger | Notes |
|---|---|---|---|---|
| `StageRouteCreate` | domain, label, path prefix, kind `proxy` or `redirect` or `static_response`, upstream host+port (+tls), enabled | stage | normal | Same validator as the page (`RouteInput.Build`). Custom routes (raw Caddy text) are **not** offered. |
| `StageRouteUpdate` | route id, any of the same fields | stage | normal | Refused on a protected route (below). |
| `StageRouteEnabled` | route id, on/off | stage | normal | Refused on a protected route. |
| `StageRouteDelete` | route id | stage | dangerous | Refused on a protected route. Marks for removal; nothing is removed from the live proxy until an apply. |
| `DiscardStaged` | none | stage | normal | Resets the draft to the live revision's data (the same as "back to this one" for the live revision, without an apply). |
| `PreviewApply` | none | read | normal | Plain-words changes, warnings, config diff, and the list of protected routes the apply would touch (must be empty). |
| `ApplyStaged` | `expectDigest` (from the preview), reason (max 200 chars) | **apply** | dangerous | The only tool that reaches the live proxy. Needs the digest of the preview, so a change staged after the preview is not applied unseen. Returns the revision with its steps. |
| `RollbackToLastGood` | none | **apply** | dangerous | Loads the last good config again (same safety net). Meant for the chief who sees a problem after a green apply. |

Existing read tools are kept: `ReadRoutes`, `ReadRoute`, `ReadProxyStatus`, `ReadRevisions`, `ReadRevision`, `ReadCertificates`.

Limits: at most 20 staged changes per apply (the verify already looks at up to 20 changed routes); one apply at a time (the advisory lock,
a second call answers "another apply is running"); `ApplyStaged` at most once per 30 s per key; no tool takes a raw Caddy JSON or
Caddyfile text, a secret, a DNS provider or a domain (domains and certificates stay in the page); host names are validated as DNS names
and must belong to an existing domain of the installation.

Not offered through tools, on purpose: domains, DNS providers, certificates plans, protection (blocks), the custom route kind, "apply over
a difference" (`AcceptDrift`) and `Force`. A live config that differs from the last revision stops the tool with its message; a person
decides that in the page.

## Protected routes

A **protected route** is one the owner reaches the server through. The set is fixed in two parts:

1. **By setting `proxy.protectedHosts`** (instance setting, changed only in the page, never by a tool): the hosts of JulOS, of Caddy's own
   page and of the Docker app (placeholders: `julos.example.com`, `caddy.example.com`, `docker.example.com`). Settings are not writable
   through the tool door.
2. **By flag on the route row** (`routes.locked`, new column): set for those hosts when the setting is saved, so the check is also a
   data rule, not only a list in a setting.

Rules, enforced in the service (not only in the tool): a locked route cannot be updated, switched off, deleted or retargeted by any tool;
a staged create for a locked host and path is refused; moving a **domain** that holds a locked route is not a tool at all. `PreviewApply`
and `ApplyStaged` compare the built config's entries for the protected hosts with the live ones and **refuse** if they differ in anything
but a no-op. The refusal comes before the load (nothing changed). Changing a protected route stays a job for the owner in the page, where
the existing apply with rollback still guards him.

## Apply with a safety net

`ApplyStaged` keeps the existing apply (ARCHITECTURE section 2, steps 0 to 6) and adds a **probe window** after the seal:

1. **Validate first.** Our own checks (host, path, port, no duplicates, protected-route rule), then Caddy's own validation inside
   `POST /load`. Any failure: state `rejected`, nothing changed, plain message.
2. **Keep the last good config.** `revisions` already stores the config and data of the last `applied` revision; the apply never
   overwrites it, and a revision whose probe window fails is never marked good. The last good revision is also written to
   Caddy's own autosave by `persist`, so a restart serves a complete config.
3. **Probe after the load**, in this order, each with a 5 s timeout: (a) the canary (existing); (b) JulOS: a request through the proxy to
   its protected host with the SNI and Host of that host, expecting an answer that is not 5xx (a login redirect is fine); (c) Caddy's own
   host: the app's `/api/health` through the proxy; (d) the Docker app's host, same way. The probe goes through the public port path the
   owner uses (`proxy.probeAddress`), not around Caddy.
4. **Watch window.** The probe repeats for **60 s** (every 5 s). Success needs all three hosts green in the last two rounds. One red round
   is not enough to roll back (a restart of an upstream), **three red rounds in a row** for any protected host are.
5. **Roll back by itself** on failure: `POST /load` with the last good config, verify digest and canary again, state `rolled_back`, the
   message names the host that failed. If the rollback load itself fails, the state is `failed` and the red banner stays (existing).
6. **The rollback must not depend on the tool caller.** It runs in the app's background (the same worker that runs applies), so it still
   happens when the chief's session ends or the request times out. `ApplyStaged` returns at once with the revision in `applying` and the
   chief polls `ReadRevision` (or the call waits up to 90 s and returns the final state).
7. **Staged changes after a rollback** stay in the draft, marked "last apply rolled back", so nothing is lost and nothing re-applies by
   itself.

What this cannot guard against, and what stays true: if Caddy itself dies or is unreachable, no tool can help; the owner's way in is
then the machine, not the page (stated in `docs/SWITCH.md`).

## The history line

One line per tool call, in the table the base already writes for the tool door (TOOL-05). For these tools it holds:

- when, the key (the chief's agent key, by its id, never the key), the tool name;
- for a stage tool and the apply: **host and path** of the route, the **target** (`host:port`, or redirect target) and the **result code**
  (`ok`, `refused.protected`, `invalid.host`, `rejected`, `applied`, `rolled_back`, `failed`);
- for an apply: the revision id, the digest of the config (not the config), the count of changes, and for a rollback which host failed.

It never holds: the key, secrets, DNS credentials, request bodies, custom route text, answers of the proxy or response text of a probe.
Hosts and targets are the owner's own names; the table is database-only and never leaves the app. The repository holds only
placeholders (C-06).

## Order of work (after the owner's answers)

1. The rule: `routes.locked`, `proxy.protectedHosts`, the refusal in the services. Unit tests for the rule (pure logic, security-relevant).
2. The probe window and the background rollback in the apply, tried against the test Caddy with a deliberately broken route.
3. The tool door marks and the history line. Then the light review (security-relevant slice), then a guarded update on the server.

## Open questions for the owner

1. **Who protects the protected routes: the apply or the tools?** *Recommended:* both. The tools refuse a change on a locked route; the
   apply refuses any config where a protected host differs from live. Alternative: tools only (simpler, but a bug in a stage tool
   could still reach them).
2. **Is the history line allowed to hold host and target?** The base rule TOOL-05 says "never writes a value". *Recommended:* yes, for
   these tools only, host and target names are not secrets; the base chief records the deviation. Alternative: the tool name and result
   only, and the host stays in the revision's diff.
3. **How long is the watch window?** *Recommended:* 60 s, three red rounds of 5 s. Alternative: 30 s (the cut-off is shorter, but a
   slow upstream restart may trigger a rollback).
4. **Should the chief be able to change a locked route at all?** *Recommended:* never through tools; the owner does it in the page.
   Alternative: only a plain `Update` of the upstream port after a typed confirmation in the page.
5. **Does `ApplyStaged` wait for the final state?** *Recommended:* wait up to 90 s and return the result (the chief needs it); the
   rollback runs in the background anyway. Alternative: return at once, poll.
6. **No new container or service is planned.** The probe and the rollback run in the app's existing background worker. Should a second,
   independent watchdog (a tiny container that rolls back even if the Caddy app dies) be built? *Recommended:* no for now; it is one more
   thing to keep alive, and the guard of the update already covers app updates. Alternative: yes, later, if the owner wants it.
