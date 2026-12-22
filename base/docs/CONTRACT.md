# The contract between an app and the hub (draft for decision)

Status: **draft**, 2026-11-23. Builds on `BASE.md` in JulOS. "Hub" = JulOS. Contract version: **1**. Effort: S = hours, M = a day or two, L = several days.

Two rules decide everything: **an app works alone, as well as with the hub**, and **the hub has no code that knows a particular app**: the app describes itself, the hub works from that description. The contract is small, has three stages, and each stage is useful without the next.

Stages: **1 Describe** (every app, anonymous `health` and `about`), **2 Link** (one sign-in, an AI key, both sides know each other; from the hub or by hand), **3 Offer** (tiles, few settings, actions, push, launchers, roles, backup and update information).

The app serves `/api/health` and `/api/about` (anonymous) and `/api/hub/*` (what the hub calls, needs the hub key). The hub serves `/api/apps/*` (what an app calls, needs the app key). Fields are camelCase English, JSON UTF-8.

## 1. Stage 1: every app

**`GET /api/health`**: no sign-in, cheap, never touches other apps. `down` is HTTP 503, the others 200.

```json
{ "status": "ok", "version": "1.4.2", "base": "0.3.0", "contract": 1, "time": "2026-11-23T08:15:00Z" }
```
`degraded` = works, something is wrong; `down` = cannot do its job. No reasons here (the keyed state of stage 3 has them).

**`GET /api/about`**: no sign-in, no secrets, fixed fields only, `Cache-Control: max-age=300`.

```json
{
  "contract": 1,
  "id": "notes",
  "name": "Notes",
  "description": { "en": "Plain notes with search.", "de": "Schlichte Notizen mit Suche." },
  "version": "1.4.2",
  "icon": "note",
  "accent": "#4F7CAC",
  "start": "/",
  "can": ["hub", "state", "settings", "actions", "notify", "roles", "backup"],
  "embed": { "hub": true },
  "connect": { "back": "/connect/back", "roles": ["admin", "member"], "scopes": ["ai", "signin", "notify"] },
  "provides": [ { "name": "notes.search", "version": 1 } ],
  "needs": [ { "name": "calendar.events", "min": 1, "optional": true } ]
}
```
`id` is a slug, the repository's plain name. `icon` is a name from the base icon set. `start` is a **relative** path, joined by the hub with the address the owner entered. `can` lists what the app implements: a word not listed means "do not call". `provides`/`needs`: section 4. `embed.hub` (built in base 0.4.4): the app may be shown inside a window of the hub; it is true only while the app allows it (`BaseAppOptions.Embeddable`, so per version) and a hub is connected and switched on, and then the app names exactly that hub's origin in `frame-ancestors`. Missing or false: own window only (since 2.0.1-dev.34 an app is embeddable by default; it sets `Embeddable = false` to opt out). `connect` (`{ "back": "/connect/back", "roles": ["admin","member"], "scopes": ["ai","signin","notify"] }`) is how the app wants to be connected to a hub: the return path joined with its own origin, the `signin_roles` it sends and the rights it may ask, the same as its own connect page; a store that reads it connects the app with what a reconnect expects. The session cookie stays `SameSite=Strict`, so a frame works only when hub and app are the same site (https, same registrable domain); a hub offers its window only then.

**Errors** (every `/api` route): HTTP status plus

```json
{ "error": { "code": "validation_failed", "message": "Title is too long.", "fields": { "title": "too_long" }, "retryAfter": null } }
```
`code` is one of `bad_request`, `validation_failed`, `unauthorized`, `forbidden`, `not_found`, `conflict`, `rate_limited` (with `Retry-After`), `confirm_required`, `unavailable`. `message` is English, for developers, with no secrets, paths or stack traces.

**Language, time, units.** Texts for people are a string or an object by language (`en` required, `de` expected, else `en`). Time is UTC ISO 8601 with `Z`; durations whole seconds, sizes whole bytes, fractions 0 to 1.

**Moving forward.** `contract` is a whole number; adding a field or a value never raises it, a change that breaks a reader does. **Readers ignore unknown fields.** An unknown enum value means the safe reading: `status` = `degraded`, `danger` = `critical`, value `type` = not shown. A higher `contract` than the hub knows: stage 1 only, and the hub says so.

