# Plan: the tool door (TOOL-02 to TOOL-05)

Status: **plan; steps 1 to 5 are built (1.3.0 slices T1 to T4, decisions 348 to 351); its open questions decided by the JulOS chief on 2026-12-02** (see the end). The rules are agreed (decision 330, `docs/PROPOSAL-SYSTEM-RULES.md` section B). TOOL-01 (the marks) and SVC-02 (the danger) come first, in 1.2. This page says how the base builds the rest, and which questions are still open. The other half lives in JulOS's `docs/SYSTEM-PLAN.md` 5.3 and F1 to F4, and in the `ai` app (the MCP door that joins the tools of all apps).

## What it is

Every app of the family gets one more door: `POST /api/mcp/v1`. Through it a model calls the app's services that carry `[Tool]`, always as exactly one person, with that person's rights. A write runs only when that person approved these exact values, or freed that tool.

## How it works, in the order of a call

1. **The way in.** The caller presents a bearer token. The door never reads the session cookie: a web page can therefore never make a browser call it (SEC-07, the third way to be a person).
   - **An access token** of the app itself (F3): a person's token made or allowed by the administrator. It has a name, an end date, and read-only or read-and-write. It is shown once and stored only as its hash, like a session. This is for an app that runs without the hub (CODE-01).
   - **The hub's statement**, through the `ai` app: the app's connect key (CONTRACT-03) proves the `ai` app; a short statement signed by the hub names the person (its `sub`), the client, the tool and, for a write, the fingerprint of the approved values. The base checks it with the check it already has for the hub's sign-in tokens (signature, issuer, audience, lifetime of about a minute).
2. **The caller.** `Caller` gets `Via` (`Browser`, `Token`, `Hub`, `Rule`), `Client`, and `Approved` (F1). A second reader beside the session reader makes the caller from the token or the statement. A hub person maps to their one linked account; without an account the answer is "not found" (TOOL-02).
3. **The list** (`tools/list`). The door lists the services marked `[Tool]`, but never the never-list of TOOL-04, which stops the start anyway. It lists only the main tools by default; the `ai` app finds the others by search.
   - **Name:** `save_item`. The hub puts the app in front, and the whole name stays at 64 characters or less.
   - **Description:** an English text from `Texts/tools.en.txt`, written for a model (I18N-01 addition).
   - **Input schema:** read from the input record at start, the way the JSON door reads route values.
   - **Read or write, and the danger:** from the service (SVC-02).
4. **The call** (`tools/call`). The same path as a page:
   - input check, caller, permission, then the service;
   - a read on the request's connection, a write in its own transaction with the AUTH-12 check.
   - **Before a write, TOOL-03 decides:**
     - it runs when `Approved` and the value fingerprint match, or when the person freed this routine tool;
     - a routine tool that names its undo may run as "do it, tell, let them undo";
     - a dangerous tool cannot be freed;
     - a critical one never runs here;
     - a read-only token never writes.
5. **The history** (TOOL-05). One line per call: the person, `Via`, the client, the tool, the result code. Never a value or an answer.
6. **The limits.**
   - an answer size cap;
   - calls per minute per token or client;
   - wrong tokens per address (the `LoginLimiter` pattern, a right token never locked out);
   - a filter that removes anything shaped like a key or password from answers;
   - lists in pages (LIST-01).

## Pieces in the base, in order of work

1. **Built (T1).** `Via`, `Client`, `Approved` and `ReadOnly` on `Caller`; the second caller reader (`TokenCallerReader`, with the count of wrong tokens per address); the gate checks a token caller in its own table. No door yet; tests in `AccessTokenTests`.
2. **Built (T1).** Access tokens (F3): the table `access_tokens` (`008_access_tokens.sql`), the services `ListAccessTokens`, `CreateAccessToken` and `RevokeAccessToken` (`base.settings`; step-up spent; audit without the value), the page `/settings/access-tokens`, and the reader. An administrator makes a token for another person; anyone else only for themself.
3. **Built (T2).** The door `POST /api/mcp/v1` in every app: `initialize` (the versions `2025-06-18`, `2025-03-26`, `2024-11-05`), `notifications/initialized`, `ping`, `tools/list` and `tools/call` by hand as JulOS and the `ai` app wrote them, the schema from the input records, `Texts/tools.en.txt`, the answer filter and cap, the limits and the history line (TOOL-05; decision 349). Reads run; a write is refused `approval_needed` (`ToolDoor.WriteGate` is the seam for step 4); `ToolDoor.ReadCallerAsync` is the seam for step 5. Tests in `ToolDoorTests`. The `ai` app maps the same path itself and must move it.
4. **Built (T3).** TOOL-03: the gate (`ToolGate.Decide`, pure: reads, read-only token, critical, approved with a fingerprint, freed, do and tell, else `approval_needed` with the preview), the fingerprint (`ToolArgs.Fingerprint`, RFC 8785), freed tools per person in the app (`freed_tools`, `/settings/ai-tools`), the undo and preview names of F4 (checked at start), the page `/settings/ai-activity` with the Undo button, and the id in the history line (decision 350). The statement itself joined in step 5.
5. **Built (T4).** The hub's statement (decision 351): the connect key with the scope `tools` plus the header `X-Hub-Statement` (`typ` `tool+jwt`, ES256, the hub's keys with `kid` rotation; `iss`, `aud`, `exp`/`iat`, `azp` compared with the `client_id` the connected app gave at connect, the tool and the fingerprint of the arguments, the `jti` once, the person by `sub`, then the mode at the gate); `HubCallerReader` and the write check for `Via.Hub`; the history line with `cli` and `mode`; connect carries `client_id` (migration 010). The signer is JulOS's. Tests in `ToolStatementTests`.
6. **Built (T5).** The security review by a separate reviewer is done (no high finding, three medium and seven low; checked against JulOS's `SYSTEM-PLAN.md` appendix E) and its ten findings are fixed (decision 352, `CHANGELOG.md` slice T5): the arguments are one thing (no name twice, no unknown name, no number a double does not hold; the history id from the bound input), the audience of a statement is the address the grant named (migration `011`), the history is kept per person in two kinds, a write's line is written in its own transaction (`WriteHooks`), a preview is held to the never-list, a used statement is stored by a write in its own transaction (migration `012`), a person sees and takes back their own tokens, the secret filter catches more shapes, and the freed row is read again inside the write. Not built, as the review listed them as information: the hub issuer is not bound to `hub_sub`, `Op.Execute` tools have no check inside the call, the history is keyed by name, the sample undo flips, wrong tokens from a locked address are still looked up.

**Done when:** Claude Code, connected to the `ai` app's MCP door, lists todo's tools, reads today's tasks, asks to add one, the person taps *Allow* on the phone, and the task is there. A test proves that person B never gets a private item of person A through this door.

## Decided by the JulOS chief as lead (2026-12-02; JulOS system plan 7.8 point 3)

1. **JulOS signs** a tool call's statement with the sign-in centre's keys. It is the one trust anchor: the `ai` app asks JulOS to sign over a system door, and apps never trust a second signer.
2. **The `ai` app presents a connect key** that each app granted it with the scope `tools`. That connection is visible and revocable on each app's connected-apps page. The hub key is never used for this.
3. **The MCP version** is looked up live at build time (C-17). The door keeps answering the versions JulOS and the `ai` app already speak.
4. **Freed tools live in the app, per person,** because the app enforces them. The `ai` app only shows them and links to them.

Building starts after the 1.2 slices A (marks, danger) and B (door shape, streaming), and ends with a security review.
