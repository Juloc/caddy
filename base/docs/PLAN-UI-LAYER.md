# Plan: the UI layer, cheap for AI chats and one place for the look

Status: since 21 Dec (decision 862) `kit.css` is made at the start, the layers exist and the phone's bars are the first parts moved with their own files; steps 1 and 2 are built (2.0.1-dev.62 and dev.63). The quality plan of 16 December moved the guard (section 3) ahead and the rest of the rebuild to its day 4, protected by the night check. Each step is its own branch and review; base gets at most one version a day, from a green night. Since decision 812 the page patterns (step 6) come first, built by the app chats in base, and an app moves as soon as its pattern is in base dev.

## Goal

- An AI chat builds a page by giving **data and fields**, not layout. It finds every part in one short index.
- A designer changes the look in **one place**: `tokens.css` for values, one CSS file per part for its shape. Every app follows at its next sync.
- No app keeps its own copy of a part or its own CSS for one (CODE-07). A part that is missing is built in base.

## Where we stand

- `Kit/kit.css` is one file of 4934 lines with about 420 comment blocks. Parts are written first, then later layers (the airy look, dark, single decisions) override them. `.row` is defined 31 times at top level, so the last rule wins and nobody sees all of it.
- The C# and JS of newer parts already live in `Components/<Name>/` (decision 202). Their CSS was folded into `kit.css` (decision 355) so a project copies `tokens.css` and `kit.css` and works without the server. That promise stays.
- Assets are embedded and served under the build id (`/a/<id>/...`). A page links `tokens.css`, `kit.css`, the part scripts it uses, then `app.css` and `p/<Page>.css` of the app if they exist.
- `El(Tag.X).Class("...")` accepts any string. Apps use it a lot: finance 50 files, julos 24, the largest app about 190 files and 76 CSS files; about 35 apps ship some CSS.
- Copies of base parts in apps: finance `GroupCard` (base `FoldCard`), its own `JobPanel` and `MarkChoice`, `SetupBox` (base `StepCard`, `StepHeader`, `StepEnd`); julos its own setup foot row (`start-end`) and diagnose head (`diag-title`).
- The catalogue `/base/catalog` exists (KIT-02): entries with an id, a note and the C# code; `Kit/demo.html` is its static copy, held equal by `KitDemoTests`. `docs/KIT-PARTS.md` lists parts by hand. Tokens have group comments but no reference page.
- `Badge` and `Notice` take a free string as kind; `Button` has `ButtonKind`. Page patterns exist only as mockups (`docs/patterns/p1-list` to `p6-where`) and as `SettingsGroup`, `StepCard`.

## 1. Page patterns