## 2. Stage 2: linked to the hub

Two keys, one OpenID Connect client. The **app key** (app to hub) is created by the hub, grants scopes the owner ticked (`ai`, `notify`, `bindings`) and is also the AI key. The **hub key** (hub to app) is created by the hub and lets it read state and run the actions of stage 3. Both are 256 random bits, sent as `Authorization: Bearer`, **stored only as SHA-256** on the receiving side, compared in constant time. The OIDC client (`clientId` = app id, own secret, exact return address) is for people signing in (`BASE.md`); a token of that sign-in may be sent as `X-Hub-Token` so the hub can count per person; nothing depends on it.

The link is **two halves that work alone**: app to hub (sign-in, AI, notify, bindings) and hub to app (tiles, settings, actions). A manual link can do one half only.

### Connect: one sign-in instead of pasting keys (agreed 2026-12-01)

The normal way to link an app is now *connect*, one protocol for the whole family (app to hub and app to app; JulOS docs/SCOPE-HUB.md part e): in the app the owner types only the granter's address, signs in there once, ticks what the app may do, and the app's server fetches its key with a one-time code. **It replaces the pasting of keys and the pairing code below; pasting stays as the fallback** (a granter that does not offer connect, or the network between them is not as the protocol needs). Shaped like the OAuth code flow with PKCE and the issuer in the answer (RFC 9207); keys never pass through the browser, and the granter never calls out to the asking app.

1. The asking app sends the browser to `GET {granter}/connect?app=&return=&want=&state=&code_challenge=&code_challenge_method=S256[&newKey=1]` (the granter may define extras; others ignore unknown ones). `newKey=1` (decision 369, 2026-12-04) is the person's explicit choice to renew the key of this origin, with only the scopes of this grant. `return` is https (http only for this machine), without fragment; bad parameters give an error page at the granter, never a redirect.
2. The granter shows its consent page (the origin large, the whole return address, the name as the app's claim, the scopes to adjust), asks for a fresh proof and goes back to `return?code=<one-time code>&state=<state>&iss=<granter origin>` (or `error=access_denied`). The code is random, kept as a hash, valid 60 seconds, single use, bound to the challenge and to `return`.
3. The asking app checks `state`, `iss` (the granter it sent the person to) and its session, then its server posts `{code, code_verifier, return}` to `{granter}/api/connect/token` and gets `{appId, scopes, key, base, signin}` once. `key` is the one app key with the granted scopes; `base` the granter's public origin; `signin` is the granter's own extra (the hub's client) or null. The app may keep an inner address of its own for server calls. **A reconnect keeps the key when the asker proves it holds it (decision 369):** the granter has one row per origin. The asking app that holds a key for this granter adds the marker `keyKeep=1` to the body of the exchange (the string `"1"` or the number `1`; any other value is `400 invalid_request`) and sends that key as `Authorization: Bearer` (to this granter only, never in an address). Only when the key is the live, not revoked key of this very origin does the granter KEEP it: the answer has `keyKept: true` instead of `key` (exactly one of the two; a key is never sent a second time), and `scopes` lists everything the key holds, the union of what it held and the asked scopes cut to what the granter declares now (a reconnect never removes a scope; only unlinking does). In every other case (no marker, no Bearer, another origin's key, a dead key, a revoked key) the granter makes a fresh key exactly as before (the scopes stay the union while the row's key is live; after a revoke only the scopes of this grant). `newKey=1` at the start is the person's explicit choice: always a fresh key holding ONLY the scopes of this grant (a rotation can narrow). A second key of the granter's own (the hub's `ai: {base, key}`) follows the same text: `ai: {base, keyKept: true}` when it was kept. The hub still sends a NEW sign-in client secret whenever sign-in is asked. An asking app that gets `keyKept` keeps the sealed key it holds and merges the scopes; a `keyKept` answer without an `ai` object leaves the app's AI connection as it is. When it holds no such key it changes nothing and ends with the fixed word `key_missing`. An answer that carries a key replaces every stored copy of the old one (the row, the hub's key, the sign-in client, the AI's connection) in ONE transaction. An old asking app sends no marker and so gets a fresh key as before.
4. Unlink: `DELETE {granter}/api/connect/me` with the key (204); the app forgets the key in any case.

5. **Extras of the request (decision 405, built in base 2.0.0-dev.21).** A granter that wants more than rights from the asking app declares extra parameters (`ConnectOptions.Extras`; the hub: `signin_redirect`, `signin_post_logout`, `signin_backchannel_logout`, `signin_roles=<role,role>`). The base checks them for every granter the same way (an address on the **one origin of `return`**, https or http only to this machine, no fragment; roles a comma list of at most eight role keys), shows them on the consent page, keeps the checked values with the code and gives them to the granter's hook inside the transaction of the exchange, so the granter makes what it needs (the hub's sign-in client) together with the key and answers `signin: {issuer, clientId, clientSecret}` in the same answer. Whether `signin_redirect` and `signin_roles` are required when `signin` is wanted is the granter's own check. Undeclared extras are ignored, as before; a bad one is an error page at the granter.
6. **The install grant (the hub's contract 5.2, built in base 2.0.0-dev.21).** The Docker app installs an app; the hub made an install code (`jos_inst_`, 256 random bits, 30 minutes, single use, bound to the app's origin, kept only as a hash) when the Docker app asked for one with its own key; the installer wrote it into `install.json`; the app's first start posts `{grant: "install", code, origin}` to the same `POST /api/connect/token`, with no verifier, no Bearer and no marker. The granter's hook (`ConnectOptions.Install`) spends the code in the transaction and says what it stands for (rights, name, id at the hub, the address of the granter for the key, extras); the base makes a fresh key (always), runs the hooks of a grant and answers the connect answer. Wrong tries are counted per address in the same bucket as the exchange; a granter without the hook answers `400 unsupported_grant_type`. `install.json` may carry `hubInner` (decision 406): an address for the container's own calls to the hub when the public one cannot be reached from inside (hairpin); nothing people see or compare uses it.

