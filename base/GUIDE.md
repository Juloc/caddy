# How an app uses the base

What a developer of an app needs beyond the README: how to make an app of 1.0, how a page, a service, a component and the texts are written, how a part arrives late, the budgets,
the tools, and the parts that come without writing a file. The rules are in [RULES.md](RULES.md); the parts of the interface with their code are at `/base/catalog` of every running app.
Every file of the start project is an example of what is written here.

Where this guide says "step 7d" and the like, it means the order of work in [DESIGN-1.0.md](DESIGN-1.0.md) section 8: steps 0 to 10 are done (1.0.0 is released), step 11 (the other apps) is open.

## Make an app

```bash
scripts/new-app.sh notes ../notes --accent 152
```

That writes a complete repository: the app's own project (`src/Notes/`, a copy of the start project under its new name), a copy of the base (`base/`), its tests (`tests/Notes.Tests/`, with the page budgets),
the Dockerfile and Compose file, the CI workflow, the agent rules (`CLAUDE.md`), a README and `docs/`. Names are kebab-case (`notes`, `school-notes`) for the repository, the folder, the image and the Compose
project; the name people see is free: `--title "School Notes"`. Then, in the new folder:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`, enter the setup code from the log, create the first account. The app runs. Now replace the example feature (a list of things to remember: list, detail, form, settings) by what
the app is for, and keep the pattern. `--accent` is the colour of the app as an angle on the colour wheel (0 to 359), or `--color '#00e5ff'` a colour itself; `--title "..."` the name people see. Write what the app is
for in `Description` of its definition: the sign-in card, `/api/about` and the manifest show it.

## What an app is made of

```
my-app/
  base/                    the copy of the base: never edited (CODE-07)
  src/MyApp/
    MyAppHost.cs           the app's definition and the four calls
    Data/                  records: parameters, inputs, rows; an input checks itself
    Logic/                 writes and rules that are more than one statement; takes a Tx
    Service/               one class per operation: the only door into the data
    Pages/                 one class per page, with its .css and .js beside it when it needs them
    Components/            the app's own parts (a stopgap until the base has them, CODE-07)
    Texts/de.txt en.txt    every text a person reads, in both languages
    Migrations/NNN_name.sql
    Assets/app.css         the colour of the app (one variable) and what is special to this app
  tests/MyApp.Tests/       the page budget test and the app's own tests
  scripts/  dev/  docs/  Dockerfile  docker-compose.yml