A pattern is a base page class that owns the layout. The app passes a typed spec. Fixed structure per thing. Editing is a dialog by default; a page is only for complex work that stays open long or where much is done (the owner's decision).

| Pattern | The app gives | Base fixes |
|---|---|---|
| `ListPage<T>` | items, a row spec (name, key fact, state, lead), search and filters, the new-item address | title bar with ONE main action (UI-30), toolbar (UI-20), rows with two lines on a phone (UI-23), empty state, paging |
| `ItemPage<T>` | facts (label, value), sections, actions | facts on top, actions in one row (UI-22), delete through a confirm dialog, edit of one field in a dialog |
| `FormDialog<T>` / `FormPage<T>` | fields with their keys and rules, the size (small or large) | one column, one save (UI-26), problems at the field; the dialog is the default for every edit, in a small or a large size (a large one holds, for example, a whole stack definition); on a phone every edit dialog is full screen, like a window; `FormPage` only for complex, long work |
| `SettingsSection` | areas, each with fields | sidebar of areas on a wide screen (UI-12), list then section on a phone, one column of at most 720 px (UI-27), one save per area; the same inside a desk window: the areas beside the section in a wide window, list then section with a way back in a narrow one; on a phone inside the app's top-bar frame list, section, back, with no button that leads out of the app (the JulOS settings app is built on it) |
| `SetupStep` | step number, title, fields | `StepCard`, `StepHeader` ("Step n of m"), `StepEnd` in one (decisions 802, 803) |

- Built from the parts that exist (ListRow, Toolbar, EmptyState, ActionBar, DialogCard, Confirm, SettingsGroup, StepCard). The mockups in `docs/patterns/` are the target look; nothing new is invented.
- When a pattern does not fit, the app chat adds an option or a variant to the pattern **in base** (C-14). It never builds the layout in the app.

## 2. One folder per part, with its own CSS

- Each part gets `Components/<Name>/<Name>.cs`, `<Name>.css` and, when needed, `<Name>.js`. Shared base rules (reset, type, layout helpers, shell) go to `Kit/src/` files of their own.
- **Parts get their own file (decision 862, built 21 Dec).** `kit.css` is no longer written or checked in: the server puts it together at its start from the ordered list `Styles/kit.parts` (`KitCss`) and the whole of it is `@layer legacy { }`. A part that is moved out gets `Components/<Name>/<Name>.css`, is taken off the list, and is served as `c/<Name>.css` in `@layer parts` (the server wraps it), under `/a/<hash of its own bytes>/`; a page links it only when a component of the page says `h.Use("c/<Name>.css")`, a part that arrives later names it in the header `X-Base-Styles` and its script waits for it (`styled()`). The write switches, the "is up to date" tests, `demo.html` and the scripts that used them are gone. The first parts moved: the phone's two bars (`Dock.css`, `TopBar.css`), with no rule left in `legacy*.css` (`CssPartsTests`).
- The layers are declared once, first, in `tokens.css`: `@layer legacy, parts, app;`. A moved part wins over `legacy` without a fight of specificity or order. The app's own CSS (`app.css`, `p/<Page>.css`, the accent) stays unlayered, because an unlayered rule beats every layer and that is what apps rely on today (their later rule wins); `app` is declared for an app that wants to name it. While rules sit in `legacy` the cascade inside it is unchanged (the same order).
- **No visible change during the move.** Step 1 builds a style-diff check: render the catalogue and the demo at 375 px and 1280 px, light and dark, write the computed style of every element, and compare before and after. The cases include the real desktop (`/base/catalog/desk`): two overlapping windows, the dock and the open start menu or launcher, wide and phone, light and dark. A move is merged only with zero difference. A wanted look change is a separate step shown to the owner first.
- **Behaviours the style diff cannot see** get their own walkthrough checks: a window dragged over another window's embedded app keeps moving (the frame does not swallow the pointer), a click into a window focuses it, keyboard focus stays in the active window, and closing a window gives focus back. No new look and no change of keyboard shortcuts in this plan: both are decided later with the owner.
- One part per branch, starting with the simple ones (Badge, Button, Notice, Card, ListRow and its 31 `.row` rules), then the rest. Rules with mixed selectors are split to their parts.
- Part CSS uses tokens and the spacing steps only (UI-04); a test refuses raw colours in a part file. `tokens.css` stays the one file for values.

## 3. The guard

- `Base.Ui` ships `UiGuard`, a plain test helper (no Roslyn analyzer: that would be a new package). Every app's test project calls it once; base's lift and `check-gh.sh` run it too.
- It fails when an app:
  - calls `.Class("...")` on `El` with a class base does not offer for layout (a short fixed list: `stack`, `cluster`, `grid`, ...);
  - ships CSS other than an `app.css` that only sets its tokens on `:root` (accent colour and logo; the owner's decision). Every layout is an option or a part in base, so the page CSS files `p/<Page>.css` of apps go too;
  - defines a class whose name or job matches a base part (a list in base: `GroupCard`, `JobPanel`, `MarkChoice`, ...).
- During the move each app has `ui-allow.txt`: one line per hit with file and reason, written once from today's state. The guard fails on a new hit and on a line that no longer matches, so the list only shrinks. It starts in report mode for one dev tag, then blocks new hits.
- The rule, in RULES.md as a MUST with its test: an app never styles a part itself; a missing part or variant is built in base on its own branch and merged the same day (CODE-07).
- End state: `El.Class(string)` is not public for apps; layout is `El.Layout(Layout.Stack)` from an enum, so the compiler is the guard.

## 4. Simpler APIs

- What matters is a required parameter; the rest has good defaults. Long initializers (`{ Open = true, SubKey = null, Lead = null }`) go.
- Named variants instead of free strings: `Badge.Ok("key")`, `Badge.Wait(...)`, `Badge.Danger(...)`; `Button.Primary("key", Ic.Plus)`, `Button.Quiet(...)`, `Button.Danger(...)`; `Notice.Warn(...)`, `Notice.Info(...)`. The kind becomes an enum inside.
- Old constructors stay one round with `[Obsolete]` and a hint to the new call, then go. Each change bumps `VERSION` and has its `CHANGELOG.md` entry with what breaks.

## 5. The catalogue, generated from code

- Each part folder has `<Name>.examples.cs`: examples with a **stable id** (`badge.ok`, `list-row.with-tag-and-button`), a one-line purpose, realistic seeded data from one fixed sample set in base (names, amounts, dates), and the C# call shown as code.
- The catalogue page, `demo.html` and the index are made from these examples. Ids never change or get reused; a test fails on a duplicate id or a removed id without a CHANGELOG line.
- **Isolated preview** per example: `/base/catalog/<id>` renders only that part on a blank page with the kit, no database, with `?w=375|wide` and `?scheme=light|dark`; the catalogue shows the four side by side. The same pages are written as static files under `Kit/parts/` so a designer opens them without a server.
- **Index for AI**: `docs/PARTS-INDEX.md`, generated, one line per part: id, C# call, one sentence, CSS file. It replaces the hand-made `docs/KIT-PARTS.md`; `tools/check.sh` fails when it is stale (like `RULES-INDEX.md`).
- **Tokens**: a token page in the catalogue and `docs/TOKENS.md`, generated from the group comments of `tokens.css`: name, value light and dark, where it is used.
- **Styles**: each catalogue entry links its part's CSS file, so the style of a part is found by its name.
- Patterns from step 1 get catalogue entries of their own, with the same previews.

## The comparison tool and the design decisions

- **One way for the look.** The base chat leads the design work. The ui-designer becomes the comparison tool only (side by side, data cases, error cases, variants): it reads `tokens.css`, `kit.css` and the catalogue from base and keeps no copy of them; it is not a second catalogue. The style diff and the catalogue previews of this plan are what it compares.
- **Design decisions waiting for pictures** (kept apart from the zero-difference move): the apps' designed icons on the desk, the dock, the start menu and the search (a change of KIT-04); the variant "more colour" (a tinted app tile, a soft selection, a coloured glow at the top of a page and in the start menu); on a phone the profile icon and "⋮" side by side at the top right, the activity ring on the profile icon. First pictures at 375 px and wide, light and dark, of a few real pages (the JulOS desk, the Finance start page, the Docker stacks); the build only after the owner's yes on them.
- **Parts to build** (each a visible change, on the owner's list before it is built): a right-click menu with all actions of a row; sort arrows with direction and sorting by several columns; a choice of page size; a code editor; an `.env` editor; a log viewer; the full-screen dialog on a phone; the profile icon instead of "⋮" on a phone. A chip whose text wraps on a phone instead of running out of it (a layout bug, not a new look).

## 6. Order of steps

Each step is small, keeps every app working and gets its own dev tag. Builders on Sonnet, one part per branch, at most three at once.

1. **Style-diff check** (the safety net, with the desktop case), the drag and focus checks of the desk, and the `kit.css` generator with the whole of today's file as one part: zero change.
2. **Index and tokens doc**: `PARTS-INDEX.md` and `TOKENS.md` generated from what exists. AI chats gain at once.
3. **Stable ids and isolated previews** in the catalogue (the examples move into their part folders with each part in step 4).
4. **Move the parts out of `kit.css`**, one per branch, each with zero style difference: Badge, Button, Notice, Card, ListRow first. Out so far: Badge, Notice, Card, and the first rules of Button (12 of the 306 lines that name `.btn`; the rest ties with later rules of the same weight, the shared lists and the contexts of other parts, and moves when those parts do or when legacy.css is split by selector; listed in the header of `Components/Button/Button.css`). Moving part by part stops here: in a stylesheet with about 400 selectors defined more than once, most rules tie with later ones, so each further part moves only a few rules. The rest moves in one later pass that splits legacy.css by selector; steps 5 and 6 go first, since they are what the apps gain. Since the CSS cleanup of dev.65 the 22 part sections of `legacy.css` are part files too (in their old place of the order); what follows them is `legacy-late.css`; duplicate definitions are 177 selectors / 213 extra (`tests/Base.Tests/css-overrides.txt`), what is left is blocked by a rule of the same weight between two definitions (merging would change the cascade).
5. **Named variants** for the moved parts; old calls obsolete (the `[Obsolete]` attribute only once the apps have moved: every app treats warnings as errors). Done for Badge, Notice and Button (`Badge.Ok(key)`, `Notice.Warn(...)`, `Button.Primary(key, icon)`; the string and `bool` constructors are `[Obsolete]`, the HTML is unchanged); the other moved parts follow with their step 4.
5b. **One set of states** for the parts: loading, empty, error and disabled look and behave the same everywhere. Pictures first (before and after, 375 px, light and dark); nothing an app sees changes before the owner's yes. **Done (decision 810, 2.0.1-dev.65):** built as the approved pictures; `Components/States/States.css` holds what no part owns, the rest is in the parts' own rules; the catalogue shows one example per state.
6. **Page patterns, first (decision 812)**: `ListPage`, `ItemPage`, `FormDialog` (small and large)/`FormPage`, `SettingsSection`, `SetupStep`, and the confirm question as a sheet (decision 807), each with a catalogue entry, built to the approved pictures of the second round (b3-patterns-2). Each pattern is built by the app chat that needs it, directly in base on its own branch from base `dev` (C-14), checked by the base chief chat and merged into `dev` the same day; its first real app page moves at once as the proof. The split, one pattern per app and at most three builders at once, is kept by the coordinator. When two apps want different things of a pattern, or their branches collide, the base chief and the coordinator settle it with the owner so that it looks right in both. Never app CSS and never an override, not even for a while. **Progress:** `ListPage<T>` and `ItemPage<T>` are built (decision 813; base classes with a spec, bodies `ListBody<T>` and `ItemBody`, two catalogue entries, no CSS of their own); Finanzen's /bookings and /bookings/{id} move onto them next; `FormDialog`/`FormPage`, `SettingsSection`, `SetupStep` and the confirm sheet follow.
6b. **Finding a part from an AI chat**: a `parts_find` tool over MCP that answers from `PARTS-INDEX.md` and the catalogue ids.
7. **Guard**: built ahead of the rest (rule KIT-07), blocking at once: the kit's count of redefined selectors only goes down, app CSS beyond tokens and new free classes fail, today's hits are on each app's `scripts/ui-allow.txt`, and the number of tests may not drop. The apps shrink their allow-lists as they lift; the copies of base parts stay listed until their app moves (step 9).
8. **Base clean-up**: obsolete constructors removed once no app calls them, `docs/KIT-PARTS.md` deleted.
9. **An app moves as soon as its pattern or part is in base `dev`** (decision 812; the earlier "apps switch last" is dropped). Each app chat replaces its copies of base parts and its page CSS when what replaces them has landed, not at a later round:
   - finance: `GroupCard` to `FoldCard` (a group variant if needed), its `JobPanel` and `MarkChoice` to base's, `SetupBox` to `SetupStep`; its page CSS (`.an-cols`, `.tax-cols`, `.wealth-cols`, `.plan-day`, `.day-list`) to base layout options or parts;
   - julos: `start-end` to `StepEnd`, `diag-title` to a head option of `HeroCard`;
   - when every allow-list is empty, `El.Class` is closed for apps.

## Risks

- **Hidden look changes**: moving a rule changes the cascade. Answer: the style-diff check, one part per step, zero difference to merge.
- **A look change reaches every app**: only with the owner's yes, shown first, never mixed into a move.
- **Apps break on API changes**: obsolete first, removal one round later, CHANGELOG says what breaks.
- **Patterns too rigid**: the app chat extends the pattern in base the same day instead of working around it.
- **Long tail**: about 35 apps carry CSS, one with about 190 files of free classes. The guard keeps the number from growing; the lists shrink app by app.
- **Merge noise in `kit.css`**: gone with decision 862, there is no such file; a part's CSS is in its own folder.
- **Two places for a part's look again**: the generator and the raw-colour test keep a part's look in its one file and the values in `tokens.css`.