**Built for a hub (base 2.0.0-dev.21, decisions 405 and 406):** points 5 and 6 above. What JulOS sets in `ConnectOptions`: `Extras = ConnectExtra.Signin`, `CheckExtras`, `OnGranted(tx, grant, ct)` (makes the sign-in client from `grant.Extras` and answers `signin`), `Install(tx, call, ct)` (the install code table). Not built: the issue of install codes (the hub's, `POST /api/apps/install-code`), a page that shows the grant of an install before the code is made.

**Built in the base (1.1.0):** both halves (CONTRACT-03, `docs/GUIDE.md`). The granting half is `BaseAppOptions.Connect`. The asking half is on every app: `/settings/connect` starts it (a proof that is used up; the state and the verifier are kept on the server, bound to the session, ten minutes, once), `/connect/back` checks the state, `iss` (the granter the person was sent to) and the origin it arrives at and exchanges the code through the hub's guarded connection, and only what was asked is stored: for the hub the key and its address, the sign-in client and the AI's own connection (`hub.*`, `ai.*`, as pasting by hand stores them), for another app a sealed key read through `AppConnections`. Unlink tells the granter (`DELETE /api/connect/me`) and forgets here with a proof that is used up. Not built: the inner address for the exchange (item 3 above says an app may keep one); pasting stays the way for a network the protocol cannot cross.

### The hub's statement for a tool call (agreed 2026-12-02; built in base 1.3.0)

An app that offers connect with the scope `tools` can be used by the hub's `ai` app as one person, call by call. The `ai` app asks the hub (over a system door) to sign a **statement**, and calls `POST {app}/api/mcp/v1` with `Authorization: Bearer <the connect key with the scope tools>` and `X-Hub-Statement: <the statement>`. The hub is the one trust anchor; an app never trusts a second signer.

- **Form:** a JWT signed ES256 with the keys of the sign-in centre (`{iss}/oidc/jwks`, `kid` rotation as for the ID token), header `typ: "tool+jwt"`. A `tool+jwt` is never an ID token or a logout token and the reverse; each side refuses the other's type.
- **Claims:** `iss` the hub's public origin; `aud` the app's own public origin (exactly one string), exactly as the app gave it as `iss` when the connected app connected to it (the origin in its one form: lower case, no default port, no path), because the app compares `aud` with the address it named at connect and never with the `Host` of the request; `sub` the person's hub `sub`; `azp` the hub's id of the connected caller (the `ai` app), which the app compares with the `client_id` the caller gave when it connected (a request field of connect, below); `cli` `{id, name}` the client, for the app's history only; `tool` the unprefixed tool name; `args` `base64url(SHA-256(RFC 8785 JCS of the arguments))`; `mode` `read`, `approved`, `freed` or `chat`; `stp` optional, a JSON boolean (any other type is refused as `claims`): `true` when the person's "Allow" used a fresh second factor, meaningful only with `mode` `approved` and ignored with any other, and no longer asked by the app: an approved dangerous call runs on the person's press (decision 610); `via` optional, the text `card` (the yes was a press on a suggestion card in another app) or `sheet` (the hub's own sheet, also when absent), any other value refused as `claims`: an approved dangerous tool with `via` `card` is refused as `approval_needed` with its preview, because the card's app names the danger and is not trusted (decision 612); for `mode` `chat` (decision 394; the person's "yes for this chat", for the routine tools of this one app) also `chat` the chat's id (1 to 64 of `A-Z a-z 0-9 - _`), `app` the id of the app the yes is for (it must be the receiving app's own id) and `cex` the end of the yes (unix seconds, after now and at most 24 hours after `iat`), and no `fp` and no `stp: true` (the modes stay apart); these three mean nothing in another mode; `jti` at least 128 bits (22 characters or more); `iat`, and `exp` = `iat` + 60 s. The app accepts it with 30 s of skew.
- **Connect addition:** the connect request (`GET {granter}/connect`) has an optional `client_id`, the id the asking app has at the hub (kebab-case: lower case letters, digits and single dashes, not at the start or the end; at most 64; anything else is refused). The granter shows it, keeps it with the key, and replaces it when the app connects again. A key without one cannot use a statement.
- **A request that is not a tool call** (`tools/list`, `ping`, `initialize`) through a connect key also carries a statement: `tool` is the JSON-RPC method (`tools/list`) and `args` the fingerprint of `params` (`{}` when none). A notification (no id) needs none and does nothing.
- **What the app checks, in this order:** the key (scope `tools`); `typ` and the signature; `iss` (the hub the app is connected to), `aud`, `exp` and `iat`; `azp`; the tool and the arguments of this very call; the `jti` once; the person (`sub`, else `not_found`); the mode (for `chat` its claims are checked with the others, before the body is read: `chat_invalid`, `chat_app`, `chat_end`; `chat` runs a read and a routine write, never a dangerous one, which gets `approval_needed` with its preview; `read` only a read, `approved` a routine or dangerous write with equal fingerprints, `freed` only what the person freed in the app, never a critical tool). Refusals: 401 `invalid_statement` with `data.reason`, 404 `not_found`, 503 `statement_unavailable` (no hub, or it cannot be reached). A tool answer that is refused at the gate carries `error` `approval_needed`, `approval_mismatch`, `read_only`, `critical_tool` or **`step_up_needed`** (an approved dangerous call without `stp: true`; nothing was done, the answer carries the tool's preview so the asking app can propose the call again as a dangerous one).
- **Known limit:** An app restart within a statement's life empties the in-memory list of used statements: a READ statement could then be shown again within that life; a write is safe, its jti is stored in the write's own transaction (decision 352).
- **Without the header** a bearer is an access token (the person's own); a connect key without the header, and an access token with it, are refused.

### Adoption from the hub (the normal way)

1. In the app, the owner opens *Connections* and taps **Allow linking**: the app shows a **pairing code** (8 characters, valid 10 minutes, single use, 5 wrong tries lock it). Without it an unlinked app could be taken by the first one who reaches it.
2. In the hub: *Add app*, address (and, if the hub reaches the app by another name, the inner address) plus the code.
3. The hub reads `/api/about` (timeout 5 s, no redirects, 64 KB, http or https only, owner only), shows what it found and asks the owner which scopes to grant.
4. The hub creates the OIDC client, the app key and the hub key, and sends them once:

```json
POST /api/hub/link
{ "pairing": "K7QM-2WXD", "hub": { "url": "https://hub.example.test", "apiUrl": "http://os:8080" },
  "hubKey": "<generated>", "appKey": "<generated>",
  "oidc": { "authority": "https://hub.example.test", "clientId": "notes", "clientSecret": "<generated>" },
  "scopes": ["ai", "notify", "bindings"] }
```
5. The app stores everything **encrypted in its own database**, switches on "Sign in with JulOS" and `frame-ancestors` for the hub's address, **without restart**. The app then calls `GET /api/apps/me`; if that fails it says so on the Connections page and the hub keeps the entry "pending".

### By hand, in the app (always possible)

*Connections* has three fields: hub address, app key, and an optional OIDC client id and secret. (Built in base 0.5.0: the public address, an optional inner address for the server's calls and the app key, today an AI-only key, on the card `connectionsCard()`; the OIDC client stays on the card of the central sign-in. The hub key, notify and pairing wait for JulOS. No `HUB_URL` or `HUB_OFF` variable: OPS-03 allows none, and without a key nothing reaches the hub.) The owner creates the app key in the hub (*Apps, key for an app not yet adopted*, shown once) and pastes it. For the other half the app shows its own generated **hub key** once; the owner pastes it at the app's entry in the hub. Applied at once, no restart.

### What may be in environment variables

Only what is needed before the app can ask anyone: `HUB_URL` (seed for the address if the setting is empty) and `HUB_OFF=1` (switches every hub feature off; wins over the setting). **Never a key, a secret or a pairing code**: they would live in Compose files, `docker inspect` and logs. Keys live in the database.

### Unlinking

From the hub: `DELETE /api/hub/link` with the hub key; the hub revokes both keys and the OIDC client. From the app: *Disconnect* calls `DELETE /api/apps/me` with the app key (best effort) and forgets everything locally in any case. If either side is gone, the other side's button still works: the hub shows "app unreachable, remove entry", the app shows "hub unreachable, disconnected". Both are idempotent. People who only signed in through the hub keep their account and set up the app's own sign-in by recovery.

### When the hub is away: nothing fails

App sessions are the app's own and keep working; its own sign-in form stays; AI calls answer `unavailable`; push messages wait in the base's outbox (500, 24 hours); bindings (section 4) keep working app to app. Hub polls are slow (health 30 s, state 60 s, with back-off).

## 3. Stage 3: what the hub may show and do

Everything below is answered with the **hub key**, never anonymously. The app describes it once and the hub renders it:

**`GET /api/hub/schema`**

```json
{
  "values": [
    { "id": "unread", "label": { "en": "Unread" }, "type": "number" },
    { "id": "storage", "label": { "en": "Storage" }, "type": "bar" },
    { "id": "lastSync", "label": { "en": "Last sync" }, "type": "time" },
    { "id": "recent", "label": { "en": "Recent" }, "type": "list" }
  ],
  "settings": [ { "id": "digest", "label": { "en": "Daily digest" }, "type": "bool" },
                { "id": "smtpPassword", "label": { "en": "Mail password" }, "type": "secret" } ],
  "actions": [ { "id": "emptyTrash", "label": { "en": "Empty trash" }, "kind": "post", "danger": "dangerous" },
               { "id": "export", "label": { "en": "Export" }, "kind": "link", "href": "/export" } ],
  "launchers": [ { "id": "new", "label": { "en": "New note" }, "icon": "add", "href": "/new" } ],
  "roles": [ { "id": "admin", "name": { "en": "Administrator" } }, { "id": "member", "name": { "en": "Member" } } ]
}
```

**State values: `GET /api/hub/state`** (poll, `ETag`, at most 50 values; texts only, never HTML):

```json
{ "values": [ { "id": "unread", "value": 12, "tone": "ok" },
              { "id": "storage", "value": 0.62, "text": "62 %", "tone": "warn" },
              { "id": "lastSync", "value": "2026-11-23T07:55:00Z" },
              { "id": "recent", "items": [ { "text": "Shopping list", "href": "/n/41" } ] } ],
  "issues": ["mail_not_set"],
  "backup": { "last": "2026-11-23T03:00:00Z", "ok": true },
  "update": { "latest": "1.5.0", "notes": "/changes" } }
```
Four types only: `number`, `bar` (0 to 1), `time`, `list` (at most 10 items). `tone` is `ok`, `warn`, `bad` or absent. `issues` are fixed codes the hub can show or turn into a push rule. Anything richer is the app's own page, opened with `start`.

**Settings** (`GET`/`PUT /api/hub/settings`): only what the app flags for the hub, at most 20, **never** security settings. Types `bool`, `text`, `number` (`min`, `max`), `choice` (`options`), `time`, `secret`. A secret reads as `{ "set": true }`, is written with a value, cleared with `null`, and never travels back; the hub asks the second factor for it. The app validates and answers `validation_failed` per field.

**Actions** (`POST /api/hub/actions/{id}`). `kind: "link"` is a plain relative address opened in the browser as the signed-in person: it changes nothing by itself (the app's own page asks). `kind: "post"` is done by the hub with the key and **never by GET**. `danger` is one of the three levels the hub already uses for host actions: `routine` (small sheet, Execute), `dangerous` (warning plus tick) and `critical` (warning, red line, tick, never below the tick). The hub runs the two-step confirmation and sends the result of it:

```json
POST /api/hub/actions/emptyTrash
{ "by": "<hub user id>", "danger": "dangerous", "confirmed": true, "requestId": "<uuid>" }
```
The app answers `200 {"ok":true,"message":"Trash emptied"}` (over 10 s: `202` and progress as a state value), may refuse with `409`, audits `by` and `requestId`, and treats a repeated `requestId` as the same request.

**Push** (`POST /api/apps/notify`, app key with scope `notify`):

```json
{ "kind": "reminder", "title": "Water the plants", "body": "Due today", "href": "/t/7",
  "audience": { "person": "<hub user id>" }, "dedupe": "plants-2026-11-23" }
```
`audience` is `{ "person": id }` or `{ "role": "admin" }`, **only people who hold a role in this app**; never everyone, never someone else's people. Limits: title 60 and body 200 characters, plain text, `href` relative (the hub joins it with the registered address), 20 messages per app per hour, 5 per person per hour, the same `dedupe` is dropped for 30 minutes, quiet hours of the person apply. The hub **prefixes the app name** so no app can pass as the hub, and keeps the rule of PUSH.md: nothing private in a message.

**Built (step H5, base 2.0.0-dev.20, CONTRACT-04, decision 404):** the hub's door exists (JulOS, 2 December 2026: answer `{results:[{person,delivered}],dropped?}` with `delivered` one of `hub`, `app`, `quiet`, `limit`, `none`, `failed`; errors `{error:{code,message}}`; `429 rate_limited`, `403 scope_missing` and `app_disabled`; the right `notify` is given only together with the sign-in through the hub) and so is the base's client. An app sets `BaseAppOptions.SendsHubMessages = true` and calls `HubMessages.QueueAsync(tx, new HubMessage(kind, title, body, HubAudience.OfRole("admin"), "/stacks/web", dedupe), ct)` inside its own write; the outbox (table `hub_messages`, at most 500 waiting, 24 hours, the older dropped with a code) is sent by `HubMessageFlusher` while the app is connected to the hub with the scope `notify`, with a backoff on 429, 5xx, a redirect and silence, and a drop on any other 4xx. The administrator ticks "Messages to people through the centre" on `/settings/connect` (the sign-in comes with it), and sees the state on `/settings/connections`. Nothing is forwarded from the bell automatically.

**Google client** (`GET /api/apps/v1/google-client`, app key with the strong scope `google`, decision 857; JulOS decision 144): `200 {"clientId","clientSecret","version"}` with `Cache-Control: no-store`, `401` bad key, `403` no right, `404 not_set`, `429` after 30 calls an hour. The base asks only while the app names the google outside provider, has no own client, and its connection to the hub carries `google` and the key that connect stored; it keeps the answer sealed (never in a log or a page), asks again at most every ten minutes, drops it on 401, 403 and 404 and keeps the last good one on 429, a fault or silence (`OutsideHubClient`).

**Roles.** The schema's `roles` is what the hub offers when assigning people; the chosen ones arrive in the sign-in statement as `roles`. Unknown roles are ignored, none means no access. Every app has `admin` and `member`.

**Backup and update.** The app keeps its own backup (base Data part); the contract adds `backup` in state (last time, ok; the hub can push "no backup for 3 days") and the reserved routine action `backup.run`. **Restore stays in the app** (critical, recovery key); the hub never restores. `update` in state says a newer version is known; the hub shows a quiet note and **never updates an app** (SELF-UPDATE.md).

## 4. Capabilities between apps

A capability is a name, a whole version and a small API under `/api/cap/{name}/v{n}/`, written in one short file in `base/docs/capabilities/` (`calendar.events`, `receipts.documents`, `arr.requests`). A provider lists it in `provides`, a consumer in `needs` (`optional`: the consumer works without it). No shared database or cookie; only this API.

**Binding through the hub:** the owner connects "notes needs calendar.events" with one choice in the hub (or the hub offers it because exactly one provider exists). The hub makes a **pair key** for that one pair: it tells the provider (`PUT /api/hub/grants/{name}`: key hash, consumer id) and the consumer (`PUT /api/hub/bindings/{name}`: address, pair key). **By hand:** the provider's *Connections* page has *Access for other apps*: name a capability and get a key shown once; the consumer's page has address plus key per need. After the binding the two apps talk **directly**; the hub is not in the path, so the binding survives the hub being down. The consumer treats the provider as unreliable (3 s timeout, cache, "not available" in its own UI); the provider checks the key's capability on every call. Removing a binding removes the key on both sides.

**Whose data (the owner's rule, 2026-11-30):** a pair key opens the data of **all** people in the two linked apps. There is no consent step per person, and no header names a person to grant access. A person appears only as a **filter**: a call may add the query parameter `person=<hub sub>`, and the provider answers only that person's rows (for example receipts asking finance for the bookings near one receipt of person A). Without it, the provider answers every person's rows. Every row a capability returns carries `person` (the owner's hub `sub`, or `null` for a local-only account), so the consumer can map rows to its own people. The filter is never the protection: whoever holds the pair key may ask for anybody. A capability file names which data it opens, and the owner decides that when he binds the pair.

**Each person sees only their own linked data (the owner, 2026-11-30, confirmed in the finance chat):** only the admin binds two apps; after that every person automatically sees their own linked data and no other. Because the filter is never the protection, this guarantee lives in the **consumer**, which MUST:
- always ask with `person=<hub sub>` of the signed-in person;
- show a row only when its `person` equals that sub, and drop every row with another person or none;
- have a test that person B never sees a row of person A, even when the provider sends it.

A provider MUST mark every row with its `person`, never return the data of a share (only the person's own rows), and return only the fields the capability file names, with one exception (decision 560, the owner, 13 Dec 2026): a row of something that is **shared with the asking person** (a shared list, a shared folder) may be answered, marked `shared: true`, with `person` set to the **asking person's `sub`** (the `person=` of the call), not to the sub of the one who owns it. So the consumer's rule stays one line (drop every row whose `person` is not the signed-in person), and a shared row reaches exactly the people it is shared with. A row that is shared with nobody else stays as before (`person` is its owner, no `shared` mark). The mark is information for the consumer (it may show "shared"); it never widens what the consumer does with the row, and the provider answers a shared row only for a call that names the person it is shared with. A person without a hub `sub` (a local account) sees no linked data.

## 5. Security

- **Anonymous:** `health` and `about` only, fixed fields (name, version, colours, capability words). No paths, hosts, user names, database names, counts, error text or absolute URLs. The version is visible on purpose and permits nothing; the proxy may hide both routes from the Internet, the hub reads them from inside.
- **Keys:** hash only, constant-time compare, https or a private network only (the hub never sends a key over plain http to a public address). The app's identity comes **from the key**, never from a request field. Rotation: the hub sends a new bundle with the old key; the old one works 10 more minutes.
- **Rate limits:** anonymous 60 per minute per address; keyed 120 per minute per key; wrong keys 10 per minute per address, then `rate_limited`. Notify and AI have their own budgets.
- **No open redirects:** every link of an app is relative and joined with the address the owner registered; the hub follows no redirect of an app. **No actions by GET**, no state change on anonymous routes.
- **Audit on both sides:** the hub: adoption, keys, every action (prepared, denied, started, result, as `host_audit`), notify sent or dropped and why. The app: link, unlink and every hub call that changes anything, with `by` and `requestId`. No secrets or content in a line.
- **A bad or taken-over app** can at most: show wrong numbers and texts in its own tile (plain text, never HTML; 64 KB, 50 values, 20 actions, 20 settings; its name always beside it); push to its own people within limits (prefixed with its name); spend its AI budget; link to its own registered address. It **cannot** read another app's state or keys, touch hub sessions, act as a person, make the hub call an address of its choice, or run anything in the hub. One tap blocks it: keys revoked, OIDC client off, its sessions ended.
- **A taken-over hub** can only do what apps expose: read state, change flagged settings, run listed actions at their confirmation level. The contract has no file access, shell or database; the hub's sign-in is the one door and gets its own review (`BASE.md`).

## 6. What the hub builds, what the base brings

| JulOS part | Effort |
|---|---|
| Registry of apps (address, inner address, status, block) and the poller for health and `about` | M |
| Tile and window per app from `about` (icon, accent, name; window with the app, phone page, "open in tab" fallback) | M |
| Adoption: pairing code, key and OIDC client creation, handover, manual key creation, unlink | M |
| Display of health, version, base version, update note, backup age; push on "app down" | S |
| Value renderer (four types) and tiles on the start screen | M |
| Settings form and actions with the three confirmation levels (reuses `ConfirmPolicy`, history) | M |
| `POST /api/apps/notify` with scopes, audiences, limits (the app keeps its own outbox) | S |
| Launchers on the start screen and the dock menu | S |
| Roles per app in people management and in the sign-in statement | M |
| Bindings: grants, pair keys, the Connections view | M |

The **base brings** (an app writes no contract code): middleware for errors, rate limits and key checks; `health` and `about` from one object; the *Connections* page; the encrypted key store; a hub client with timeouts and the notify outbox (built, step H5); claim-to-role mapping; audit hooks; `frame-ancestors` from the linked hub. The app only describes itself:

```csharp
builder.AddBase(app => app
    .Describe(new AppManifest
    {
        Id = "notes", Name = "Notes", Icon = "note", Accent = "#4F7CAC", Start = "/",
        Description = new("Plain notes with search.", de: "Schlichte Notizen mit Suche."),
        Roles = ["admin", "member"],
        Provides = [new("notes.search", 1)],
        Needs = [new("calendar.events", min: 1, optional: true)],
    })
    .Value("unread", ValueType.Number, ctx => notes.CountUnread())
    .Setting("digest", SettingType.Bool)
    .Action("reindex", Danger.Routine, ctx => search.Rebuild())
    .Launcher("new", "/new", icon: "add"));
```
`can` is computed from what is registered; an app that registers nothing is a valid stage 1 app. Rules get numbers (`CONTRACT-01` ...) and tests in the base (anonymous routes carry no forbidden field, wrong key gives 401 in equal time, unknown fields are ignored).

## 7. Order, open questions, not now

**Order.** (1) Base: stage 1 in the Web part; `notes` meets it. (2) JulOS: registry, poller, tile and window: every app appears, adoption by hand. (3) Stage 2 together with the sign-in provider and the AI gateway: `notes` is adopted. (4) Stage 3 in slices: values, then push, then actions and settings, then launchers and roles, then backup and update. (5) Capabilities when the first real pair needs one (for example `notes` and `calendar`).

**Open questions** (my proposal first):
1. **Pairing code for adoption.** Proposal: required (section 2), because otherwise the first caller owns a fresh app. Alternative: no code while the app is in its setup assistant.
2. **Version visible anonymously?** Proposal: yes; the proxy may hide the routes from the Internet.
3. **App inside a hub window (iframe)?** Proposal: yes on desktop with `frame-ancestors` set at linking, full page on phone, "open in tab" as fallback.
4. **Settings in the hub: read only or editable?** Proposal: editable for what the app flags, secrets only with the second factor, security settings never.
5. **One app key with scopes, or one key per use?** Proposal: one key with scopes the owner ticks; pair keys stay separate.
6. **Update information:** should an app check its own releases, or should the hub look at releases of all repositories once? Proposal: the app reports `update` only if the owner switches it on; the hub reads no repositories for apps.

**Not now, on purpose:** no plugin system and no code from the hub running in an app; no marketplace or catalogue; no remote shell, file access or container control in apps (the hub never updates or restarts an app); no generic UI language (four value types, forms, links; deeper pages are the app's own); no event bus or webhook fan-out; no shared database or shared cookie; no automatic discovery of apps on the network (an address is typed in); no more than one hub; no OpenAPI duty (the capability files are short prose).
