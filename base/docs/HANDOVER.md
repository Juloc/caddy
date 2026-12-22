# Handover of the base chief (2026-12-05, the owner switches between the Windows PC and the Debian machine)

The exact state when work stopped. Everything is pushed; nothing waits only on one machine. Delete this file once the next chat has taken it over.

## The way of working (the owner, 2026-12-04, through the JulOS chief)

Full speed on `dev` with every feature, no mockup rounds, no small releases. UI is built from the kit and the family's style; the owner looks at it live and asks for changes then. ONE release at the end, 2.0.0, with his yes. Apps build on base `dev` locally. Before each new slice look at the weekly use; at 95 % or more start nothing new.

## What is in `dev` (2.0.0-dev.1, pushed)

- Everything up to 1.4.0, then: outside accounts (367), the connect key fix (369), the owner's kit points (368), the install link (370), the kit bugs (371).
- AI changes (TOOL-06, decisions 375-379): before and after of every tool write in the write's transaction, an archive instead of a delete (restore, 90 days), `/settings/ai-activity` with Undo and Restore, a batched notice behind `IAiChangeNotifier`; the review's fixes (379).
- Connect hooks (380): `ConnectOptions.ExtraForAsync` and `ConnectOptions.OnChanged(tx, app, scopesBefore, scopesAfter, ct)` inside the transaction of a revoke, an unlink, a replayed code and an exchange that changes the scopes, after one lock per origin. The AI app can drop its stopgap trigger.
- `/settings/outside` (381): the administrator enters an outside provider's client; the id is shown, the secret is write-only, saving needs a step-up, an empty secret keeps the stored one. Not looked at by eye (the start app names no provider).
- The Windows fixes (see below).

## Unfinished slices

| Branch | State |
|---|---|
| `settings-part` (pushed) | dev merged in; the settings swap is for the wide screen only, the phone keeps its old menu (373, SHELL-04); the unit tests of the slice (SettingsFormTests, ShellTests, PeoplePageTests, SplitViewTests, CatalogueTests, RulebookTests, RuleFileTests) were green in the builder's last run. NOT done: the full `tools/check.sh` and the look at 375 and 1440 px, light and dark. Next: that check, the look, then a merge into `dev`. Not in it: `SplitView` on the People pages. |
| `ai-changes`, `dev-next`, `kit-bugs`, `kit-owner-points`, `install-link` (on GitHub) | merged into `dev`; may be deleted on GitHub (the owner's yes asked) |
| `desktop-0.6-wip` (on GitHub) | old 0.6 desktop work, to be fitted onto a later version (decision D8); never merge as is |

## Next, in order

1. `settings-part`: the full check, the look, the merge.
1a. AI changes, Calendar's two gaps: (a) a service that runs as Execute (Calendar's `PlanNow`, `UndoRun`) leaves no AI-change record: give Execute tools a way to record their before and after; (b) the undo of a tool write knows only an id, so only a create or a delete can be undone: keep the before state of an update and restore it.
2. Caddy's points: the bulk-action pill (desktop at the table's foot, phone inside the navigation pill, replacing "Auswählen"), the external link (URL and IP underlined, the new-tab icon inside the link); Caddy's `DomainStrips` (a strip with its head and three linked label-value parts, one card on the phone).
3. Calendar: the date and time field in the page's language, DayRail short blocks keep their title, WeekGrid's all-day row and titles under 600 px, `Card.Id`, a small `LinkButton`.
4. Files (School Notes and Pages, both have stopgaps): a page or service that answers a file (attachment or inline, after the page's guard and permission, nosniff, `Cache-Control: private, no-store`, CSP `default-src 'none'`, `frame-ancestors 'none'`), the file store (upload, quota), sharing a row, a public door.
5. School Notes: a `BeforeDeletePerson` veto inside the delete's transaction that revokes device tokens (their stopgap is a database trigger); the hand-back to an app scheme after sign-in with an allow-list in `BaseAppOptions` (exact scheme and host; high effort); `HubAi.AskAsync` with model, effort and timeout per call (capped).
6. Pages: `PostButton` with a `target`; `RowAction` with a path in the query; `PageResult.RedirectOut` for a local preview host with a port.
7. Outside accounts: Todo's "remove client" service; a client change revokes the old grants.
8. AI without JulOS: the asking half takes the `ai: {base, key}` extra from any granter that granted `ai`; the connections page offers "connect to an AI app"; JulOS stays the default; one AI link at a time.
9. K3: the eight JulOS shell parts (icon grid with page dots, dock row, search pill, swipe-up drawer with A-Z, full-bleed view, floating toolbar pill, star rating, a stronger "not checked" mark).
10. Notify: HubNotify (connect `want=notify`, `POST /api/apps/notify` at the hub, at most 50 a call), web push (a port of JulOS's `WebPush.cs`, .NET primitives only), the person's choice per app, an outbox, workers.
11. The low points of the AI changes review: the archive cap without a lock, a notice sent before it is marked, unnoticed changes purged after 7 days; an administrator's restore of another person's rows.
12. Security items: `hub_sub` bound to the hub's issuer, history by user id, the AUTH-12 check for Execute tools; the pool size; an end-to-end try of the install link against a real JulOS (the JulOS chief plans it).

## Open questions for the owner

- Delete the merged branches on GitHub (`ai-changes`, `dev-next`, `kit-bugs`, `kit-owner-points`, `install-link`)? Recommended: yes.
- The order of the profile menu (settings-part leaves it as it is).
- B1-B7 were answered as recommended (through the JulOS chief); their decision lines are not written yet: the JulOS chief names them.
- Still from the big question round: pictures (recommended: no package), passkeys (in base since 2.0.0-dev.6, decision 388: the owner's choice of 7 December 2026 replaced "none in base"), mail (none), backup (by JulOS), browsers (Chromium plus a look on his iPhone), device pairing (not for 1.0), a shared PostgreSQL (allow both shapes).

## Windows notes

- Heavy jobs only through `agent-rules/tools/heavy.sh <command>` (at most two at once, waits while the CPU is above 70 %); run it from Git Bash. A stopped background shell does not stop its Git Bash children: find them by working folder (`/proc/<pid>/cwd`, `winpid`) and stop only one's own.
- Git checks out with LF now (`.gitattributes`); an older checkout is switched once with `git rm --cached -r -q . && git reset -q --hard` (clean tree only).
- The rule `data/` in `.gitignore` also matched the code folder `Data/` (Windows ignores case); `!**/Data/` lets it in again and `secret.key` and `install.json` are named. An app started in its project folder on Windows writes its data into `Data/`: set `BASE_DATA`.
- ICU is on for a Windows build (the IANA time zones); the container stays invariant.
- The walkthrough uses the installed Chrome (else Edge) and its own Git Bash (`WALK_BASH`), never WSL's `bash`.
- Go is installed at `%LOCALAPPDATA%\Programs\go` (base does not need it).
- `dotnet test` prints German on this PC unless `DOTNET_CLI_UI_LANGUAGE=en` is set (`tools/check.sh` sets it).

## Rules that stay

Builders on Sonnet (high effort for sign-in, keys and databases), Opus plans and reviews; one full check per slice; nothing private in the repository; commits as the GitHub noreply address; never force; at most two heavy jobs on the machine.
