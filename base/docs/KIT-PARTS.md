# Kit parts: what exists, what is built, what is next

> The generated list of the parts that exist is [PARTS-INDEX.md](PARTS-INDEX.md) (the tokens: [TOKENS.md](TOKENS.md)); this file is the hand-made history and stays for now.

The inventory of the parts apps asked for (CODE-07: an app builds a missing part as a stopgap and the base takes it over). Three sources: the stopgaps of docker-app (`KitParts.cs`), the list of the UI designer (`MISSING-PARTS.md` of the ui-designer repository) and the list of the owner's chief chat. Each part is marked **exists** (with its component), **K1** (slice kit-parts-1, built in 1.4, in the catalogue) or **K2** (slice kit-parts-2, the big interactive parts, built in 1.4).

Rules of a part: markup from server C#, written for a page that works without script (PAGE-01); the look is in `Kit/kit.css`, no style attribute (SEC-02); every public component has a living example in the catalogue (KIT-02) and `Kit/demo.html` follows it.

## Stopgaps of docker-app (swap one to one, see the CHANGELOG for the names)

| Part | State | Component |
|---|---|---|
| list of rows, row with a round tile (tone), name, second line, extra, tags, whole row as a link, danger tint | K1 | `RowList`, `ListRow` (`ListRow.Of` takes the stopgap's arguments), `Lead` |
| values box with lines | K1 | `ValuesBox`, `ValueLine` |
| result box | K1 | `ResultBox` |
| hero card with number trio | K1 | `HeroCard`, `NumberTrio`, `TrioItem` |
| title of a block (`.ct`) and the quiet line (`.quiet`) | K1 | `BlockTitle`, `QuietLine` |
| filter chips with counts | K1 | `FilterChips`, `CountChip` |
| "Started 3 days ago" / "Stopped" | K1 | `StartedText` |
| time of day, date and time, count with its noun | K1 | `ClockText`, `Moment`, `Counted` |
| small bars | K1 | `Bars` |
| `Sequence` (children one after another, for a live region) | stays in the app | it is plumbing of the app's live region, not a part of the look |

## The owner's list

| Part | State | Component |
|---|---|---|
| list row, add row, delete row | K1 | `ListRow`, `AddRow`, `DeleteRow` (the markup the catalogue already showed, now parts) |
| page title | K1 | `PageTitle` |
| title row with an avatar | K1 | `TitleRow` with `Avatar` |
| back link | K1 | `BackLink` (`PageHead` keeps its own icon-only back for the phone) |
| big header with a tile | K1 | `BigHeader` |
| two fields side by side | K1 | `FieldPair` |
| full-width button | exists | `Button.Wide`, `LinkButton.Wide` (shown in the field example) |
| full-window part (a session over the whole window) | exists | the class `.full-window` in `kit.css` (decision 743) |
| meter with a threshold mark | K1 | `Meter.Mark` (`Meter.MarkPercent` is the clamped position) |
| field error state | exists | `FormControl` with a failed `FormState` ("A field in error") |
| password reveal | K1 | `FormControl.Reveal()`: a plain button, turned on by `kit.js`; without script the field is the plain password field |
| progress-state chip | K1 | `StateChip` (wait, ok, fail, paused; `StateChip.OfText` for a ready text) |
| tone chip, wrapping chips, badge with a ready text | K1 | `Chip.Tone` (ok, warn, danger), `Chips.Wrap`, `Badge.OfText` |
| meter at a row's end | exists | `ListRow.Extra` with a `Meter` (under the second line, inside the text column; stays usable at 375 px) |
| countdown tag | K1 | `CountdownTag` (calm, amber within the hour, red when passed) |
| late text | K1 | `LateText` |
| tint dot | K1 | `TintDot` |
| weekday multi-select chips | K1 | `WeekdayChips` |
| breadcrumb | K1 | `Breadcrumb`, `Crumb` |
| icons bot, coin, calendar, book, cpu, memory, disk | K1 | `Ic.Bot`, `Ic.Coin`, `Ic.Calendar`, `Ic.Book`, `Ic.Cpu`, `Ic.Memory`, `Ic.Disk` (both packs) |
| icon trash | exists | `Ic.Trash` |

## The list of the UI designer (MISSING-PARTS.md)

| Part | State | Where |
|---|---|---|
| tick button at row start | exists | `TickButton` |
| week-square year grid | K2 (built) | `YearGrid` |
| capsule segmented "Art" | exists | `Capsule`, `FormSegmented` |
| trash icon button at row end | exists | `RowAction` with `Ic.Trash` |
| date picker field | K2 (built) | `FormControl` with `ControlKind.Date` |
| late text | K1 | `LateText` |
| empty state card | exists | `EmptyState` |
| weekday strip with due dots | K2 (built) | `WeekStrip`, `StripDay` |
| toast with Undo | K2 (built) | `Toast`, `HintAction.Post` |
| segmented machine chooser | exists | `FormSegmented`, `Capsule` |
| breadcrumb / path bar | K1 | `Breadcrumb` |
| file thumbnail tile | K2 (built) | `FileTile`, `FileGrid` |
| remote desktop and terminal screens | K2 (built) | `TerminalScreen`, `RemoteScreen`, `ConnectionState` |
| QR code and recovery codes | exists | `QrCode`; the codes are a `CopyText` list |
| time picker | K2 (built) | `FormControl` with `ControlKind.Time` |
| cpu, memory, disk icons | K1 | see above |
| timeline (time rail, blocks by duration, now marker) | K2 (built) | `DayRail`, `TimeBlock` (`Timeline` stays the list of day entries) |
| week grid | K2 (built) | `WeekGrid`, `DayHead` |
| month and date picker | K2 (built) | `ControlKind.Month`, `ControlKind.Date` |
| per-calendar tint dot | K1 | `TintDot` |
| tri-state select | K2 (built) | `TriState` |
| weekday multi-select chips | K1 | `WeekdayChips` |
| time-of-day field | K2 (built) | `ControlKind.Time` |
| icons calendar and book | K1 | |
| undo button on change cards | K2 (built) | `Toast` with `HintAction.Post`, or a `PostButton` |
| file drop / upload zone | exists | `FileDrop` (a real file input; with script drag and drop; `Capture` opens the camera of a phone). A drop zone of another look is not built. |
| file row with an actions menu | K2 (built) | `FileRow` (a `ListRow` with a `Menu`) |
| switch with a long hint | exists | `FormSwitch` with a hint |
| tab bar | exists | `Tabs` |
| apply step list with states | K2 (built) | `ApplySteps`, `ApplyStep`, `ApplyState` |
| live log | K2 (built) | `LogView` (static; a log that appends by itself waits for an app that needs it) |
| country list | K2 (built) | `CountryList`, `Country` |

## Slice K2 (built in 1.4, decision 364)

The big interactive parts, each server markup that works without script: `Toast` with `HintAction.Post` (Undo is one tap), the pickers (`ControlKind.Month`, `Time`, the browser's own), `TriState`, `ApplySteps`, `DayRail`, `WeekGrid`, `WeekStrip`, `YearGrid`, `FileRow`, `FileTile`/`FileGrid`, `LogView`, `TerminalScreen`/`RemoteScreen`, `CountryList`. Not built: a log that appends by itself, a drop zone of another look than `FileDrop`. Sources: `Components/KitParts2/` (`Fields.cs`, `Time.cs`, `Files.cs`) and `Components/Toast/`.

## The desktop's parts (2.0, decision 389)

| Part | State | Component |
|---|---|---|
| the four workspaces (desktop, remote picture, terminal, file explorer) and their first state without script | built (slice 1) | `Workspace`, `WorkspaceStart`, `WorkspaceLinks`, `WorkspaceLink`; `[Page(...) { Workspace = ... }]` |
| app icon in one shape (`--ico-r`) | built (slice 2) | `AppIcon`, `.ico` |
| grid of apps: favourites, folders, tiles, a search that is a GET form | built (slice 2) | `AppGrid`, `AppTile`, `AppFolder` (a popover), `AppEntry`, `AppSearch`, `DeskState` |
| desktop frame: menu bar, wall, windows, popovers (start, notices, person) | built (slice 4) | `DeskFrame`, `DeskWin`, `PageBody.Desktop` |
| taskbar at the bottom (decision 500; the dock sides are gone) | built | `DeskDock`, `b-clock` (`Clock.js`) |
| launcher of a phone: glance, widgets, favourites, search pill, app drawer, recent apps | built (slice 4) | `Launcher` |
| context menu on app, dock item, window, desktop (right click, long press, Menu key) | built (slice 5) | `ContextMenu`, `b-context` (`ContextMenu.js`) |

## Wake a sleeping resource (decision 734)

| Part | State | Component |
|---|---|---|
| question before a step that needs a sleeping machine, then live progress and the error in words; works without script | built | `WakeAsk`, `WakeAsk.Waking`, `WakeStep`, `WakeWord`, `b-wake` (`WakeAsk.js`) |

## Head field

| Part | State | Component |
|---|---|---|
| a value in the head of an item that is a text field (right-aligned figures, a suffix such as a currency sign), with its hint and error in a place of its own below the head; the input names its form with `form=` | built | `HeadField` (`.Input`, `.Note`), `.head-field` |

## Start page parts

| Part | State | Component |
|---|---|---|
| the widgets of a start page: one column on a phone, two from 900 px, Span 2 spans both, a widget that writes nothing takes no room | built | `WidgetGrid((span, widget), ...)`, `.widget-grid` |
| a quiet small link with a trailing icon under a widget ("all bookings ›") | built | `MoreLink(href, textKey, icon)`, `.more-link` |
| an inline underlined link with an arrow inside a sentence | built | `ArrowLink(href, text)`, `.arrow-link` |
| a short day label at the start of a row with a fixed least width (today, yesterday, "Thu 3 Dec") | built | `DayLead(day, today)`, `.day-word` (the words of `DayLabel`) |

## Page patterns (decision 812, 813)

| Part | State | Component |
|---|---|---|
| list page: title, ONE main action, search and filter chips, rows as a spec or an own body, empty state, next link, bulk selection | exists | `ListPage<T>` (derive and give `Spec()`), `ListSpec<T>`, `ListBody<T>` |
| item page: head with slots, facts (with an optional heading), sections with their heading above the box, two columns wide, actions in one row with delete last | exists | `ItemPage<T>` (derive, `Read` and `Spec(item)`), `ItemSpec`, `ItemBody` |

## Head field

| Part | State | Component |
|---|---|---|
| a value in the head of an item that is a text field (right-aligned figures, a suffix such as a currency sign), with its hint and error in a place of its own below the head; the input names its form with `form=` | built | `HeadField` (`.Input`, `.Note`), `.head-field` |
| item page: head with slots, facts, sections, actions in one row with delete last | exists | `ItemPage<T>` (derive, `Read` and `Spec(item)`), `ItemSpec`, `ItemBody` |

## Money

| Part | State | Component |
|---|---|---|
| an amount the app has formatted, in a tone (plain, in, out, zero), tabular figures that never wrap, with an optional line under it at its end | built | `Money`, `MoneyTone`, `.money`, `.money-sub` |

## Badge with a text, quiet mark

| Part | State | Component |
|---|---|---|
| a badge or category badge whose text is data of the page (a guessed category is italic); a quiet inline text mark for a side column | built | `Badge.Text`, `Badge.CategoryText`, `QuietMark`, `.badge.guess`, `.quiet-mark` |

## Day balance

| Part | State | Component |
|---|---|---|
| the balance at the end of a day: the amount, quiet when expected, a warning icon with its words when something is wrong | built | `DayEndAmount`, `.day-end-amount` |
| day list as dense columns on a wide screen (one line per row, extra cells, one card from 1100 px) | exists | `DayList<T>` with `Dense`, `Columns` (`ColumnCell<T>`, `DayColumnWidth`), `SubHiddenInColumns` |
## Form range

| Part | State | Component |
|---|---|---|
| a range with two ends (year from to, a size from to): a set-in track with the span in the accent colour and two knobs over two number fields "From" and "To" that post by their own names; without script the two fields alone; from never above to (knobs stop, typed ends swap, `FormRange.Read` swaps on the server) | built | `FormRange` (`.Read`), `b-range` (`FormRange.js`), `.rr` |
