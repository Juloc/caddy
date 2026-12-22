# Design 1.0: the base on Jularr's architecture

Status: **draft for the owner's decision**, 2026-11-30. Nothing here is built. Rule changes in section 4 are proposals; each becomes a rule only with the owner's yes. Four of the open decisions were answered the same day; they are written in where they apply and listed in section 10.

The owner's decisions of 2026-11-30, fixed:

1. The base takes over Jularr's structure: pages built on the server from C# components; a backend in Data, Logic and Service layers with a service framework.
2. It is a new major version, 1.0. The apps on 0.x keep working and move one by one.
3. No build step in the browser (CODE-06 stays): plain JavaScript modules and CSS. Jularr's TypeScript and SCSS are translated, not copied.
4. Every page answers in under 30 ms on the server, measured automatically. Fast and lean is a goal of both layers.

## 1. What is taken, what is translated, what stays out

Jularr today: Razor Pages as the host of a C# component tree (`Page`, `HtmlElement`, `IUiComponent`), htmx for in-place navigation, TypeScript and SCSS built by Vite, services as classes (`AdminService<TParameters, TData>`, `[ServiceEndpoint]`, permission keys, one transaction per call), SQL lanes, a 30 ms page budget with `Server-Timing`.

| Jularr part | In base 1.0 | How |
|---|---|---|
| Page and component framework | **module `Base.Ui`** | Taken in its shape (a page composed from C# components), without Razor and MVC; rows are streamed, checks leave the hot path (section 5.1). |
| Service framework, areas, `[ServiceEndpoint]` | **module `Base.Service`** | Taken, made lean: typed results, `Result` instead of exceptions for expected failures (CODE-04), no reflection per call. |
| Permission keys per service | **module `Base.Service`** | Taken: a service and a page name a permission; the app maps its roles to permissions in one table. |
| Batch contexts, SQL lanes, statement objects | **module `Base.Data`** | Taken, with one change: a request has one read connection, not a connection and a transaction per service call (section 6). |
| Localization with resource keys | **module `Base.Ui`** | Translated: two text files per module (de, en) read at start; no language packs in the database. |
| Theme tokens | **module `Base.Ui`** | The base's own `tokens.css` stays as it is (COLOR-01); nothing of `Theme.scss` is needed. |
| Deferred sections and skeletons | **module `Base.Ui`** | Taken as it is: fixed-height skeleton, fragment loaded right after the page. |
| Action feedback (the hint) | **module `Base.Ui`** | Taken: an action answers with a short hint; without script the next page shows it. |
| Page budget and timings | **module `Base.Ui`** | Taken, plus deterministic guards (section 6). |
| Form binding, list kit, pager, action dock | **module `Base.Ui`** | Taken as components; they replace `field()`, `table()`, `actionBar()` of 0.x. |
| htmx | **not taken** | A library and an npm package (CODE-02, CODE-06). Replaced by full page loads; script only for live views (section 5.4). |
| Vite, TypeScript, SCSS, node tests | **not taken** | CODE-06. Section 5. |
| Razor Pages, antiforgery, TempData | **not taken** | They rest on Data Protection keys, which a container loses at an update (decision 33, AUTH-04). |
| Instance modules, profiles, device tokens, workers, the status page during an upgrade, frozen baseline, backup before migration | **stay in Jularr** | App-specific. A worker base comes when a second app on 1.0 needs it (CODE-07). |

## 2. Target layout

### The base

```
src/
  Base.Core       Result, Error, Validator, Ids, PageRequest/Page/Cursor, ManualTime, Memory   (unchanged)
  Base.Data       Sql (statement, batch, prepared), Tx, Migrator, MigrationSet, Database (pools) (grows)
  Base.Service    Service<TIn,TOut>, areas, Caller, Permissions, Gate, endpoint mapping, ServiceTimings (new)
  Base.Accounts   Data/  Logic/  Service/  Migrations/     accounts, sessions, people, invitations, setup code,
                                                           step-up, hub sign-in, key store, AI, settings, audit
  Base.Ui         Html (the writer), Page, Shell, Texts, Assets, Budgets, Deferred, Hint, Theme/tokens.css,
                  Components/<Name>/<Name>.cs + .css + .js   (new; replaces the top-level ui/)
  Base.Web        BaseApp (AddBase, StartBaseAsync, UseBase, MapBase), guard, headers, cookie, proxy trust, PWA,
                  health and about, compression, the base's own pages (door, account, people, settings,
                  connections, catalogue, performance)
  Base.Desktop    unchanged, opt-in
samples/StartApp  the start project in the 1.0 layout
scripts/ tools/ templates/ tests/Base.Tests docs/         as today
```

Dependencies point one way: `Core ← Data ← Service ← Accounts ← Web`, and `Service ← Ui ← Web` (the page pipeline needs the request scope). `Base.Ui` knows no account and writes no SQL; a page reaches data only through a service. `Base.Service` knows no HTML.

### An app made from it

```
my-app/
  base/                      the copy, never edited (CODE-07): the projects above, RULES.md, LESSONS.md, tools/, VERSION, MANIFEST
  src/MyApp/
    Program.cs               the four calls and the app's definition: id, name, colour, menu, roles and their permissions
    Data/                    records: parameters, inputs, rows; each input checks itself (Validator)
    Logic/                   writes and business rules; takes a Tx
    Service/                 one class per operation; [ServiceEndpoint] only when something besides a page calls it
    Pages/Items/ItemsPage.cs (+ ItemsPage.css, ItemsPage.js when needed)
    Components/              the app's own parts (stopgaps until handed over, CODE-07)
    Texts/de.txt  en.txt
    Migrations/NNN_name.sql
    wwwroot/                 the app's icon and static files
  tests/MyApp.Tests/   scripts/   dev/   docs/   Dockerfile   docker-compose.yml
```

One project per app (the owner's decision D4). That pages never write SQL is checked by `check-app.sh` (no `Sql` or `Tx` under `Pages/` and `Components/`), not by a second assembly: the apps are small, and one project keeps `new-app.sh` and the Dockerfile as they are.

### The three layers

- **Data**: plain records. No behaviour except `Validate`.
- **Logic**: everything that writes, and every rule that is more than one statement. A method takes a `Tx` and never opens a transaction itself.
- **Service**: the only door into the backend. One class, one operation:

```csharp
[ServiceEndpoint("GET", "/api/v1/items")]                     // optional: only for a caller that is not a page
public sealed class ReadItems : UserService<ItemsQuery, Page<ItemRow>>
{
    public static ServiceInfo Info => new(Op.Read, "items.read");
    protected override ValueTask<Result<Page<ItemRow>>> Run(Call<ItemsQuery> c) =>
        c.Sql.PageAsync<ItemRow>("select id, title, done from items where user_id = @user and id < @after order by id desc limit @n",
            c.UserId, c.In.Page);
}
```

  The framework does the rest, in this order, the same for a page and for the JSON door: check the input, take the caller (resolved once per request), check the permission in memory, run a read on the request's one read connection or a write in its own transaction (one call is one transaction), commit, count the call and its trips. Areas: `Public`, `User`, `Admin`, `System` (start and background work), `Door` (a key instead of a session, SEC-07).
- **Pages** call services through DI, never SQL and never HTTP.

## 3. What is kept from 0.x and where it lives

Nothing that protects is rewritten; the code moves, and its tests move with it and stay the proof.

| 0.x | In 1.0 |
|---|---|
| `PasswordHasher` (Argon2id), `Totp`, `RecoveryCodes`, `SecretBox`, `LoginLimiter`, `SetupCode` | `Base.Accounts/Logic`, unchanged |
| `UserStore`, `SessionStore`, `InviteStore`, `AuditStore` | `Base.Accounts/Logic`; their SQL unchanged, called with a `Tx` |
| `AccountService`, `PeopleService`, `HubAccounts` | split into one service class per operation in `Base.Accounts/Service` (`SignIn`, `ConfirmCode`, `ListDevices`, `EndDevice`, `InvitePerson`, `BlockPerson`, …) |
| Devices (one session row per device) | unchanged; the page "Devices" is a server page |
| Roles (`AppRoles`, one role per person) | unchanged; new: each role names its permissions, `admin` has all |
| Step-up (`StepUp`, `.RequireStepUp()`) | `ServiceInfo(StepUp: "purpose")`; `confirmIdentity()` becomes a page shown before the step |
| Hub sign-in, back-channel logout, key store, `HubAi` | `Base.Accounts/Logic` and `/Service`; the flow's endpoints stay at their paths (the hub knows them) |
| Health and about (`About`, `HealthState`) | `Public` services at `/api/health` and `/api/about`, same answers (CONTRACT-01, CONTRACT-02) |
| Doors (`BaseAppOptions.Doors`) | the area `Door`; the guard is the same code |
| Settings (rules, store) | services; the settings cards are server components |
| `Migrator`, migration sets, checksums | unchanged (DATA-02, DATA-04). 1.0 adds scripts to the base's sets, it edits none |
| `new-app.sh`, `sync-base.sh`, `check-app.sh`, `MANIFEST` | kept, taught the 1.0 layout; `sync-base.sh` never crosses a major version by itself (section 9, risk 1) |
| `tools/check.sh`, the walkthrough | kept; gain the budget step and a pass without script |
| The rulebook with `RulebookTests`, `RuleFileTests` | kept; section 4 |
| `Base.Desktop` | the uncommitted 0.6.0 work goes into 1.0, not into a last 0.x release (decision D8) |
| The look: `tokens.css`, the classes of `base.css` | kept; only who writes the markup changes (section 5.3) |
| The database of an app | unchanged. The cookie and the session table stay, so an update to 1.0 signs nobody out |

## 4. Rules

### Rules that change (proposals)

| Rule | Change |
|---|---|
| CODE-06 | Stays. Added: pages are rendered by the server; a script only improves a page that already works. |
| DATA-01 | Stays. Added: SQL stands in the service or logic method that runs it; a page's reads travel as one batch. |
| AUTH-11 | The invitation token moves from the link's fragment into its path (the owner's decision D5), so the invitation works without script. A proxy's log can then see the token; it stays 256 random bits, stored as a hash, valid 24 hours and once, and the base's own log never writes the path of an invitation. |
| AUTH-15 | Same proof and limits. Declared on the service (`StepUp`), asked by a server page instead of `confirmIdentity()`. |
| SEC-01 | Added: a page is never cached (`no-store`); files under the build id are cached for good. |
| SEC-02 | Same policy. Enforced earlier: the writer refuses `style`, `on…` attributes and unsafe addresses, so a page cannot be written against it. |
| SEC-03 | The guard covers pages too. A page and a service name a **permission**; a person still has exactly one role, the app maps roles to permissions in one table. No permissions per object (DATA-03 stays the way to share). |
| SEC-04 | A plain form cannot send `X-Base`. New: a changing request needs an `Origin` that matches the host (and `Sec-Fetch-Site: same-origin` when the browser sends it) **and** either `X-Base: 1` (a script) or the session's form token in the body (a form). The token is random, kept on the session row, compared in constant time. No Data Protection. |
| SEC-05 | Text enters a page through the writer, which encodes it. In scripts still no `innerHTML`, except the one function that puts a fragment of the own server into the page. |
| SEC-08 | The worker keeps the files under the build id and the offline page, never a page. `OfflinePage` becomes the default answer without a network. |
| SHELL-01 | `shell()` becomes the `Shell` component; same look, real addresses instead of the hash router. |
| SHELL-02 | `skeleton()` becomes `Deferred`. A value is rendered by the server, so it is never swapped. |
| FORM-01, FORM-02 | `field()`, `submit()`, `showErrors()` become the `Form` component; the server writes every error at its field. |
| LIST-01, LIST-02 | Cursor paging as links (`?after=`); `emptyState()` becomes a component. |
| DIALOG-01 | Same two kinds and the same look. A dialog is a page of its own address first; the browser's own `<dialog>` is used where a page shows one of its own parts. |
| COLOR-01 | Same. The person's colour arrives as a small stylesheet of the server (`--accent-person`), the theme as `data-theme` on `<html>`: no flash, no script. |
| KIT-01 | `icon()` becomes the `Icon` component over one sprite file; packs and brands as today. |
| KIT-02 | The catalogue becomes a server page; the test asks an entry for every component class. |
| I18N-01 | `t()` moves to the server (`Texts`); German and English keep the same keys; a script gets its texts as `data-` attributes. |
| I18N-02 | The server turns a code into the person's language when it renders a page; the JSON door still answers code plus English message. |
| TEST-03, TEST-04 | `check.sh` gains the budget step; the walkthrough also walks every page without script and reads the server time. |

Unchanged: CODE-01 to CODE-05, CODE-07, DATA-02 to DATA-04, AUTH-01 to AUTH-10, AUTH-12 to AUTH-14, SEC-06, SEC-07, OPS-01 to OPS-07, CONTRACT-01, CONTRACT-02, AI-01, MOBILE-01, MOBILE-02, TEST-01, TEST-02, DOC-01 to DOC-06.

### New rules (proposals, numbers in new areas)

- **PAGE-01 (MUST)** Every page works without script: it can be read, its links lead somewhere and its forms can be sent. Script improves, it never completes. Exceptions are listed in one place (parts that are script by nature, such as a chart's hover). *Walk:* the pass without script.
- **PAGE-02 (MUST)** A page loads, then renders: all data is there before the first byte is written, and rendering awaits nothing. A page calls services, never SQL. *Check:* yes.
- **SVC-01 (MUST)** The backend has three layers (Data, Logic, Service). A service is the only door, names its operation and its permission, and one call is one transaction. *Test:* a service without a permission stops the start.
- **PERF-01 (MUST)** A warm page answers within 30 ms on the server, a part loaded afterwards within 100 ms. Slow by nature and exempt, listed in one place: a step that hashes a password (AUTH-01), a call to the hub, a call to the AI. *Walk:* the server time of every page (measured and reported; the gate in CI is PERF-02 and PERF-04).
- **PERF-02 (MUST)** A request has one read connection, read-only by the server, reads the session with the shell once and the gate's facts once. A page makes at most 3 service calls and 3 trips to the database unless it declares more with a reason; a part that cannot keep the budget is a `Deferred` of fixed height. *Test:* the calls and trips of every page.
- **PERF-03 (MUST)** Files of the look are served from memory, compressed once, under an address that changes with their content.
- **PERF-04 (MUST)** A page's HTML is at most 100 kB uncompressed unless it declares more with a reason; rows are streamed, and long children are deferred. *Test:* the size of every page.

## 5. The frontend without a build

### 5.1 Rendering

Settled by the Jularr measurement (section 6) and the owner's decision D2: **Jularr's shape is kept, its hot path is not.** Rendering a normal page costs Jularr 3 to 5 ms, so the component tree is not what breaks 30 ms; what grows without bound is one object subtree per row of a list, and work repeated for every element.

- **A page is still composed from C# components**, as in Jularr: `page.Add(new Card(new Heading("items.title"), new Table<ItemRow>(rows, columns)))`. No template language; the compiler checks it. The tree holds only the page's frame, a few dozen objects.
- **What repeats is streamed.** `Table`, `List`, `DayList`, `Timeline` and every other component over rows hold the rows and static cell lambdas and write each row straight into the buffer. A row never becomes objects. A list of 200 rows allocates what a list of 2 does.
- **Underneath is one writer, `Html`:** a `ref struct` over the answer's byte buffer. `h.Open(Tag.Div).Class("card"u8)`, `h.Text(value)` (encoded straight to UTF-8), `h.T("items.title")` (a text encoded once at start). A component is `void Write(ref Html h)`.
- **No LINQ on the write path**, no iterator, no string built to be written.
- **The safety checks stay, off the hot path.** Tags are a fixed set of values, so no tag is checked while running. An attribute name is a static value (`Attr.Data("hint")`) checked once when its type loads; `on…` and `style` cannot be made (SEC-02). An address is checked for its scheme where it is set, which is the one check that must see the value.
- **Attributes in one small array per element; `Class` adds** instead of replacing. A translated attribute is one lookup.
- **Texts are split from the caller and from the shell's data** (Jularr's `UiText` does all three): `Texts` is per language, in memory, and needs no database; who is signed in is the caller; the shell's data is the shell read (section 6).
- **One request context**, made once by the framework: texts, caller, counters, paging. Nothing is set by hand per page type, and nothing lives in a static scope.
- A page is one class: `[Page("/items", "items.read")]`, `ValueTask Load(PageContext c)`, `void Define(PageBody page)`. The body is written into a pooled buffer, then the head (it knows by then which components were used and links exactly their files), then both leave in one write. A failure while rendering is still a clean error page, and the size budget (PERF-04) bounds the buffer.

### 5.2 Styles and scripts

- **Files beside their owner.** `Table.cs`, `Table.css`, `Table.js` in one folder; `ItemsPage.cs`, `ItemsPage.css`, `ItemsPage.js`. The project embeds them; nothing is compiled.
- **One address root that changes with the content:** `/a/<build id>/…`, the build id being a hash over all files, made once at start. Relative imports between modules keep working because every file lies under the same root; every answer under it is `immutable`. This replaces Vite's manifest and file hashes.
- **Always loaded:** `tokens.css` and `base.css` (controls and shell, as today) and `base.js`. **Loaded when used:** the files of a heavier component (table, chart, day list, dropdown, …) and of the page.
- **CSS translated from SCSS:** nesting is native; variables are the tokens; a mixin becomes a custom property or a class; `@use` becomes the order of `@layer tokens, base, parts, app, page`; no `@import` (it loads one after another). Sizes that SCSS computed (the skeleton heights) are a list of classes, because inline styles are forbidden.
- **JavaScript translated from TypeScript:** plain modules with JSDoc types where they help. A part that needs script is a **custom element without shadow DOM** around working markup (`<b-dropdown>` around a real `<select>`): the browser starts and stops it by itself, also inside a fragment that arrives later, so no module keeps a list of what was inserted.
- **No layout shift:** a control that exists only with script shows through `@media (scripting: enabled)` and holds its room (SHELL-02).
- Tests of scripts stay with the walkthrough (Chromium driven by .NET); there is no node.

### 5.3 The 0.x kit as server components

| 0.x (`ui/`) | 1.0 |
|---|---|
| `tokens.css` | unchanged, in `Base.Ui/Theme` |
| `base.css` | the same classes; split by component over time, the look unchanged |
| `base.js`: `h()`, router, `shell()` | gone: the writer, real addresses, the `Shell` component |
| `base.js`: `field()`, `submit()`, `dropdown()`, `segmented()`, switches | `Form` and its fields; `dropdown` and `colorPicker` as custom elements over a `<select>` and an `<input>` |
| `base.js`: `openDialog()`, `confirmDialog()`, toasts | `Dialog` (a page first), the confirm page, `Hint` |
| `parts.js`: table, tabs, chips, number box, timeline, ring, folding card, steps, period stepper | server components, most without any script |
| `parts.js`: chart, live feed, day list, category picker, side panel, tick button | server components that render a working first state, plus a script |
| `icons.js` | `Icon` over one sprite; the PNG drawing reads the same shapes |
| `i18n.js`, `i18n/` | `Texts` on the server |
| `auth.js`, `gate.js`, `account.js`, `people.js`, `hub.js` | the base's own pages in `Base.Web` |
| `qr.js` | the QR code drawn on the server as SVG |
| `catalog.html` | the catalogue page |

### 5.4 Navigation and actions without a library

- **A link is a page load.** A page that answers in 30 ms and whose files are cached for good needs no in-place swap to feel instant. The browser's own view transition between pages (`@view-transition`) keeps the frame still where the browser has it.
- **A form is a POST, then a redirect** to the page that shows the result and its hint. No script sends forms in place.
- **Script only where a view is live** (the owner's decision D1): a feed that follows events, a chart that reacts, a control the browser lacks (dropdown with search, colour picker), and a deferred part, which is a part that arrives later and is counted as such.
- That is all of it: no router, no in-place swap, no state in the browser, no page HTML kept.

## 6. Speed by construction

The Jularr measurement says where a page's time goes: **into how often it asks, not what it asks.** One service call there is five trips to the database (reset of the connection, `BEGIN`, `SET TRANSACTION READ ONLY`, the statement, `COMMIT`), about 1 ms; a page makes 12 to 41 of them; the shell is six more on every page and every fragment; the same facts of the gate are read again in each. So the base counts asking, and gives a request one of everything.

### The request scope

One object per request, made by the framework, owns:

- **One read connection** for every read service of the request, opened with the first statement and not before (a page answered from memory takes no connection). Its sessions are read-only by the server's own setting, so a read service cannot write. There is **no explicit read transaction** (changed in step 1): a batch is its own implicit transaction, and an explicit one would add a `COMMIT` trip to every page. A page that needs one snapshot over several statements sends them in one batch.
- **No trip without a statement.** The connection is not reset when it returns to the pool (nothing sets state on it); the statement timeout and the planner settings stand in the connection options, never as a command of their own.
- **One shell read.** The first statement finds the session and brings what the frame needs with it: the person's name, role, language, theme, colour and form token. In the base that is the whole shell. A request for a fragment (a deferred part) asks only for the session.
- **The gate's facts once.** The caller is resolved once and kept in the scope; a role's permissions are a frozen set in memory; the installation's settings are held in memory and renewed when one is written. No service call reads any of it again.
- **Writes apart.** A service that writes has its own connection and transaction (one call, one transaction) and checks inside it that the session and the role still hold, so a blocked person is out at once (AUTH-12).
- **A second connection only on purpose:** reads that run side by side each take their own.
- **The counters:** service calls, trips, statements, database time, bytes of the answer. They go into `Server-Timing`, the *Performance* page and the tests.

A page reads through **one page read** (or few): one service that sends its statements as one batch. Counts in the menu (a badge) are a deferred part or come over a live channel; they are never in a page's server time.

What a normal page then costs: two trips (session with shell; the page's batch), at about 0.17 ms a trip on loopback, plus what its statements take.

### Where the rest goes

| Part | Design | Measured in Jularr |
|---|---|---|
| Statements | prepared automatically by the driver, kept per connection; rows read by position into records | the real queries matter on 4 of 15 pages; they are the page's matter, not the core's |
| Lists | one bounded page by cursor, never a count (LIST-01); a count shown in a list is kept state, not computed per request | a count computed per shelf: about 10 ms each |
| Connections | a web pool and a worker pool; limits for a statement and for an idle transaction per pool | kept as it is |
| Render | 5.1: the frame as a small tree, rows streamed | 3 to 5 ms for 30 to 60 kB; 37 ms for 2.2 MB |
| Size | a budget per page (PERF-04); long children (the rows under a row) are deferred | 2.2 MB for one page; 200 kB for a list |
| Compression | pages: Brotli at the fastest level, else gzip. Files: compressed once at start, served from memory | under 1.5 ms for a fifth of the bytes |
| Slow parts | `Deferred` with a fixed height | kept as it is |
| Start | no MVC, no Razor, no build; texts and files prepared once | a build of 130 entries and 44 MB before a local start |

Not planned: keeping sessions in memory. The lookup is one statement inside the first trip, and AUTH-04 and AUTH-12 are worth more than a sixth of a millisecond.

### The budgets

Every page has four, with a default and the right to declare more where it says why (`[Budget(Trips = 4)]`):

| Budget | Default | Guarded by |
|---|---|---|
| Service calls | 3 | a test, in CI |
| Trips to the database | 3 (session with shell; two for the page) | a test, in CI |
| Size of the HTML, uncompressed | 100 kB | a test, in CI |
| Server time, warm | 30 ms; a deferred part 100 ms | measured by the walkthrough and in the running app |

**Counts are the gate, time is the measure.** A count is the same on every machine and every run; milliseconds on a shared runner are not, and a test that is red now and then is taken out (TEST-01).

1. **`PageBudgetTests` (in `Base.Tests` and in every app's tests, runs in CI):** every page of the app is asked once, with made-up rows in bulk (10 000 per list), and its service calls, trips, statements and size are read from the request scope and compared with its budgets. A page that asks in a loop, or grows by one small service at a time, is red here.
2. **The walkthrough (in `check.sh`, on the development machine):** it warms every page, asks it twenty times and prints one table: median and 95th percentile, shell, data, render, service calls, trips, size. A page over 30 ms is named with its largest part. This is the automatic measurement of the 30 ms; it does not gate CI.
3. **`tools/measure.sh`:** one command that starts a release build with rows in real proportions and prints that table. (Jularr had no such command; its honest numbers needed two instances built by hand.)
4. **In the running app:** every page keeps its counts and times; the administrator's page *Performance* shows them against the budgets, and a page far over one writes a log line.

### Step 1, measured (2026-11-30)

The walking skeleton (`samples/Skeleton`, one page, one service) on the development machine under load 2.4, release build, 10 000 rows, 50 a page, 20 warm requests (`scripts/measure.sh`):

| Page | Total, median / 95th | Session with shell | Data | Render | Service calls | Trips | Statements | HTML |
|---|---|---|---|---|---|---|---|---|
| `/` | 1.7 / 2.3 ms | 0.8 ms | 0.8 ms | 0.1 ms | 1 | 2 | 2 | 9.9 kB |

PostgreSQL's statement log shows exactly the two statements, both prepared, and no `BEGIN`, `COMMIT`, `DISCARD ALL` or `SET`. Rendering 200 rows allocates as many bytes as rendering 2: none. **Limits:** one small page on loopback, a stub instead of the real session, no shell menu, no compression measured, and the time excludes sending the answer.

### Inputs from the Jularr measurement

Measured on 2026-11-30 by a parallel session, on Jularr as it is; Jularr itself is not rebuilt. Server time is the wall time of a warm request on a kept loopback connection, without compression; statements come from the database's log. **Limits:** the test data was far smaller than a real installation, allocations were read from the code and not profiled, build time and layout shift were not measured. How fast the design above is, is not known until step 1 measures it.

| Page of Jularr | Median / 95th (ms) | Service calls | HTML | Largest cost |
|---|---|---|---|---|
| Start page | 57 / 65 | 40 | 178 kB | the calls; two statements of 7 to 10 ms |
| Library | 43 / 55 | 20 | 203 kB | the calls; one statement of 10 ms |
| A deferred part of it | 23 / 28 | | 1 kB | the shell runs again for a fragment |
| Detail of a film | 26 / 32 | 34 | 36 kB | the calls |
| Player | 38 / 45 | 26 | 37 kB | the calls; the database itself 3 ms |
| Admin dashboard | 28 / 31 | 29 | 39 kB | the calls |
| Admin list of works | 45 / 48 | 34 | 197 kB | the calls |
| Admin detail, 220 episodes | 116 / 148 | 36 | 2179 kB | everything rendered at once |
| Admin page with little data | 15 to 21 / 17 to 24 | up to 12 | 27 to 48 kB | the floor: shell and gate |

8 of 15 measured pages are over 30 ms. A page with almost no data of its own still takes 15 to 20 ms.

| Weak spot of Jularr | Number | The base instead |
|---|---|---|
| A service call is its own connection and transaction: five trips | about 1 ms a call; a trip 0.17 ms | one read connection per request; no trip without a statement |
| Pages are built from many small services | 12 to 41 calls a page | one page read; service calls and trips are budgets |
| The gate repeats itself | the module check up to 23 times a page, the session 9 times | the gate's facts once per request; a write checks again inside its own transaction |
| The shell is six services in a row, three more in the layout | 5 to 7 ms plus about 3 ms, also on every fragment | one shell read, inside the first trip; a fragment skips it; badges are deferred |
| Settings sent as commands of their own | a trip each | in the connection options |
| Timings name milliseconds, not causes | | the scope counts calls, trips, statements; all shown |
| Work per element: LINQ in the constructor and while writing, two lists per element, a double lookup per translated attribute, `Class` replaces | 3 to 5 ms a normal page; grows with the page | 5.1: no LINQ on the write path, checks off the hot path, one array, one lookup |
| A whole object tree before the first byte | every row of a list is a subtree | rows are streamed |
| Nothing stops a page from rendering everything | 2.2 MB in one page | the size budget; long children deferred |
| One object for texts, caller and shell data | nothing renders without the whole shell read | three things, split |
| Request plumbing by hand per page type | | one request context |
| A heavy build | 71 script and 59 style entries, 44 MB; no start without it | no build (CODE-06) |
| No honest way to measure locally | | `tools/measure.sh` |

Read from the code while this design was written, and not measured: expected failures travel as exceptions (the base keeps `Result`, CODE-04); the permission of a page stands in one central list far from the page (the base: on the page, SEC-03); in-place navigation needs its own corrections for an expired session, a new build and stale input values (the base: page loads, D1).

**Kept from Jularr because it is good:** pages defined in C# from components; safe by construction (every value encoded, attribute names checked, `on…` and `style` refused, addresses checked); the service contract (area, permission, results, validation, the transaction owned by the framework); read services that open their transaction lazily; the web and the worker pool with their limits; a read service that cannot write, and a report when slow outside work sits in an open transaction; the page budget with named steps in `Server-Timing` and the *Performance* page; `DeferredSection` with fixed heights; files read once and served for good; compression at the fastest level.

## 7. Migration of a 0.x app

**No way back and no half state:** an app moves as a whole, on a branch; 1.0 carries no 0.x kit. The database does not change, so the old version can be started again.

`scripts/migrate-1.0.sh <app>` does:

- renews `base/` to 1.0 and rewrites the project references;
- makes the folders `Data`, `Logic`, `Service`, `Pages`, `Texts` and moves `Migrations`;
- turns `i18n/de.js` and `en.js` into `Texts/de.txt` and `en.txt`;
- writes a report: every mapped endpoint with a service stub (route, role as permission), every page of `wwwroot` with a page stub, every own colour, inline size or script trick that needs a decision;
- runs `check-app.sh` and lists what is red.

Hand work, in this order: an endpoint's body becomes a service (the SQL moves as it is); each JavaScript page becomes a C# page from the components (the real work); `app.css` becomes page styles; the tests are pointed at services; the walkthrough's seed gets the bulk rows.

**Order of the apps.** The pilot is caddy (the owner's decision D7): it holds keys that reach outside, so it gains most from leaving the frozen 0.x early. It is a large app, so the base's own start app is the small proof before it, and every part caddy uses must be in the base first. After it, smallest first (sizes are rough line counts of today):

1. **caddy** (the pilot: most tables and dialogs, step-up, DuckDB)
2. **todo**
3. **pages**
4. **calendar** (brings the AI and a person's time zone)
5. **cleaner** (the desktop case: `Base.Desktop` with server pages)
6. **drift**
7. **finance** (most parts: chart, day list, category picker, side panel, sharing)
8. **JuNotes** (largest, and still on base 0.3: it moves last and straight to 1.0)

**What Jularr takes from the base later:** accounts (Argon2id, second factor, recovery codes, devices, invitations, step-up, sign-in through the hub). For that `Base.Accounts` knows a caller only as an id and a role, so Jularr can keep its profiles and device tokens on top. Jularr's table and column names differ; that move is a project of its own on Jularr's side. Whether Jularr also takes the writer of 5.1 depends on the measurement.

## 8. Order of work

0.x is frozen (decision D3): its last release stays as it is, and `dev` carries 1.0 from the first step on. Each step is a pre-release (`1.0.0-dev.N`) that an app could be made from.

| Step | What | Done when | State |
|---|---|---|---|
| 0 | `sync-base.sh` and `check-app.sh` read the app's major version and never cross it without `--major`; pre-release tags are taken only on purpose | a 0.x app synced beside a `v1.0.0-dev.1` tag is left alone and told why (a test) | done |
| 1 | **Walking skeleton:** the request scope, the writer and the component core, one page (`/`, the list of the start app), one service (`ReadItems`), files under a build id, `PageBudgetTests`, `tools/measure.sh` | the page shows without script; 1 service call, 2 trips, rows streamed; `measure.sh` prints its table and the page is under 30 ms on the development machine | done |
| 2 | The guard on pages, the session, permissions, the form token (SEC-04), the security headers | the guard and header tests of 0.x pass against 1.0 | done |
| 3 | Accounts in three layers; the door as server pages (setup, sign-in, code, recovery) | every AUTH test passes; signing in works without script | done |
| 4 | Shell, texts, core components (button, form, table, list, empty state, dialog as page, hint, icon), the catalogue page | the start app's list, detail and form at 375 px and wide, light and dark, script off and on; walkthrough green | done |
| 5 | Script for live views only: deferred parts, the custom elements (dropdown, colour picker), the live parts | no layout shift over 0.05; the pass without script still green | done |
| 6 | Account, devices, people, settings, connections (hub sign-in, AI), step-up | `HubSignInTests`, `PeopleTests`, `HubAiTests` pass | done |
| 7 | The remaining parts of the kit, each with its catalogue entry | every part of 0.5 is there (KIT-02) | done |
| 8 | Tools and rulebook: `new-app.sh`, `sync-base.sh`, `check-app.sh`, `migrate-1.0.sh`, `check.sh` with the budget, RULES 1.0 with tests, GUIDE | a freshly made app is green in CI | done |
| 9 | The pilot (caddy), then findings back into the base | caddy runs on a pre-release with its data untouched | done on this machine: the pilot runs completely on 1.0 (tests, check and smoke scripts green; never on its live data, which is the pilot app's own trial) |
| 10 | **1.0.0**, with the owner's yes; `main` becomes 1.0 | released | released 2026-12-01 |
| 11 | The other apps, in the order of section 7 | each app's own release | open |

## 9. Risks

1. **A 0.x app would be pulled into 1.0 by its next sync.** `sync-base.sh` takes the highest `v*` tag (decision 90), and a pre-release tag counts. Step 0 fixes it before the first 1.0 tag exists.
2. **0.x is frozen at once (decision D3).** An app that still runs 0.x and meets a fault of the base, a security fault too, has to move to 1.0 to get the fix. That makes the pilot and a short road to 1.0.0 urgent, and it argues for moving an app with outside reach (caddy, finance) earlier than its size suggests.
3. **The look drifts in the rewrite.** The same CSS classes are kept and the walkthrough's pictures of 0.5 and 1.0 are laid side by side for every part.
4. **Without script is real work for rich parts** (day list, category picker, chart). PAGE-01 has a named list of exceptions; it must stay short.
5. **A time test that is red by chance.** Counts gate CI; time is measured and reported, not gated there (section 6).
6. **Rewriting the door.** No security logic is rewritten, only moved; the AUTH tests of 0.x are the gate of step 3.
7. **The plain form and SEC-04.** The form token is a new piece on the session; it gets its own tests (missing, wrong, another session's, a foreign origin).
8. **Phone apps and other callers of `/api`.** A service keeps its `[ServiceEndpoint]` where something outside a page calls it; the report of the migration script lists these per app.
9. **The design's own speed is not measured yet.** The Jularr numbers say what to avoid, not how fast the base will be. Step 1 exists to find out before anything else is built on it.
10. **One read connection per request and long requests.** A page that waits on something outside the database must give its connection back first.

## 10. Decisions

Answered by the owner on 2026-11-30:

- **D1 Navigation:** full page loads only. JavaScript only for views that are live by nature.
- **D2 The component model:** Jularr's shape with rows streamed (section 5.1), chosen after the Jularr measurement.
- **D3 The 0.x line:** frozen at once. No further 0.x release.
- **D4 Projects per app:** one project; the layers are checked by `check-app.sh`.
- **D5 The invitation link:** the token in the path, so the page works without script.
- **D7 The pilot:** caddy.
- **D8 The desktop module (0.6.0, uncommitted):** it goes into 1.0.

Still open:

- **D6 New rules: decided 2026-11-30.** The owner accepted PAGE-01, PAGE-02, SVC-01, PERF-01 to PERF-04 and the changes of section 4 as a whole; they stand in `docs/RULES.md` (decision 271).