```

Dependencies point one way: a page calls services; a service calls logic; nothing in `Pages/` or `Components/` touches the database. `base/` knows no app.

### The four calls

The app's definition (id, name, colour, menu, roles with their permissions, settings, migrations) is one `BaseAppOptions`; the base does the rest in four calls:

```csharp
var builder = WebApplication.CreateSlimBuilder(args);
builder.AddBase(MyAppHost.Options);      // the data sources, accounts, the door, the guard, headers, texts and files
var app = builder.Build();
app.UseBase();                           // the pipeline
app.MapBase();                           // the pages and services of the base and of the app
await app.StartBaseAsync();              // migrations, the setup code in the log while there is no account
await app.StartAsync();
```

The roles and their permissions are the one table of SEC-03: a person has one role, a page and a service name a permission, `admin` holds all of them.

## A page

A page loads, then renders (PAGE-02): all data is there before the first byte is written, and rendering awaits nothing. It calls a service, never SQL.

```csharp
[Page("/items/{id:guid}", "items.read")]
public sealed class ItemPage(ReadItem read) : Page
{
    private ItemRow _item = default!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);     // one service call; the permission was checked before the page was made
        if (!result.Ok) { c.Fail(result.Error!); return; }                    // 404, 403 or the error card
        _item = result.Value;
    }

    public override void Define(PageBody page)                               // the frame: a few dozen objects
    {
        page.Title("items.title");
        page.Add(new Card("items.list", new Table<ItemRow>(_rows, Columns, "items.empty")));
    }
}
```

A form is a `Form` of fields (`FormControl`, `FormSelect`, `FormCheck`, ...) that posts to the same page: override `Post(PageContext, FormData)`, call the service, answer `PageResult.Redirect("/", "hint.saved")` or `PageResult.From(error)`, which shows the form again with every wrong field named (FORM-02). An error that belongs to no field ("this name is taken": `PageResult.Again(error)`) shows at the top of the first form of the page as a notice with the text `err.<code>` (else `err.failed`); a page that wants to place it itself reads `Form.Problem` and the forms write nothing of their own. A step that needs a proof (`StepUp`) leads to the confirm page and back. By default the form is empty when the person returns; a page that wants the plain text they typed back names those fields on purpose: `[Page("/hosts/new", "hosts.write", KeepOnStepUp = ["name", "note"])]`. Only named fields are kept (an allowlist, no guess by name); a password, a `NoEcho` control or a hidden field can never be named (the page fails when it is written), so a secret is typed again and the page says so before it asks. What is kept lives in the server's memory for ten minutes, for that session and that page, and is taken once; never in the address or the browser.
What a post leaves the page with (read from the host): `PageResult.Redirect` leaves for another request, which loads as a visit. `PageResult.Again(error)` and `PageResult.From(error)` with fields (`ShowAgain`) render the same page object again with what was entered, and run `Load` once for it (after `Post`, never before it; a post does not load first), so a field that `Post` set stays set, and `Load` may overwrite it. `PageResult.Render()` runs **no** `Load`: the page is written as `Post` left it, so what the answer needs (a code to show once, the row just made) must be in the page's own fields, set by `Post`; nothing is kept for a later request. A page that answers a post with `Render` and reads its list in `Load` shows an empty list unless `Post` filled it.
A page works without script (PAGE-01): links lead somewhere and forms can be sent. A file `ItemPage.css` or `ItemPage.js` beside the class is linked exactly when the page is shown; a script only improves a page that already works.
Look at `/base/catalog` for the parts: `PageHead`, `Card`, `Table`, `Form`, `EmptyState`, `Pager`, `Badge`, `Capsule`, `Tabs`, `ActionBar`, `DialogCard`, `Confirm` and more. A permission a page names must exist in the table of roles; a role the table does not know has none.

## A service

One class, one operation. The framework checks the input, takes the caller, checks the permission in memory, runs a read on the request's one read connection or a write in a transaction of its own (one call, one transaction), commits and counts the call and its trips.

```csharp
public sealed record NewItem(string Title, string Note);

public sealed class CreateItem : Service<NewItem, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(NewItem input) => ItemInput.Clean(input.Title, input.Note).Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<NewItem> c)
    {
        var id = Ids.New();
        await c.Tx.ExecAsync("insert into items (id, user_id, title, note) values ($1, $2, $3, $4)", c.Ct, id, c.UserId, c.In.Title, c.In.Note);
        return id;
    }
}
```

The order of a call: the caller, the permission, then the input check (`Validate`), then the step-up proof if the service declares one, then the work: a wrong input never asks for a proof. `c.Client` has the address key (`Address`, an IPv6 as its /64, for limits) and the real address (`Ip`, as `ProxyTrust` resolved it: the forwarded address only from a trusted proxy; for "this would block you out"). A write service is told to the live listeners by the framework after its commit; an `Op.Execute` service that wrote through its own transaction calls `c.Wrote()` after the commit. `PersonRequestNotifier.Subscribe(async r => ...)` is the one hook after the request of a signed-in person (`r.UserId`, `r.Client`): it runs after the answer from a queue of the host, with its own time limit and try, with no scope of the request, so it adds no trip and can never fail or slow the request (a full queue drops the news and counts it in `Dropped`).

SQL stands in the service or in a `Logic/` method it calls (DATA-01); every statement names the owner (DATA-03). A list is one bounded page by cursor (LIST-01: the server clamps the size, the next page is a link with the key of the last row). LIST-01 says nothing about counts; what it avoids is a count over all rows of a list that grows, asked on every request (its cost grows with the list). A count the page needs for a few groups (`TableGroup.Count`, a number beside a group's title) may come from one grouped count in the page's own read (`select group_id, count(*) ... group by group_id` in the same batch as the rows), not from a service call per group. Expected failures are a `Result`, not an exception (CODE-04). A page that needs several facts reads them in one service, whose statements travel as one batch.

## A component of your own

A part the base lacks is built in `Components/` as a stopgap, and the base chief is told at once (CODE-07). A component writes into the answer's buffer, so a row of a list is never an object:

```csharp
public sealed class Rating(string labelKey, string stars) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("rating"u8);
        h.T(labelKey);                      // a text of the Texts files, encoded once at start
        h.Text(stars);                      // a value: encoded when it is written
        h.Close(Tag.Span);
    }
}
```

No LINQ and no string building on the write path. The writer encodes every value and refuses an `on...` attribute, a `style` and an unsafe address, so a page cannot be written against SEC-02. Sizes and colours come from classes and the tokens; the colour of the app is one variable in `Assets/app.css` (COLOR-01).

## Texts

`Texts/de.txt` and `Texts/en.txt`, lines `key = value`, lower-case keys (letters, digits, dots, dashes), `#` for a comment. Both files hold exactly the same keys (the start fails and `check-app.sh` says so otherwise); German is the default. Use `h.T("key")` or the key where a component takes one; a number or a word goes in as `{name}`. A key that the base has too stops the start, naming the key and both files; take a new name, or write `#! override` on the line above the key in both files to replace the base's text on purpose. A code the server sends (`Error.Invalid("too_many", ...)`) needs `err.too_many` in both files (I18N-02).

