# Build plan: the redesign (from docs/REDESIGN.md, 2026-11-26)

One plan for everything the owner decided page by page in `docs/REDESIGN.md`. That file is the specification; this file is the order of work, who does what, and when a step counts as done. Nothing here starts without the go-ahead of the owner (and of the orchestrator, see "Open before starting").

## Open before starting

1. **Order against milestone 6.** The orchestrator's current order for this app is milestone 6 (the switch): `docs/SWITCH.md` and one run of the way back on the test stack are still open. The redesign is the owner's own wish. Proposal: finish milestone 6 step 2 first (it is small and needs no interface), then this plan. The orchestrator and the owner decide.
2. **The base is another repository** (`../base`). Phases 1 and 2 happen there, by the session that owns the base, and come here only through `scripts/sync-base.sh` (CODE-07). This app never edits `base/`.
3. **CODE-02** must allow DuckDB's .NET package before phase 5 can start; until then statistics stay in PostgreSQL.

## Phase 1: the base, the design (base repository)

The look every app shares. One base version at the end; each item gets its catalogue entry (KIT-02) and a screenshot at 375 px and wide, light and dark.

1. **Colour per app:** an app names its accent as a colour (for caddy cyan `#00e5ff`); the base derives fill, text on it, dark ink for lines and icons, soft surfaces, keeping the contrast rules (COLOR-01 changes from "one hue" to "one colour"). Raspberry for faults, soft amber for warnings, the soft style "Sanft" for selection, main and row buttons.
2. **Buttons:** bold text; one row-button style (tonal, strong, quiet); no shape change or flash on press.
3. **Own controls:** input (rounded, soft shadow, faint edge, cyan focus ring, explanations as placeholder), own dropdown with a styled list and an optional search field, toggle, segmented choice, choice tiles, check box.
4. **Dialog:** big and centred on wide screens (two columns), a sheet from below on the phone, solid, closes when the page changes (fixes today's bug).
5. **Navigation:** the white floating menu pill (on the phone swipeable, all pages; on wide screens the side menu stays); the white bottom action bar in the middle; the dark selection bar.
6. **Tables:** hair lines; one action column; fold-open rows; a tree with folding groups and indented levels; turning into two-line lists on the phone.
7. **Pieces of pages:** tabs (white bar), filter row that swipes on the phone, number box with tonal icon and change, the stacked area chart with legend and tap/hover box, the live feed, the timeline, the ring with days, the folding card head.
8. **Sign-in and gate pages** as one card for all apps (an app sets name, line, colour).
9. **No selectable chrome** (menu, tabs, buttons, chips, row heads), content stays selectable.
10. **A PWA base:** installable, icon and splash per app, theme colour per app, an offline shell, updates without stale files.
11. **Memory defaults** for .NET (workstation GC, conserve memory, a heap limit) once phase 6 shows they hold.

*Done when:* the catalogue shows every item, the base's own tests pass, one base version is tagged, and a second app could use the items without code of its own.

## Phase 2: the base, the rule (base repository)

- CODE-02: allow `DuckDB.NET.Data` (with its native library) for logs and statistics, with the reason; `RuleFileTests` updated.

## Phase 3: caddy takes the base

- `scripts/sync-base.sh` to the new version; `CLAUDE.md` names it; the accent becomes the cyan colour in `Program.cs` (`BaseAppOptions`) and `app.css`.
- The app's own CSS shrinks to what only caddy has (the stats pill, KPI and chart classes of the first redesign go).
- *Done when:* `scripts/check-app.sh` shows no drift, tests pass, every page still opens (old layouts on new components are fine for this step).

## Phase 4: the pages (this repository)

Built page by page against `docs/REDESIGN.md`, each page one commit, checked at 375 px and wide, light and dark (TEST-02), with the screenshots in `docs/screenshots/`:

1. **Menu and shell:** the new menu entry "Anbieter"; Einstellungen in the menu on the phone; the certificate banner leaves the top of the pages.
2. **Übersicht:** head of fixed height with its four states, the four tiles, "Zuletzt geändert", live.
3. **Routen:** the tree per domain with folding and domain switch, markers as symbols, selection bar, the route dialog (host modes, path empty, type tiles, Sofort anwenden), Anwenden as a dialog, Verlauf as a timeline.
4. **Domains:** cards with head and three short parts, folding open to full DNS, certificates and DDNS; record dialogs with "Was passiert"; delete with check box and undo in the row; unclear records with "Klären"; the DNS history; the DDNS dialog.
5. **Anbieter:** the table with folding rows, Testen, the last provider calls.
6. **Schutz:** numbers, the explained chart, the five tabs, rules as sentences with numbers changed in place.
7. **Statistik:** filters on top with the host search, numbers, the stacked area chart, list tabs, live beside (a tab on the phone), host click filters.
8. **Einstellungen:** one list, simple settings changed in the row, bigger parts folding open, Import moved here.
9. **Anmelden / Gate:** the base's card with caddy's name and the gate texts.

*Done when:* every function of `REDESIGN.md` and of "Handy: every function" works on both widths, the app's tests and the four smoke scripts pass on fresh stacks, and the owner has looked at each page.

## Phase 5: the server (this repository)

Small changes the pages need; each with tests (TEST-01) and, where the schema changes, a numbered migration (DATA-02):

1. **Rules choose their action:** per rule "vorschlagen" or "sperren" with a duration (replaces the one switch and one duration); migration of today's setting into every rule.
2. **Provider call log:** the last calls per DNS account (time, what, result in words), bounded (e.g. 200 per account), no secret in it.
3. **(done 2026-11-27)** **Live streams with changes only** for Übersicht, Schutz and Statistik: one stream per open, visible page, fed from memory, closed when hidden; the existing limits (streams, lines per second, lifetime) apply.
4. **(done 2026-11-27; the guard's events stay in PostgreSQL, see DECISIONS.md)** **Logs and statistics into DuckDB** (after phase 2): the reader writes single requests, sums and guard events into one DuckDB file with its checkpoint in the same transaction; retention and ceiling as today; the statistics queries move; PostgreSQL keeps everything else. A one-time move of the existing statistics, then the old tables go (a migration).
5. **Frugal memory settings** in the Dockerfile.

*Done when:* tests pass, migrations run on a copy of the test database, and phase 6 passes.

## Phase 6: measurement (this repository)

- `dev/measure.sh` (replacing `dev/measure-stats.sh`): idle app CPU and memory, PostgreSQL memory, an open live page, 100 requests per second, a backlog of one million lines, storage per million requests; it prints passed or not against: **idle app below 0.1 % of a core and below 80 MB, PostgreSQL below 100 MB, an open live page below 2 %**.
- The numbers go into `docs/STATE.md`, honest about what was not met.

## Who builds

- Phases 1 and 2: the session of the base repository (asked by the orchestrator).
- Phases 3 to 6: an agent at medium effort (Sonnet 5.5), one phase or one page at a time, each ending in a commit and a short report; this session reviews each step against `REDESIGN.md` before the next starts.
- The owner looks at every page before it counts as done; only he says yes to the look.

## Not part of this plan

- Milestone 7 (routes asked for by apps).
- The switch itself (milestone 6) beyond the open step named above.
- Anything in `docs/IDEAS.md` not taken up in `REDESIGN.md`.
