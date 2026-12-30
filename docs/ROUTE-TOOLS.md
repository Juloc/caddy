# Route write tools (2026-12-03)

Status: **built on `claude/deploy-tools`, not released, not deployed.** The chief's answers of 2026-12-03 are in (questions 1, 3, 4, 5, 6 as recommended; question 2: the owner said yes on 2026-12-03). Owner's decision of 2026-12-03 (JulOS `docs/DECISIONS.md`): Caddy gets tools to add, change and
remove routes and to apply them, with its own check; the owner frees them for the chief's agent key. Caddy is the owner's only way to
the server (JulOS sits behind it), so **a bad apply must never cut him off**.

## What was built, and where it differs from the first design

- Tools (`src/Caddy/Service/Routes/RouteToolServices.cs`): `StageRouteCreate`, `StageRouteUpdate`, `StageRouteEnabled`, `StageRouteDelete`, `DiscardStaged`, `PreviewStaged`, `ApplyStaged`, `ApplyStagedWithApproval` (with its read `PreviewApplyStagedWithApproval`), `RollbackToLastGood`, `RollbackToLastGoodWithApproval` (with its read `PreviewRollbackToLastGoodWithApproval`); descriptions in `Texts/tools.en.txt`.
- **No `routes.locked` column.** The locked set is the setting `proxy.lockedHosts` alone, read at every check, so there is no second copy to get out of step. The setting is an instance setting; the tool door has none.
- **Danger (changed 2026-12-22):** the stage tools are `Danger.Routine`; `DiscardStaged`, `ApplyStaged` and `RollbackToLastGood` are `Danger.Dangerous` like the two `...WithApproval` tools (the owner's rule: what discards, overwrites or applies to the live proxy is dangerous; every write waits for his button in JulOS). `ApplyStaged` names `PreviewApplyStagedWithApproval` as its preview. Besides that the refusal, the guard and the rollback below still protect. The four stage tools are main tools. Page services of routes (`CreateRoute`, `UpdateRoute`, `SetRouteActive`, `SetRoutesActive`, `DeleteRoute`, `DeleteRoutes`, `RestoreRoutes`, `ApplyBackTo`, `Apply`, `StartApply`) stay `[NoTool]` with the tool that covers them: none may become a tool that skips `RouteToolRules.Refused`. The other AI tools of Caddy (domains, DNS, protection, providers, apps) are listed with their reasons in `Texts/tools.en.txt` and the `[NoTool]` marks.
- **The history line** is the door's own (TOOL-05: person, way in, client, tool, result, the id of what it made) plus the apply's revision, whose reason is `tool: apply, N changes: host -> target; ...` (up to 500 characters). Host and target are allowed there by the owner's decision of 2026-12-03, a scoped exception to TOOL-05 for these tools only; secrets never. One flag, `RouteToolHistory.IncludeNames`, switches back to the strict form.
- **After the review (2026-12-03):** a locked host also locks every wildcard route that covers it, and no tool touches a custom route; names are compared lower-case without a trailing dot (labels cannot be written otherwise). The watch comes **before** the seal: the revision stays `applying` with the mark `watching` (and the revision to go back to) until the window has passed, a probe that throws is red, and a start that finds such a revision rolls it back (`watch.interrupted`). `RollbackToLastGood` goes to the plain applied revision before the one the live one was built on or restored from (never a `back_to`, never B after a first rollback). `DiscardStaged` takes the apply lock and refuses when the draft holds a change no tool staged (table `tool_staged`, cleared at every seal). The history reason writes scheme, host and port of a redirect and nothing of an answer body. The 30 s gap is kept per token in the database (`tool_apply_stamp`) and stamped only when an apply really starts (not tested: it needs a database).
- A tool apply never rewrites secret files, and is refused when no locked host is set (`apply.no_locked_hosts`) or the live revision is unknown.
- Tests (`tests/Caddy.Tests/RouteToolTests.cs`): the rule, the refusal of a locked host, the guard, the digest, the rollback after three red rounds, two red rounds not enough, a silent canary. Not tested: the stage services against a database (they skip without one; the refusal logic they call is tested directly).

## What exists today (read in the code)

- The writes exist as services (`CreateRoute`, `UpdateRoute`, `SetRouteActive`, `DeleteRoute`, `Apply`, `PreviewApply`, `PreviewBackTo`), all
  marked `[NoTool("... a person decides")]`, `Danger.Dangerous` where they delete or apply. The read tools (`ReadRoutes`, `ReadRoute`,
  `ReadRevisions`, `ReadRevision`, `ReadProxyStatus`) are `[Tool]` already.
- The model is already "stage, then apply" (ARCHITECTURE section 2): an edit changes the database only (a draft); only an apply changes
  Caddy. Apply = lock, read live, build and validate, record, `POST /load` (Caddy provisions everything before it replaces the running
  config), verify (digest + canary + TLS handshake of up to 20 changed routes), seal, or **rollback** to the last applied revision.
- What was missing and is now built: the tools, the definition of a locked route, the watch of the locked hosts after the seal, and the rollback that fires after the seal.

## Tools

Names follow the read tools (`proxy.*`). "Stage" tools change the draft only: the live proxy is untouched, so they are safe to call freely.

| Tool | Input | Kind | Danger | Notes |
|---|---|---|---|---|
| `StageRouteCreate` | domain, label, path prefix, kind `proxy` or `redirect` or `static_response`, upstream host+port (+tls), enabled, `signIn` (default true: a new route asks for a sign-in; its apply therefore goes through `ApplyStagedWithApproval`) | stage | normal | Same validator as the page (`RouteInput.Build`). Custom routes (raw Caddy text) are **not** offered. |
| `StageRouteUpdate` | route id, any of the same fields but `signIn` (who reaches a route is changed in the page) | stage | normal | Refused on a protected route (below). |
| `StageRouteEnabled` | route id, on/off | stage | normal | Refused on a protected route. |
| `StageRouteDelete` | route id | stage | normal | Refused on a protected route. Marks for removal; nothing is removed from the live proxy until an apply. |
| `DiscardStaged` | none | stage | normal | Resets the draft to the live revision's data (the same as "back to this one" for the live revision, without an apply). |
| `PreviewStaged` | none | read | normal | Plain-words changes, warnings, config diff, the locked hosts the apply would touch (must be empty) the hosts with a sign-in it touches (`protectedHosts`) and the addresses everybody would reach afterwards and not before (`opens`, `Reachability.Openings`, the same as the apply window); with either, use `ApplyStagedWithApproval`. |
| `ApplyStaged` | `expect` (digest from the preview), reason (max 200 chars) | **apply** | normal (freed) | The only tool that reaches the live proxy. Needs the digest of the preview, so a change staged after the preview is not applied unseen. Returns the revision with its steps. |
| `ApplyStagedWithApproval` | the same as `ApplyStaged` | **apply** | **dangerous** (never freed) | For a staged set near a gate (below) or one that opens an address. Each call goes to the owner's approval; the preview lists the changes in words and the hosts with a sign-in they touch. Same digest, gap, limit, guard and watch as `ApplyStaged`. |
| `RollbackToLastGood` | none | **apply** | normal (freed) | Loads the last good config again (same safety net). Refused near a gate (below). Meant for the chief who sees a problem after a green apply. |
| `RollbackToLastGoodWithApproval` | `revision` (id the refusal names) | **apply** | **dangerous** (never freed) | The same rollback for a way back that touches a gate; each call is the owner's approval, with the revision, the changes and the hosts shown first. |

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

1. **By setting `proxy.lockedHosts`** (instance setting, changed only in the page, never by a tool): the hosts of JulOS, of Caddy's own
   page and of the Docker app (placeholders: `julos.example.com`, `caddy.example.com`, `docker.example.com`). Settings are not writable
   through the tool door.
2. **Checked at every call** (no column, see above): by the host of the route, in the stage services and again in the apply.

Rules, enforced in the service (not only in the tool): a locked route cannot be updated, switched off, deleted or retargeted by any tool;
a staged create for a locked host and path is refused; moving a **domain** that holds a locked route is not a tool at all. `PreviewStaged`
and `ApplyStaged` compare the built config's entries for the protected hosts with the live ones and **refuse** if they differ in anything
but a no-op. The refusal comes before the load (nothing changed). Changing a protected route stays a job for the owner in the page, where
the existing apply with rollback still guards him.

## A host with a sign-in (2026-12-16)

A **gated host** has a route that is protected (sign-in) or has an access group. A staged set is **near a gate** (`GatedHosts.Touched`, pure, tested) when, for the host of any changed route (added, changed, switched on or off, removed), the live data or the saved data has a gated route on that host at any path (also one on a wildcard that covers it, or on a host a wildcard route of the change covers); also when the change switches the sign-in off or takes the access group away, deletes a gated route, or changes a domain that holds one. A route that is switched off still counts as a gate. Any change to a gated route itself is near its gate, also when the sign-in stays: another upstream (host, port, TLS), another kind, or another host or path (then the old and the new host are both named). A route without its own sign-in or group that is added, switched on or changed so that it may reach what a gated route reaches is near that gate too ("the same target", ARCHITECTURE.md, section 13): it would be a second, open door to the protected app (the same rule the apps door has with `gated_target`). A change for a host with no gated route and no route to a gated target is not near a gate.

- `ApplyStaged` refuses a set near a gate with `route.needs_owner` ("This change touches a host with a sign-in or opens an address to everybody. Use apply_staged_with_approval; the owner approves it.") before anything else, and applies nothing.
- **An opening (2026-12-29):** `ApplyStaged` refuses the same way a staged set that opens any address to everybody (`Reachability.Openings`: open after and not before, matched as the proxy matches, so also a new open route on a fresh host, the old address of a moved home-only route, a wildcard, a domain switched on or renamed). `ApplyStagedWithApproval` may; its preview lists the addresses. The rollback tools keep the gate rule only.
- `ApplyStagedWithApproval` runs the same apply (digest of the preview, 30 s gap, 20 changes, locked-host guard, watch). It is `Danger.Dangerous`, so the door never runs it on a freed key: each call is the owner's approval, which binds the arguments, the digest among them. Its `Preview` (`PreviewApplyStagedWithApproval`, a read with the same input) lists the changes in words, the gated hosts and why they are touched, and says whether the digest named still matches the staged set; when it does not, the apply is refused (`apply.changed_since_preview`), so the approved set is exactly the one that runs.
- `RollbackToLastGood` applies the same rule to the difference between the live data and the revision it would go back to (both counted as sources of gated routes): near a gate it refuses with `route.needs_owner` and names the revision. `RollbackToLastGoodWithApproval` (dangerous, input: the revision id) goes back only to that revision: its `Preview` (`PreviewRollbackToLastGoodWithApproval`, a read) names the revision, lists the changes in words and the gated hosts, and the call is refused (`rollback.changed_since_preview`) when the last good revision is another one by then.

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

One line per tool call, written by the door (TOOL-05): when, the person and the key's name, the tool, the result code, and for a stage tool the id of the route it made.
The apply's revision carries the rest: its digest, its state (`applied`, `rejected`, `rolled_back`, `failed`), its steps (with the failed host named in a rollback), and its reason `tool: apply, N changes: host -> target; ...`, plus the changes in words (as every revision).
**Host and target are in the history by the owner's decision (2026-12-03), a scoped exception to TOOL-05 for the route tools.** It never holds the key, a secret, DNS credentials, a request body or a probe's answer. The one flag is `RouteToolHistory.IncludeNames`.

## Order of work

1. The rule, the guard, the watch and the tools, with tests. Done.
2. Still to do: look at the tools live against the test Caddy with a deliberately broken route (not done: no container was run), the light review (security-relevant slice), then a guarded update on the server by the chief. **Before the first live use the owner sets `proxy.lockedHosts` in the page** (settings, card "Proxy") (JulOS, Caddy's own page, the Docker app); until then a tool apply is refused.

## Questions

Decided by the chief (2026-12-03): 1 both the tools and the apply protect; 3 a 60 s window (three red rounds of 5 s); 4 never through tools; 5 the apply waits up to 90 s; 6 no watchdog container.

2. Answered by the owner (2026-12-03): yes, host and target may be in the history line of the route tools. Built so.