## A part that arrives late

What a page cannot afford in its own request (a count, a slow query) is a `Part`, a component of its own address, and the page holds its room with `Deferred` of a fixed height:

```csharp
[Part("/items/counts", "items.read")]
public sealed class ItemCountsPart(CountItems count) : Part { /* Load calls the service, Define returns the component */ }

page.Add(new Deferred("/items/counts", 80, 120));      // 80 px on a wide screen, 120 px on a phone: a multiple of 40
```

The part is asked after the page, counted as its own request, and has 100 ms. Without script its place is a plain link to the part's address (PAGE-01). The page never jumps when it arrives (SHELL-02).

## Budgets

Every page has four: service calls, trips to the database, HTML size, and server time.

| Budget | Default | Guarded by |
|---|---|---|
| Service calls | 3 | `PageBudgetTests`, in CI |
| Trips to the database | 3 (the session with the shell, two for the page) | `PageBudgetTests`, in CI |
| HTML, uncompressed | 100 kB | `PageBudgetTests`, in CI |
| Server time, warm | 30 ms (a part 100 ms) | the walkthrough of `check.sh`: named, never a gate |

A page that really needs more declares it, with the reason as a comment: `[Budget(Calls = 5, Trips = 4)]` on the class. `tests/MyApp.Tests/PageBudgetTests.cs` asks every page with a fixed address as an administrator with 10 000 made-up rows behind it (`budget-seed.sql`: put the rows of each new list there) and compares the counts in its answer headers (`X-Base-Counts`, `X-Base-Budget`) with its budget. Counts are the gate, time is the measure: a count is the same on every machine, milliseconds on a shared machine are not.
`scripts/measure.sh` in the base repository prints the table of times and counts of a release build.

