# Decisions

A SHOULD rule of the base that this app does not follow is written here with its reason (CLAUDE.md, rule 1).

## DNS provider secret as a file on a shared volume (AUTH-06)

Caddy's DNS module reads the provider credentials itself, at every load, so that renewals work while the app is down. The credentials are therefore written unencrypted into a file on a volume shared with Caddy, mode 0440, group `caddyshare`, mounted read-only into Caddy and not elsewhere. In the database they stay encrypted (`SecretBox`). Accepted by the owner's orchestrator on 2026-11-24; a tmpfs variant is in IDEAS.md.

## A test framework in the solution (CODE-02)

CODE-02 names the packages that run in an app. The tests need a framework: `xunit.v3` is referenced by `tests/Caddy.Tests` only, its version stands in `Directory.Packages.props`, and nothing of it is in the app's image. Accepted by the orchestrator's order for milestone 1 (tests only for what is security-critical or pure logic).

## The gate: an own door, and a cookie that is Lax (SEC-07, AUTH-02)

- **`/api/gate/*` is an own door of the base (SEC-07)**, not a list of public paths. The check of the door is the **gate secret** (compared in constant time, after hashing both sides), so the session cookie never counts there and no `X-Base` or `Origin` is asked: the callers are the proxy, not a page. `check` is answered to the proxy; `accept` and `out` are reached by a browser through the proxy (routed on the protected host), which adds the secret. The secret is made at the first start, stored encrypted (`SecretBox`), and written to a file the proxy reads at every request (`{file./run/caddy-ui-secrets/GATE_SECRET}`): it is in no document, no revision and no answer.
- **The doors are closed from outside twice.** The proxy answers 404 for `/api/gate/*` on every host and removes `Remote-User`, `X-Gate-Secret`, `X-Gate-Host` and `X-Gate-Client` from every client request before any route; the secret is the second line, not the only one.
- **The gate cookie is `SameSite=Lax`**, not `Strict` as AUTH-02 asks for the session cookie. It is not the app's session cookie and authorises one host only (`__Host-` prefix: Secure, Path=/, no Domain). With `Strict` it would be withheld on exactly the first request of a visit that starts from a link on another site, and every such visit would loop through the sign-in. A person coming from another site may be asked to sign in at the app's address once more, because that session cookie (`Strict`) is not sent in a chain that started cross-site.
- **A ticket is bound to a nonce cookie** that the proxy sets on the protected host when it sends the browser to sign in. The nonce travels in the sign-in address and its hash is stored with the ticket; `accept` needs the cookie. So nobody can plant a ticket of their own in somebody else's browser.
- **In 1.0 "allowed" is an active administrator.** The groups tables exist and the route carries a group id, but there is no interface for groups.

## The guard module's own escalation stays (milestone 4)

The guard module is unchanged (CODE-07 spirit: the two Go modules are copied as they are). It blocks a client itself after 3, 6 and 10 limit violations (for the configured time, one hour, 24 hours); this is in memory, hard-coded, and cannot be switched off or released by the app. Consequence: the page's switch "Block automatically" governs the app's rule-based blocks, and the module's blocks are shown as "the limiter blocked N clients" with the sentence that they end by themselves. A client that the owner needs can always be put on the allow-list (never limited, never blocked). Changing the module would be a change in the base repository's sibling; not done without the orchestrator's word.

