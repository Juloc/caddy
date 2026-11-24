# Decisions

A SHOULD rule of the base that this app does not follow is written here with its reason (CLAUDE.md, rule 1).

## DNS provider secret as a file on a shared volume (AUTH-06)

Caddy's DNS module reads the provider credentials itself, at every load, so that renewals work while the app is down. The credentials are therefore written unencrypted into a file on a volume shared with Caddy, mode 0440, group `caddyshare`, mounted read-only into Caddy and not elsewhere. In the database they stay encrypted (`SecretBox`). Accepted by the owner's orchestrator on 2026-11-24; a tmpfs variant is in IDEAS.md.

## A test framework in the solution (CODE-02)

CODE-02 names the packages that run in an app. The tests need a framework: `xunit.v3` is referenced by `tests/Caddy.Tests` only, its version stands in `Directory.Packages.props`, and nothing of it is in the app's image. Accepted by the orchestrator's order for milestone 1 (tests only for what is security-critical or pure logic).