**The page size of a list against the 100 kB.** `PageRequest.DefaultLimit` is 50 rows and `MaxLimit` 200; whether 50 rows fit depends on what a row writes. A plain row of a table costs well under 1 kB, a row with a form of its own (a switch, a tick, a take-back button) about 2.5 kB (the pilot app's measure), so 50 such rows are over the budget and a limit of 30 is the answer, not a larger `[Budget(Kb = ...)]`. Do not guess, measure with the budget test you have: `PageBudgetTests` reads `bytes=` from `X-Base-Counts` of the page with the 10 000 seeded rows, which is the first page of the list. Run it with the page's limit at 10 and again at the limit you want (print `bytes` or assert it in a throwaway line); the difference divided by the difference of rows is the cost of a row, the rest is the frame. Take the largest limit with the frame and the rows under 100 000 bytes with some air (a longer title, a name with more letters), set it in the page's query (`new ItemsQuery(after, 30, ...)`) and let the test hold it. A row that costs more than 3 kB is better as a shorter row with a link to its page.

## Keep an app up to date

```bash
scripts/check-app.sh ../notes
```

shows whether the app's copy of the base was edited there, how far it is behind the newest release of the base (loudly from three missed releases on), and the rules it can check from the files: no build step for the browser, no inline style or script, Texts complete in both languages, every error code with a text, the four calls, the time from a `TimeProvider`, Compose and Dockerfile, README, the layers (SVC-01: `Data/`, `Service/` and `Pages/`, and `Logic/` as soon as a rule needs more than one statement) and no SQL in a page (PAGE-02). All of these are findings; `base/tools/check.sh` also demands that the app has its `PageBudgetTests` (PERF-02).

```bash
scripts/sync-base.sh ../notes
```

renews the copy from the newest stable release (a tag `vX.Y.Z`) of the app's own major version, never from what is still being built on `main`, and never into another layout: an app of 0.x is refused with a hint. `--pre` also takes pre-release tags, `--head` the working tree as it is (to try something unreleased; sync again after the release). Read [CHANGELOG.md](../CHANGELOG.md) first; then build and look at the app.

```bash
scripts/migrate-1.0.sh ../old-app
```

moves an app of 0.x to 1.0 on a branch `migrate-1.0` of its repository (a clean tree is required; it never commits). It renews `base/`, rewrites the project references and the solution, makes the folders, turns `i18n/de.js` and `en.js` into `Texts/de.txt` and `en.txt`, and writes `docs/migration-1.0.md`: a service stub for every mapped endpoint, a page stub for every page of the router, every own colour, inline size and script trick, and what `check-app.sh` finds. The rest is hand work, in the order the report gives. The database does not change, so the old version can start again from the old branch.

## Check an app before a push

```bash
base/tools/check.sh
```

run inside an app, is the one check before every push: the build, the file rules above, the app's tests (the page budgets among them) and a walkthrough in a browser. Every step answers in one line, the last line is `check: green` or `check: red (...)`. The walkthrough (`base/tools/walkthrough.sh`, also on its own) starts a throwaway instance of the app, opens every place of the menu at 375, 820 and 1440 px, with script and without, and reports a page wider than its window, a table that scrolls the page, layout that jumps while loading, console errors and failed requests. It reads the server time of every page (the median of ten warm requests) and prints one table with the calls, trips and size; a page over its budget in calls, trips or size is red, a page over 30 ms is named and not red. Its pictures go to `~/.local/share/base-walkthrough/`. It needs Docker and a Chromium on the machine, and is skipped with a note where they are missing. Rows for it are in `scripts/walkthrough-seed.sql` (the ids in it are the app's own: two branches of one app that both seed rows with the same made-up ids meet in one merge, so a branch that adds rows uses ids of its own, for example a new block of the same shape), deeper pages in `scripts/walkthrough-pages.txt`; `dev/screenshots.sh` makes the README's pictures from the same rows.

In an app the walkthrough goes to the page a person lands on, `/` unless `scripts/walkthrough-pages.txt` says `@start /routes`; the behaviour of the colour swatches looks for the appearance card among the pages it walked under `/settings` (an own settings page of the menu, or the base's `/settings/appearance` when the pages file lists it) and, when none holds it, is skipped with a named line in the summary; the layout shift of a page is a fault above 0.05 (SHELL-02), measured with script on; every app gets the general passes (sizes, light and dark, script on and off, layout shift, console, failed requests, budgets, time). The behaviours of the start app's own pages (rows with choosing, the head over a long list, a deferred part that fails) run in the base repository only, or in an app whose pages file says `@behaviours`. The tests of an app start it with `AppKit.StartAsync()`; `AppKit.StartAsync(background: false)` leaves out the hosted services the app lists in `BackgroundWork` (a scheduler, an importer), and `AppKit.Database()` is the one way to the test database (`BASE_TEST_DB`).

## Installable: manifest, icons, offline

An app is a PWA without writing a file: the base serves `/manifest.webmanifest`, the icons and `/sw.js`, all made from the one `BaseAppOptions` of the app's definition.

- **Manifest:** name, short name (the name, or its first word when it is longer than 12 characters), the description (German when given), start path, `standalone`, the page colour of the app as theme and splash colour (from the accent).
- **Icons:** `/icon.svg` and `/icon-maskable.svg` draw the app's `Icon` (a name of the base's icon file, `Base.Ui/Icons/icons.svg`) on its accent colour; PNGs for 192, 512, maskable 512 and the `apple-touch-icon` (180) are drawn by the base itself from the same shapes (no image library). The colour is `AccentColor = "#rrggbb"` when the app names a colour (the same as `--accent-color`, `check-app.sh` compares), else its `AccentHue`.
- **Offline shell:** `/sw.js` keeps only the static shell (SEC-08): the files under the build id, the manifest, the icons and the page without a network; a file the app brings itself in its `wwwroot` is served as it is. Never a page or an answer that needs a session; `Installable = false` leaves the worker out. The cache is named after the app, its version and the version of the base, and old caches go when the new worker takes over.
- **In the page:** the page of a signed-in person loads one small module that registers the worker; it shows a quiet "Offline" line when there is no connection and a "new version" offer when a new worker waits.
- **An app's own file wins:** a `manifest.webmanifest`, `icon.svg`, PNG or `sw.js` in its `wwwroot` is served instead of the base's (the base maps no endpoint for it), so an app with its own artwork keeps it; for the installed app it brings the PNGs too, since the base cannot draw them from an SVG. An old `sw.js` that calls `skipWaiting()` keeps working, but gets no "new version" offer.
- Not checked by a browser in the base's tests: installing itself (it needs a real device or Chrome's tools); `PwaTests` check what is served, the icons' pixels and the worker's text.

