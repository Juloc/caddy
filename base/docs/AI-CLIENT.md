# Plan: the shared AI client and key store (hub track H2, contract stage 2)

Status: built in 0.5.0 (not released yet): the key store, `HubAi`, the settings, the cards and rule AI-01. notify (H5) and pairing wait for JulOS. Model: the AI client the calendar app built for itself. Questions to the JulOS chief are at the end.

## Goal

An app uses AI through the hub with one line, and without a hub it says "not available":

```csharp
var answer = await ai.AskAsync(ctx.Person(), "tasks.sort", system, text);   // Result<string>: the text, or a fixed error code
```

Nothing else in the app knows about keys, addresses, limits or the hub. CODE-01 holds: an app without a hub works, and every AI feature answers `ai_off` (as built: no hub or the person's switch off is `ai_off`; `ai_unavailable` is a hub that is set up but away).

## What the base brings

1. **The key store** (contract stage 2, "the encrypted key store"). The hub address and the **app key** are kept in the app's own database, encrypted with the `SecretBox` of the base. A key is never shown again, never logged, never in an environment variable. A settings card *Connections* (admin only, `ui/hub.js`) holds the hub address and the app key, pasted by hand (the manual way of stage 2). The same store later takes the keys of the adoption by pairing code, and the hub key (hub to app).
2. **The client** `HubAi` in `Base.Web` (`AddBase` registers it). Its call order, taken from calendar:
   1. Is the AI switched on for this person, and is a hub set up? If not, `ai_off`.
   2. Count the call **before** it is made, against the person's daily limit and a daily cap for everybody, in one locked statement. If a limit is reached, `ai_limit`, and nothing goes to the hub.
   3. `POST {hub}/api/ai/v1/chat` with `Authorization: Bearer <app key>`, a timeout (60 s), and the answer read with a size cap (200 KB).
   4. Map the hub's codes to ours: `ai_used_up` (the budget is used up, with `resetsAt`), `ai_unavailable` (hub away, 5xx, provider off), `ai_failed` (no usable answer).
   It logs only the purpose and the code, never a text or a key.
3. **Limits as settings** (OPS-03):
   - `ai.enabled`, per person: on or off.
   - `ai.daily_calls`, per person, 1–100, default 20.
   - `ai.daily_calls_cap`, for the installation, default 60.
   The table is a migration of the base, built as `ai_calls` (calendar already has an `ai_usage`, decision 107). Days are counted in the person's time zone, so a person who has none set is counted in UTC (as built: UTC unless the app registers a `PersonZone`, decision 111).
4. **Texts**: `err.ai_off`, `err.ai_unavailable`, `err.ai_limit`, `err.ai_used_up` and `err.ai_failed` in German and English.
5. **What stays in the app**: its prompts, the context it builds, and parsing the answer. The rules for that are a separate topic for later (the owner: allow-lists only, the boundary in the code).

## After it: notify with an outbox (H5)

Same key store and client. `await notify.SendAsync(person, title, text, link)` posts to `POST /api/apps/notify`. When the hub is away, it waits in an outbox (100 messages, 24 hours, as the contract says). It needs the scope `notify` on the app key.

## Order

1. Agree the questions below with the JulOS chief.
2. Build in base as 0.5.0 (minor: a new part, nothing breaks), with tests against a test hub like `TestHub`.
3. calendar switches from its own client to the base's at its next sync, the first app to do so. Then todo, finance and school-notes.

## Answers of the JulOS chief (2026-11-29)

1. **The shape is right.**
   - Request: `POST {hub}/api/ai/v1/chat`, Bearer app key, `{ model ("provider/model" or "default"), messages, effort? (minimal…xhigh), maxTokens? (1–16384, default 1024), stream? }`.
   - Answer: `{ id, model, text, usage, budget, warning? }`.
   - Errors: `{ error: { code, message, scope?, resetsAt? } }`. Map on `code` only.
   - The hub also has `GET /models` (the models this app may use, each with its efforts and the default) and `GET /usage`.
     Its exact answer, confirmed by JulOS (built in 0.5.1): `{"models":[{"id":"provider/model","provider":"…","name":"…","efforts":["low",…],"default":false}],"default":"<id>"|null,"unavailable":["<provider id>"]}`.
     `efforts` may be empty, the top-level `default` may be null, the providers in `unavailable` are shown as "not available" on the card *Connections* (never as an error), and a 503 `ai_disabled` is `ai_unavailable`.
2. **The app key is an AI-only key today.** It comes from Settings, AI, Apps, and opens only `/api/ai/v1`. There are no notify or bindings scopes yet. The base builds on it as an AI key.
3. **No `X-Hub-Token`.** The AI key must never be able to act as a person. The hub counts per app, day, month and model, so the app counts per person itself, as planned above.
4. **The hub has no named levels.** An admin "level" in the base maps to a model id from `GET /models` plus an effort.
5. **notify and pairing do not exist yet** and have no date. The base does not build those halves until JulOS schedules them. H5 waits.

So H2 can be built now, with the AI-only key; H5 cannot.

## Decisions of the owner (2026-11-30)

1. **The store is named neutrally.** The app key will later carry several scopes (AI, notify, bindings), so it is the "hub app key" (`hub.api_url`, `hub.app_key`), not an AI key.
2. **The hub may count per person through `X-AI-Person`.** A stable id per person, never the user id, a name or a token: derived from the JulOS subject for a person of JulOS (the same in every app, not stored, decision 393), else random and stored per app. Behind a switch that is on by default (`ai.person_header`, since 2.0.0-dev.11: the AI gateway counts and limits per person across the apps).
3. **JulOS accepted both** (its `docs/AI-GATEWAY.md`, "Owner decisions (2026-11-30)"): `400 bad_person` for a pseudonym of the wrong shape (22 to 64 of `A-Z a-z 0-9 _ -`), `403 scope_missing` for a key without the scope `ai`, `budget_exceeded` with the scopes `person_day` and `person_month`. The base maps them (decision 110) and keeps `ai.person_header` off until JulOS says it is released.
4. **Linking is to be easy later:** type the hub's address, sign in there as its administrator, and the key arrives without pasting. JulOS designs its half; the base keeps the manual paste and has the address and the key as two steps in the store and on the card (decision 114). The button is not built yet.
5. **Public and inner address** (agreed with JulOS, below): the store and the card keep the hub's public address and an optional inner address; the server's calls go to the inner one when it is set, the browser and every origin check use the public one (decision 116). Built in 0.5.0.

## Later: the easy link (the owner's wish, 2026-11-30; JulOS milestone 2, part e)

The admin types only the hub address in the app, signs in at the hub with a fresh second factor, and ticks the scopes. The app then gets its key and, if it wants, its sign-in client, without pasting anything.

1. The browser goes to `{hub}/apps/link?name=…&return=…&state=…&code_challenge=…[&oidc_redirect=…&oidc_logout=…]`. The addresses share one origin and are https only.
2. The hub sends the browser back to `return?code=…&state=…`. The code lives 60 s, works once, and is bound to the challenge and to `return`.
3. The app's server calls `POST {hub}/api/apps/link/token {code, code_verifier, return}` and gets `{appId, scopes, ai:{base,key}|null, oidc:{issuer,clientId,clientSecret}|null}` once.

JulOS's answers (2026-11-30):
- Two logout addresses: `oidc_post_logout` (the browser's way back) and `oidc_backchannel_logout` (the hub POSTs the logout token), on the same origin as `return`. A local-network back-channel needs the admin's tick "App on the local network".
- `oidc_roles=member,admin` proposes the app's roles; the admin confirms them.
- The inner address is the app's own optional field: server calls (token, AI, notify) use it, while the browser and every origin check use public addresses. The token answer has no `api`, so the app puts the inner origin in place of `ai.base`.
- `DELETE {hub}/api/apps/me` with the key stays. It revokes the key and the sign-in client, and the app's sessions get a logout token.

The app half is built in base after 0.5.0, once JulOS says it is released. Asked of JulOS earlier: two separate logout addresses (back-channel and post-logout), an inner hub address for server calls, and keeping `DELETE /api/apps/me` for unlinking. Manual paste stays as the fallback.

## The AI at its own address (1.0.3)

The AI moves out of the hub into the system app `ai`, with the same contract (`/api/ai/v1` models, chat and usage, the same codes, `X-AI-Person`, the scopes). The client is unchanged; only where it points. Settings `ai.api_url`, `ai.inner_url` (optional) and `ai.app_key` (sealed, own owner id) are read first. While `ai.api_url` is set the AI goes only there with only that key; no own key is `ai_off`, and the hub's key is never borrowed or sent there. Without `ai.api_url` the hub's `hub.*` connection is used as in 1.0.2. The guards are the hub's (`HubUrl`, `HubDirectory`). `SaveAiConnection(url, innerUrl, key)` is the one service that saves it; the connect answer of JulOS will carry `ai: {base, key}` and a later step calls that service (not built).