## A token interface next to the session

An app that serves a device or another app (a bearer key, no cookie, no `Origin`, paths with ids such as `/api/v1/assets/{id}`) declares a door in `BaseAppOptions.Doors`: `new ApiDoor("/api/v1", ctx => CheckKey(ctx), maxBodyBytes: 1 << 20)`. The check is required. Under a door the base asks for no `X-Base` header, never reads the session cookie and sets no identity; it only limits the body and answers 401 when the check says no. Everything else of `UseBase` stays. The base's own paths cannot be a door (SEC-07).

A page that takes a large body (a form with a file) declares it on the class: `[Page("/files", "files.write", MaxBody = 5 << 20)]` (SEC-04; the default is 64 KiB, the door's pages 4 KiB). The 0.x endpoint attribute `WithMaxBody` and `LargeBodyPaths` are gone with the JSON endpoints.

An app that already owns a table called `schema_migrations` sets `MigrationTable` to another name (DATA-04).

## The AI through the hub

An app asks the AI of the hub in one line and gets the text or a fixed code (AI-01): `await ai.AskAsync(person, "tasks.sort", system, text)` (`HubAi`, registered by the base; the start app's question page shows it in a service and a page). The administrator pastes the hub's address and the app key on the connections page of the base (`/settings/connections`); each person switches the AI on in the account. Without a hub every AI feature says "not available" and everything else works. The prompts and reading the answer stay in the app. The plan and the hub's answers: [docs/AI-CLIENT.md](AI-CLIENT.md).

## The JSON door of a service, formats, counts in texts and the live channel (1.0, step 7d)

- **`[ServiceEndpoint("GET", "/api/v1/items")]`** on a service that something other than a page calls (a phone app): the host maps it with the guard of a page (session and permission; for a changing request the `Origin` of the app and `X-Base: 1`; a body of 64 KiB, more only behind the session; a step-up the service declares answers `403 stepup.needed` with its purpose). Input and output are JSON (`System.Text.Json`, camel case); a GET reads its input from the query. A path may carry route values (`/api/routes/{id}`): each is a whole segment that binds to the property of the same name (any case) of the input record, typed by it (string, `Guid`, whole numbers, `decimal`, `bool`, `DateOnly`, an enum by its name); a value that does not parse is a `404`, a body or query that names it too must carry the same value (else `400`), and a `{name}` with no such property stops the start. The list a test compares keeps the plain pattern (`PUT /api/routes/{id}`). An error is `{"error": code, "message": English, "fields": ...}`. A service of the area `Door` (`ServiceInfo.Door(op)`) runs only behind a key of `BaseAppOptions.Doors` (no cookie, no `Origin`); a `System` service is only called from inside and never mapped (the attribute on it stops the start). Every mapped address is on the list a test compares (`RawDoors`, `ServiceEndpoints.Declared`, `LiveStreams.Mapped`).
- **Formats:** `h.Num(1234.5, 1)`, `h.Compact(n)`, `h.Bytes(n)`, `h.Percent(f)`, `h.At(time)`, `h.On(time)`, `h.Clock(time)`, `h.Ago(time)`, `h.DayName(time)` write in the language of the request; the times are `<time datetime>` elements. They are in the zone of the person (below), and `datetime` stays UTC. `h.When(time)` is the same words as a string for a text with a moment in it (a frame that is made before the writer exists uses `new SayAt(key, "when", time)`). The words and patterns are the `fmt.*` texts (a new language is a text file). The pure functions are in `Format`.
- **Counts in texts:** `key.one` and `key.other` with `{n}`, written by `h.Plural("key", n)`. A key a server code chooses: `h.TryT("err." + code)` writes it and says whether there was one.
- **Table:** `OwnLine = true` on a column puts it on a line of its own in a phone row; groups (`new Table<R>(new TableGroups<R>(groups), columns, key)`), `Children` (a tree of two blocks), `Detail` (a row folds open, no script), `Active` (a switch column, one small form per row), `Off`. See the catalogue.
- **Small parts:** `CopyText`, `DialogCols` in a `DialogCard` of size `'l'`, `page.Badge("/inbox", MenuBadge.Of(n))` (from what the page has read, no trip), `SettingsGroup` (drawn from `SettingField`s; `SettingsGroup.Read` gives the changes for `SaveInstallationSettings`).
- **Live stream:** `app.MapLiveStream("/api/live/items", "items.read", caller => "items:" + caller.UserId)` is a guarded `text/event-stream` (a session and the permission, `no-store`, a heartbeat, at most four per person, it ends after 15 minutes and the browser reconnects, and it gives the request's read connection back before it waits). What goes into it: `LiveHub.Publish(topic, name, data)`; `WriteNotifier.Subscribe` tells you after a committed write. In this process only: with several instances the news must cross by the database's `NOTIFY` and a `LISTEN` in each (not built).

## Parts and fields added after the pilot

- **Timeline:** an entry may have a title that is a link (`Href`), link buttons (`Actions`, an array of `TimelineAction`) and a part that folds open (`Detail`, any component; `DetailKey`, `DetailOpen`). The writer allocates nothing for them; the page allocates the array of an entry that has its own actions (or shares one `static` array) and the component of an entry that has a detail, and nothing for an entry that has neither. `TimelineAction(href, labelKey, icon, NewTab)`.
- **A line of several texts (1.0.1):** `TimelineEntry.TitleParts` and `MetaParts` take a `Words[]` joined by " · ": `Words.Key("dns.change.a", ("name", host))`, `Words.Count("changes", 3)` (`changes.one` / `changes.other`), `Words.Data(actor)` (data, encoded); a piece is always named, a plain string is not a piece, so data is never taken for a key. Parts win over the key, which wins over the plain text. A `ChartPoint` has `TitleKey` and `TitleValues` for the tip title (an hour from `{from}` and `{to}`), which wins over `Title`.
- **Words of the person's language where a component takes a string:** the page's `Define` has no text set, so a part takes a key. `Ring` has `LabelKey` and `TextKey` (`{value}` and `{max}` are filled in), `Meter` `TextKey`, `Spark` and `Avatar` `LabelKey`, a `TimelineEntry` `DayKey`, `TitleKey`, `MetaKey` and `BodyKey` (with `TitleValues` and `MetaValues` for words of the data in them); a key wins over the plain text next to it, which stays for words that come from data. Not done: `ChartSeries.Label`, the labels of a `FeedItem` and the text of a `ToolbarChip` stay plain text (they are data, and the chart puts a series name into a sentence).
- **`PostButton`:** a form of one button for one item of a list (take back, resume, forget), with the session's token, optional hidden `Fields`, the button's own `Name` and `Value`, and `ConfirmHref`, the address of the page that asks first (a `Confirm` page): the button is then a link to it and nothing is posted from the list. In a list or a table call the static `PostButton.Write(ref h, action, labelKey, ...)` (or the one with a start, the id and an end for the address): no object and no string per item. `RowAction.Post` is the same form in the look of a table's action cell. `TickButton` and the table's switch are round or a switch by their look and stay what they are.
- **A hint with words:** `new FormControl(...).Hint("key", ("n", 80))` fills `{n}` in the text of the hint; the values are numbers or texts and the writer encodes them (`FormSelect.Hint` too).
- **A foot button that posts elsewhere:** `new Button("key") { FormId = id, FormAction = "/items/new?more=1" }`: the form's token goes with it, and only a path of this server is accepted (anything else throws).
- **The page head** wraps: a title that has no room beside its actions keeps its own line and the actions stand under it (a phone with two actions); when all fit, the actions stand at the right.
- **A table row without a switch or a check box:** `TableActive.Has` and `TableSelection.Choosable` (static lambdas); the row's cell stays empty and keeps its room, and `IsOn` is not asked for a row without a switch.
- **`NewTab`** on `LinkButton`, on a column's link (`Column.NewTab`, a click on the row follows it into a new tab), on `RowAction.Link` (`newTab: true`) and on a `TimelineAction` writes `target="_blank"` with `rel="noopener noreferrer"`; an unsafe address is still refused.
- **Settings in a read service:** `c.Sql.InstanceAsync(rules, c.Ct)` and `c.Sql.PersonAsync(rules, c.UserId, c.Ct)` (`SettingsRead`, with the `SettingRules` the service takes in its constructor) read the stored settings over the request's connection, only the declared keys, one statement. In a batch the service already makes: `batch.AddInstance()` or `batch.AddPerson(c.UserId)`, then `SettingsRead.Declared(rows, rules, scope)`. The base keeps no copy of the settings in memory (only the trusted proxies), so this is one statement, not a memory read; a service that needs them can be `Op.Read`.

## What the third pilot round added

- **A post without a form body** (no `Content-Type`, a type that is not a form's, an empty body) answers a calm 400 with the code `invalid`, for pages, raw doors and service endpoints alike; never a 500.
- **A page of several forms:** give each `Form` an `Id`; it then posts a hidden `_form`, the controls of the form that was posted show what was entered, the others keep their own starting values, and a failure that belongs to no field stands in the posted form. `Form.Value(name, start)` of a name the posted form did not send is `start`. Forms without ids behave as before.
- **`AuthCard`** (Base.Ui) is the card of the door, public: an app's own public page (signed in, go on; refused) writes `new AuthCard(AppMark.Of(options), "title.key", new T("line.key"), null, 0, 0, body...)`. The door's own pages use the same one.
- **`SettingsGroup`:** `SettingField.List(key, labelKey, maxItems, maxLength)` is one setting of several values, one to a line (a `TextList` rule); `SettingsGroup.Read(form, fields, rules, scope)` also asks the rule of each key, so every wrong field of the card is named at once and nothing is saved.
- **`CheckList(name, labelKey, state, rows)`:** check boxes of a form under one name, with an error at the field; `CheckList.Read(form, name, rows)` and `TryRead` keep only values that were offered. `ChoiceTiles` shows its error at the field.
- **The walkthrough's pages file:** a line `403 /path` walks a page that answers that status on purpose; without the mark a 4xx is a fault. `walkthrough.sh --pictures <folder> "name=path" --full-page` pictures the whole page.
- **A table on a phone** keeps the row's main action (`RowKind.Main`) beside the row; the quiet icon buttons are left to the row's own page.
- **A line under the sign-in card:** `BaseAppOptions.SignInHost` (`Func<HttpRequest, string?>`) answers a host name the app's own server made for this visit (from a cookie or memory of its own, never from the address as it stands); the card shows "Afterwards you go on to {host}" (`auth.go_on`) only for a plain host name, encoded. `PageContext.Request` is the request.
- **A live stream per thing:** `MapLiveStream(path, permission, call => topic, [LiveValue.OneOf / Id / Check ...])` takes the topic from route (`{host}` in the path) or query values the app declares; a value that fails its check is 404. `call.Language` is the language a page would use (a person with `system` gets the browser's). Still on the one list.
- **`LiveRegion(name, partAddress, stream, inner...)`:** a piece of the page asked again when `hub.PublishRegion(topic, name)` names it; the state at load is the page, only what changed is replaced, nothing is emptied. A `LiveFeed` and regions of one page share ONE connection per stream address (`stream.js`).
- **`NumberBox`** takes a text value (`new NumberBox(icon, "1.3 GB", label) { Change = new NumberChange("+12 %", ChangeDirection.Up, "warn") }`); **`Meter`** takes fractions (`new Meter(3.2, 10)`; the width stays a whole class).
- **A menu badge on every page:** register `IMenuBadges` (a singleton); the shell asks it for each place the person may open when the page gave none itself. It must answer from memory: no await, no database. A provider that throws shows no badge.
- **`Deferred`** goes up to 3200 px (steps of 40). **`FeedItem`** has `Href` and `MarkKey`. **`ChartSeries`** has `Tone` (`ok`, `warn`, `danger`).
- **`SpanChooser(path, current)`** with `BackSpans` (24 h, 7 d, 30 d, 90 d, 1 y, all; `span=` in the address, `Start(span, now)`), beside `PeriodStepper`.
- **An element of your own:** `Tag.Custom("app-tiles")` (a name with a dash, not `b-...`, checked once; make it in a static field).
- **A row with a text key:** `RowAction.Link/Post(ref h, start, "rule-name", end, ...)` and `TableActive<T>.ByKey(...)` take a key of letters, digits and dashes (encoded) besides a `Guid`.
- **When `Load` runs after a post:** `PageResult.Again`, `ShowAgain` and `From(error)` run `Load` once, after `Post`; `Render` runs none; `Redirect` leaves for a request that loads as a visit.

## What the release candidate added

- **A person's time zone:** every time a page writes (`h.At`, `h.On`, `h.Clock`, `h.Ago`, `h.DayName`, `h.Moment`, `h.When`, `SayAt`) is in the person's zone; `<time datetime>` stays UTC. The zone is the person's own choice from a short list (`Zones.Offered`, the person setting `zone`, on the appearance card), or "as this device" (the default), or the installation's. A server cannot know a device's zone without script: a small element (`<b-zone>`, written by the shell on every page of a person on "as this device") posts the browser's zone once with the session's token when it differs from what the server knows (the person setting `zone_device`); without script, or until it has run, the installation's zone applies (the installation setting `zone` on `/settings/installation`, UTC until set). Everything is read in the caller's one statement, so a page asks for the zone with no trip. The zone data is the operating system's (`TimeZoneInfo`, `/usr/share/zoneinfo`; `InvariantGlobalization` does not affect it); the runtime image `mcr.microsoft.com/dotnet/aspnet:10.0` the template's Dockerfile uses has it. `Caller.Zone` and `Caller.DeviceZone` are the stored values, `Zones.For(caller)` the zone. The AI's day (`PersonZone`) is the same zone (a page takes it from the caller; a job of the app reads the settings once). Breaks: a time that an app wrote with `Html.MomentText` stays UTC (use `h.When`); `h.Moment` now writes a `<time>` in the zone and the language's date pattern (German: `30.11.2026 14:05`), no longer `2026-11-30 13:05` in UTC.
- **The pilot's findings:** the main action of a table row (`RowKind.Main`) is its icon on a phone (the text stays in a `btn-text` span for a screen reader and as the title), so a row keeps its first line; a first column that is content and cannot be short (an IPv6 address) says `Wrap = true` and breaks over lines instead of ending in dots (the default stays one line). `SettingsGroup.Id` is the form id of a card, for a page of several cards (`FormState.WasPosted(id)`: only the card that was sent shows what was entered and its failure). `SpanChooser.Spans` offers a subset, `BackSpan.Today` is the calendar day of the person's zone (`BackSpans.Start(span, now, zone)`; it is in no default offer) and `BackSpans.FromQuery(text, fallback, offered)` refuses a span that is not offered. A `TimelineEntry` has `At` (its moment, written in the person's zone at write time as the clock; with no `Day` or `DayKey` the day heading and the grouping come from it too) and `TitleValues` (the words of the data in a `TitleKey` text). `ChartSeries.Keyed("key")` names a series by a text key; the chart's sentence takes the key's words (`h.Plain(key)`).
- **Tree rows do not fold (closed, not built):** `Table.Children` shows the children of a row always. A fold would have to hide exactly the rows of one parent, and CSS can only do that for rows that share an ancestor with the parent's check box: that needs a `<tbody>` for each parent with its children, and a group already is a `<tbody>` (they cannot nest), so it would break groups; without that, a sibling selector hides the children of every later parent too, or only the first child, and a deeper level cannot be scoped at all. Script would be the way (a fold that hides rows by their level), and a fold of rows by script is what the page must not need (PAGE-01). A page that needs a fold shows the children on the row's own page (`Detail`, or a link), or uses `TableGroup` (a block folds as a whole).
