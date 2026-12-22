# Plan: one search across every app, for people and for the AI (draft)

Status: draft for the owner, 13 Dec 2026, by the base chief. Section 7 waits for his choices; nothing is built before. Every claim about existing code cites file:line, relative to `~/projects/<repo>/`.

**The owner's direction (translated):** "Later everything should mainly work as data and search … people should simply be able to search everything, but the AI too, so it must be good for both; when I have problems later, the AI can query everything and know." Added the same day: "e.g. any files anywhere, or my to-dos or mails, everything."

So nothing is left out:
- files on any machine or NAS, with their contents
- to-dos
- mails
- calendar, finance and receipts
- every later app

## 1. Goal and non-goals

**Goal.**
- A person types words once and gets hits from every app they use, grouped by app, best first.
- Each hit has a title, a short line, a link and a date.
- The AI, acting for that person, can run the same search. It can also ask structured questions, for example "open to-dos due this week".
- People and the AI go through the **same service** in each app, so they get the **same permissions**.
- It runs well on the small machine (5 cores, 12 GB, all apps on one host).
- It keeps working when one app or one machine is away.

**Non-goals.**
- No shared database and no central copy of every app's data ("No shared database or cookie; only this API", base/docs/CONTRACT.md:179).
- Nobody searches another person's data, not even an administrator. The mail plan says "nobody else sees it, administrators included" (mail/docs/PLAN.md:9).
- No semantic or vector search for now. It could come later behind the same capability.
- No event bus (CONTRACT.md:248).
- No copies of files. Indexes keep names and text, never the file itself (files PLAN-SEARCH.md, "keeps names, not copies").

## 2. The capability every app declares

Every app gets three read services: `search`, `query` and `search_kinds`.
- The base generates them from one declaration.
- They are `[Tool(Main = true)]` services (TOOL-01, base/docs/RULES.md:42; base/src/Base.Service/ToolMarks.cs:11).
- They are also ordinary services, so a page and the hub can call them too.

### 2.1 What an app declares

**Kinds.** For example `todo.item`, `mail.message`, `files.file`, `files.folder`, `calendar.event`, `finance.booking`. Each kind has:
- `nameKey`.
- `fields`: name, type (`text`, `number`, `money`, `date`, `bool`, `enum`) and flags (`filter`, `sort`, `secret`). A secret field is never returned.
- `href`: an https address of the app. `SearchHit.IsShown` already drops any other address (base/src/Base.Ui/Components/DeskSearch/DeskSearch.cs:20-21).
- `permission`: checked as `SearchDesk` checks a source (base/src/Base.Web/Desk/Search.cs:203).
- `transient`: for hits with bodies. It reuses `ServiceInfo.Transient` (base/src/Base.Service/Service.cs:92; decision 546, base/docs/DECISIONS.md:567).

**One of two ways to feed results:**
- **Live:** the app queries its own tables at search time.
- **Fed:** the app pushes entries into the base's index table in its own database (section 5, B2). Files needs this, because machine places are walked slowly by a worker over SFTP and cannot be queried live.

### 2.2 `search`: words in, hits out

Request:
```json
{ "q": "invoice dentist", "kinds": ["receipts.document"], "since": "2026-01-01", "limit": 20, "cursor": null }
```

Answer:
```json
{ "app": "receipts", "hits": [
    { "kind": "receipts.document", "id": "r_812", "title": "Dentist Dr. Weber",
      "line": "Invoice 2026-114, 184.00 EUR, paid", "href": "https://receipts.example.com/r/812",
      "updated": "2026-11-28T09:14:00Z", "asOf": null, "rank": 0.62, "shared": false } ],
  "next": "opaque-cursor-or-null", "partial": false }
```

`asOf` is set only for fed entries. It is the time the entry was last seen, for example the last walk of a machine. The page shows it as "as of 12 Dec". A machine that is away still gives hits, but opening one may fail.

### 2.3 `query`: structured rows of one kind

Request:
```json
{ "kind": "files.file", "where": [ { "field": "size", "op": "gt", "value": 100000000 },
                                   { "field": "place", "op": "eq", "value": "nas" } ],
  "sort": [ { "field": "size", "dir": "desc" } ], "fields": ["name", "path", "size", "date"], "limit": 50, "cursor": null }
```

Answer:
```json
{ "kind": "...", "rows": [ { "id": "...", "href": "...", "updated": "...", "...": "..." } ], "next": null }
```

Rules:
- Ops: `eq`, `ne`, `lt`, `lte`, `gt`, `gte`, `in`, `contains`, `between`.
- At most 5 conditions.
- Declared fields only. Anything else is a validation error the model can read and fix.
- Always parameterised SQL (DATA-01).

`search_kinds` lists the kinds and their fields, so the AI knows what it may ask.

### 2.4 Limits

| What | Limit |
|---|---|
| `q` | 200 characters. The desk allows 100 (Search.cs:179); paths and subjects need more. |
| Hits per page | default 20, maximum 50 |
| Rows per page | default 50, maximum 200 |
| Answer size | The tool door's `MaxAnswerChars` of 32,000 (base/src/Base.Web/Tools/ToolDoorOptions.cs:10). |
| `line` | 160 characters |
| Time in the app | 2 s. After that the app answers what it has, with `partial: true`. |
| Rate | 60 calls per minute per token (ToolDoorOptions.cs:10). Plus 30 searches per person per minute, as Files does (files/src/Files/Service/Explorer/ReadServices.cs:98). |

The cursor is opaque: rank or sort value, then the id. The app checks it, and a wrong cursor is a validation error.

### 2.5 Permissions

- **The caller is always one person.** This is TOOL-02 (base/docs/RULES.md:43) on the tool door, and the session caller via `RequestScope` in pages (base/src/Base.Service/RequestScope.cs:17).
- **Access is checked in the app's SQL, never filtered afterwards.**
  - Live kinds name the owner in every statement (DATA-03, base/docs/RULES-INDEX.md:21).
  - Fed entries do not carry a person. They carry an **access scope**, the thing that grants access:
    - `person:<id>` for My files.
    - `place:<id>` for Shared or for a machine.
    - `share:<id>` for a share.
  - At search time the app gives the base the caller's current scopes (`ISearchAccess.ScopesAsync(caller)`). Files answers with the places that person may open now, by the same rules as the explorer.
  - Only entries whose scope is in that set are read.
  - So taking a machine away from a person hides its entries at once, with no reindex. One walk of a shared NAS serves everyone allowed on it.
  - This is the Files chief's "a person finds only what they could open themselves".
- **The AI acts as that person through the same door.**
  - The ai app calls `POST {app}/api/mcp/v1` with a fresh statement JulOS signs for each call (ai/src/Ai/Integrations/Apps/AppSource.cs:34-47; julos/src/JulOS/Service/Tools/RequestToolStatement.cs:9-13).
  - Reads need only the read mode, and a read-only token works.
  - Files gets AI search this way, through the base's tools (its AI-01). It never gets a door of its own.
- **Shared rows** are returned only through the app's explicit share (decision 82, base/docs/DECISIONS.md:89) and are marked `"shared": true`. CONTRACT §4 still says "never return the data of a share" (CONTRACT.md:190). The 13 Dec exception is "building now" (handover/base-v2.0.0.md:19). Until it lands, shared rows are left out, except Files' Shared place, which is the app's own place rule rather than a §4 capability.
- **The "AI may use my tools" switch** applies to these tools like any other (`AiToolsOffByDefault`, code `tools_off`; being built, handover/base-v2.0.0.md:19).
- **Pair keys are not used for search.** A pair key opens all people's data, and `person=` "is never the protection" (CONTRACT.md:183-185).

## 3. Where search runs

**(a) Fan-out at query time.** The hub or the ai app asks every connected app's door in parallel and merges the answers.
- For: data and permission checks stay in each app.
- For: the results are fresh.
- For: an app that is away gives no group. The desk already works this way (Search.cs:80, 207-213).
- For: mail fits only this. It searches at the provider (`X-GM-RAW`, mail/docs/SLICES.md:26; mail/docs/PLAN.md:30).
- Against: ranks across apps are not comparable, so the results are grouped per app (Search.cs:172).

**(b) One shared index in the hub.**
- For: one global ranking.
- Against: JulOS would hold a copy of everyone's mail, files and money. That breaks "no shared database", breaks the mail promise, and makes the hub the most valuable target (CONTRACT.md:200).
- Against: every app would need push and delete-sync (CONTRACT.md:248).
- Against: the text of a NAS and of years of mail would be stored twice on one 12 GB host.

**(c) Hybrid.** Each app keeps its own index (live queries or fed entries) in its own database, and search fans out at query time.

**Recommendation: (c).**
- It copes with pushed entries, which the Files chief needs: Files' worker walks machines slowly and pushes entries into the index table in Files' own database. Search then reads that table, never the machine.
- It also copes with live data, such as todo tables and mail at the provider.
- Heavy work stays off the query path: the walks of machines, PDF text and OCR. That work runs in each app's worker with a budget.
- Query time is N parallel calls, 2 s each.
- On the small machine: one index worker per app, at most 1 core, low priority, paused while the machine is busy.

## 4. How it reuses what exists

**Desk search sources.**
- JulOS registers one `ISearchSource` per connected app with the scope `tools` (base/src/Base.Web/Desk/Search.cs:66-82).
  - Each source is `OnByDefault = false`, as decision 398 says (base/docs/DECISIONS.md:440; Search.cs:77-78).
  - The person switches it in `desk.sources` (Search.cs:194-206).
- JulOS already uses the base page `/desk/search` (`DeskPaths.Search`, base/src/Base.Web/Desk/DeskServices.cs:56; julos/src/JulOS/Pages/Desktop/DesktopPage.cs:57).
- JulOS takes its app list from `DeskMemory` (julos/src/JulOS/JulOSHost.cs:52).
- Today JulOS has **no content search and no fan-out**. Only the base's `apps` and `settings` sources exist (base/src/Base.Web/BaseApp.cs:89-101).
- `SearchDesk` asks sources one after another (Search.cs:201-214). It must ask them in parallel, with 2.5 s in total.

**The tool door.**
- `search`, `query` and `search_kinds` are generated tools (base/src/Base.Web/Tools/ToolCatalog.cs:136), so `<app>_search` exists in every app.
- The ai app already lists and calls every app's tools under prefixes (AppSource.cs:39), up to 128 tools (ai/src/Ai/Logic/Chat/ChatToolbox.cs:63).
- The ai app adds one tool, `search_everywhere`.

**The hub's statement.** JulOS calls the doors as the person, with its own client "desk search" in read mode (CONTRACT.md:73-79). This is the same path the ai app uses.

**Connect scopes.** The existing `tools` scope is enough (CONTRACT.md:75).

**CONTRACT §4.**
- It stays for data between apps.
- Its consumer rule is a second check in the fan-out: a hit marked with another `person` is dropped (CONTRACT.md:186-188).

**`WriteNotifier`** (base/src/Base.Service/WriteNotifier.cs:7). After a write in the app (for example an upload or rename in the explorer), the base queues the changed entry for the index at once. The worker's next walk then confirms it.

**Files today.**
- `GET /api/files/search` is a live name search below the open folder (decision 46). `SearchFiles` is `[NoTool]` and searches local places only (files/src/Files/Service/Explorer/ReadServices.cs:90-99).
- It stays as the fallback, and for a machine that has no remembered logon.

## 5. What gets built, in slices (one or two days each, in order)

### Base

**B1: declaration and services (2 days).**
- `SearchKind`, `SearchField` and `ISearchProvider`, which an app implements for live kinds.
- The generated `Search`, `Query` and `SearchKinds` as `Service<TIn,TOut>` (base/src/Base.Service/Service.cs:266): `[Tool(Main = true)]`, `Op.Read`, with validation of fields, ops, limits and the cursor.
- `check-app.sh` warns when an app has tools but no kinds.
- A rule SRCH-01, plus the guide section.

**B2: PostgreSQL full text, both ways (2 days).**
- *Live:* a generated column on the app's own table: `search tsvector generated always as (setweight(to_tsvector('simple', title),'A') || setweight(to_tsvector(<lang>, body),'B')) stored`, plus a GIN index. Receipts already does this by hand (receipts/src/Receipts/Migrations/001_receipts.sql:67).
- *Fed:* a base migration for the table `search_entries` in the app's own database (DATA-02).
  - Columns: `scope text, kind text, id text, title, line, href, fields jsonb, updated_at, seen_at, run bigint, lang regconfig, doc tsvector`.
  - Primary key `(kind, id)`.
  - A GIN index on `doc`, and an index on `(scope, kind)`.
- The push API is `ISearchIndex`:
  - `UpsertAsync(scope, kind, id, title, fields, text?)`
  - `RemoveAsync(kind, id)`
  - `BeginRun(scope)` and `EndRun(scope, run)`: a run of a walk. Entries of that scope not seen in a finished run are removed, so deleted files leave the index. An unfinished run removes nothing.
- Text is cut to a cap per entry (default 64 KB of text).
- Languages: `german`, `english`, `indonesian` (Snowball configurations shipped with PostgreSQL; check the version in use), plus `simple` for names and paths.
- A query is `websearch_to_tsquery('simple', q) || websearch_to_tsquery(<person's language>, q)`, ranked by `ts_rank_cd`, with the line from `ts_headline`.
- Path pieces are split into words, so "steuer 2025" finds `/Docs/Steuer/2025/…`.

**B3: fan-out part (1 day).** Cost: one signed statement per app per query, so a search runs once per settled query: at least 2 characters, about 300 ms after the last key, and a new query cancels the one before (the page does the waiting, B3 honours the cancel).
- `SearchFanOut`: parallel calls, 2 s per app and 2.5 s in total. It groups the answers and drops hits with a wrong address or a wrong `person`.
- Used by both JulOS and the ai app.

**B4: index worker (2 days).**
- `SearchIndexer` is a `BackgroundService` like `HubMessageFlusher` (base/src/Base.Web/Hub/HubMessageFlusher.cs:20).
- It works from a queue table: "walk this scope" and "read the text of this entry". It has a CPU and time budget per minute and pauses under load.
- It shows the state per scope on the app's settings: last finished walk, entries, errors. A "walk again" button starts a new walk.
- It extracts text through `Base.Ocr` (being built, handover/base-v2.0.0.md:19) and a PDF and office text reader, by type and size.

### JulOS

**J1: app sources (1 to 2 days).** One source per connected app, calling `search` through B3. All are off by default.
- JulOS holds no key for any app today: the apps connect to JulOS. So J1 first connects JulOS to each app as an asker: client_id `desk-search`, scope `tools`, one consent per app ("JulOS may search <app> for you, read only"), the key kept sealed in JulOS (CONTRACT §3). The ai app's keys are never reused.

**J2: parallel desk search and the page (1 to 2 days).**
- Groups per app, "more in <app>".
- The date and `asOf` on each hit.
- "Not reachable" per app.

**J3: client "desk search" (1 day).** Stored in JulOS's own records as a tool client with a fixed `read` mode that cannot be raised; JulOS takes the mode from its records, never from the request (julos docs/TOOL-STATEMENTS.md). Listed among the person's agents so it can be seen and blocked. Its calls go into `tool_audit` like the ai app's.

### The ai app

**A1: `search_everywhere` (1 to 2 days).**
- It fans out through `AppSource`, with a fresh statement per call (AppSource.cs:35-37).
- The model then uses `<app>_query` or the app's read tools.

### Each app

**Todo, calendar, finance, receipts, notes (half a day to a day each).** Live kinds with the generated column.

**Mail (1 day).** Live search at the provider plus cached headers. `Transient`, snippets only.

**Files, in steps that fit its machines plan.**
- **F1:** feed names of My files and Shared on upload, rename and delete, and walk once for the start.
  - Scopes: `person:<id>` and `place:shared`.
  - `ISearchAccess` gives the places the person may open now.
- **F2:** walk machine places that have a remembered logon (JulOS vault or Files' sealed store), using B4.
  - The scope is `place:<id>`.
  - The walk is slow, follows the explorer's path rules (decision 6) and does not follow links.
  - It uses the run and sweep from B2. Default is a walk every night, and on demand.
  - A machine that needs a typed password is not indexed. Its owner sees "not in search: no remembered logon".
- **F3:** text of documents (txt, md, pdf, docx, xlsx, OCR for scans).
  - Under a size limit per file (default 20 MB) and a text cap per scope.
  - Read at night through B4.

**Order:** B1, B2, todo as the first proof, B3, J1, J2, J3, A1, the other live apps, B4, Files F1, F2, F3, then mail.

## 6. Tests and checks

The permission tests come first. Each one runs through a page and through the tool door.

- **P1:** Person A has a row "zebra". Person B searches "zebra" through the page, `search`, `query` and `search_everywhere`, and gets nothing every time.
- **P2:** An admin searches another person's mail or My files and gets nothing.
- **P3 (fed entries):** B is allowed on machine M, and A is not. A walk of M indexes "zebra.pdf", and only B finds it.
  - After M is taken from B, B finds nothing at the next search, with no reindex.
  - A finds nothing even when A sends M's place id in the arguments.
- **P4:** A shared row is found by those it is shared with, marked `shared`, and its owner is not named. After the share ends, it is gone.
- **P5:** The fan-out drops a hit an app wrongly marks with another `person` (CONTRACT.md:188).
- **P6:** With "AI may use my tools" off, the AI gets nothing, while the person still finds the row in the page.
- **P7:** A statement for A never returns B's rows, even with B's id in the arguments (TOOL-02). A read-only token can search.
- **P8:** `query` refuses undeclared and `secret` fields and more than 5 conditions. A quote and `;` go in as plain values.

Other tests:
- **F1:** A slow or down app gives no group, and the page answers within 2.5 s. A machine that is away still gives indexed hits with `asOf`.
- **F2:** A file deleted on a machine is gone after the next finished walk. A walk that broke off removes nothing.
- **F3:** The cursor walks all pages without duplicates. A wrong cursor is a validation error.
- **F4:** "Rechnungen" finds "Rechnung", "invoices" finds "invoice", "tagihan" finds itself, and path words are found.
- **F5:** The worker stays under its CPU budget on 5 cores. A 100,000-file walk finishes overnight. An upload is searchable within a minute.
- **F6:** Page budgets (PERF-01..04) hold for `/desk/search` with ten groups.

## 7. The owner's choices (13 Dec 2026)

Asked by the coordinator as forms; 3, 7 to 10 not picked by him, so the recommendation holds and he was told.

1. **Each app keeps its own index; JulOS and the AI fan out. Nothing is copied** (his words: "Jede App selbst").
2. **The AI searches wherever the person's "AI may use my tools" switch is on** ("Mit dem KI-Schalter").
3. App groups in the desk search are off until the person switches them on (decision 398).
4. **Only the current state is searchable** ("Nur der aktuelle Stand").
5. **Names everywhere; contents up to 20 MB per file, read at night, with a cap per device** ("Namen und Inhalt bis 20 MB").
6. **Only places whose owner ticks "include in search"** ("Nur angekreuzte"); photos, a NAS and Docker volumes can all be ticked.
7. Walks every night, plus a "walk again" button.
8. Mail: ask the provider at search time, keep only headers and snippets locally.
9. Shared entries are found by everyone they are shared with, marked as shared.
10. The AI keeps mail and file hits only briefly (transient); to-dos and calendar normally.

## 8. Wide reach: photos, Docker volumes, and which index

His words on question 6: "in photos later search locations, tags and so on, or also Docker volumes, a lightweight index, maybe a special DB?" So the reach is wide, and the index must stay light.

**Photos.** A photo is a file entry with more fields: taken at, place (from GPS, as a place name once looked up, plus the raw position), camera, tags, people later. The Files worker reads EXIF while it walks (NetVips, already a base package, reads EXIF), and the entry's `fields` (jsonb) carry them, so `query` can filter "photos in Rome, 2024, tag holiday". A place name from GPS needs a place lookup: offline from a small bundled list of cities (no service), or later through a map service (outside, needs his yes). A later photo app declares its own kind `photos.photo` the same way.

**Docker volumes.** The volumes belong to the Docker app's host. Two parts: the Docker app feeds volume, container and stack names (kind `docker.volume`, `docker.container`) from its own data; the files inside a volume become a Files place (read only, on the host), walked like a machine, so its names and texts are found like any other file. Only an admin sees them (the place's rule).

**Which index.** The numbers decide: 100,000 file names with paths and a few fields are about 30 to 60 MB in PostgreSQL with a GIN index, and a name search there takes a few milliseconds.
- (a) **PostgreSQL full text in each app's own database (recommended).** No new package or service: tsvector + GIN for words, `pg_trgm` (ships with PostgreSQL) for parts of names and typos, jsonb fields for photo and file facts. It matches choice 1 and stays light; one database per app already runs.
- (b) **A small search engine as one more container** (for example Meilisearch or Typesense): better typo tolerance and ranking, but a new service of 100 to 300 MB memory, one more thing to update and back up, and a central copy of the text, which choice 1 rules out unless every app gets its own engine. Needs his yes (C-13).
- (c) **An embedded engine inside each app** (SQLite FTS5 or Lucene.NET): a new package per app (C-13), a second store beside PostgreSQL, no gain over (a) at this size.
Move to (b) only if (a) is measured too slow or too poor at fuzzy matching on real data (test F5).

**Decided (13 Dec 2026):** the index is **PostgreSQL full text in each app** ("PostgreSQL in jeder App"), choice (a). Place names of photos ("Beide oder Land und Städte und ggf. Internet KI"): by default an offline list of countries and cities bundled with the app, so no position leaves the server; an optional finer lookup over the internet (a map service or the AI) is a switch, off by default, marked "positions leave the server", and a new outside service needs his yes when it is chosen.

## 9. Forgiving typos, plain words and plain sentences

His words: "search should forgive typos, somehow just good; simple words and simple sentences should give good results."

**Without the AI (always works), all inside PostgreSQL 18, which every app already runs:**
- **Words with stemming.** `german`, `english` and `indonesian` text search, so "Rechnungen" finds "Rechnung" and "invoices" finds "invoice". The person's language is tried first, then `simple`.
- **Typos.** `pg_trgm` (ships with the official image and is a trusted extension, so each app's own database user may create it in a migration; no new image) gives a trigram index on titles, names and paths. When full text finds few hits, the word is also matched by similarity: "Zanarzt" finds "Zahnarzt", "Rehcnung" finds "Rechnung".
- **Accents and umlauts.** `unaccent` (also in the image, trusted) folds "Müller" and "Muller", "café" and "cafe".
- **Ranking for one or two plain words.** A hit in the title counts most, then the line, then the text; an exact word over a stemmed one over a similar one; newer before older at equal rank; prefix matching while typing ("zahn" finds "Zahnarzt").
- **Simple sentences without the AI.** Filler words fall away (stop words), and a few plain patterns become filters by fixed rules: a year or month ("2024", "letzten Sommer", "im November"), a sum ("über 100 €"), a kind word ("Fotos", "Rechnung", "Aufgabe"). "Rechnung vom Zahnarzt" therefore already works as words.

**With the AI (when the person's AI switch is on):** in JulOS's search box a sentence like "Fotos aus Rom letzten Sommer" goes to the AI once. The AI reads `search_kinds` and turns the sentence into one `query` per app (kind `files.photo`, place = Rome, taken between June and August of last year). The person sees the result and the filters the AI chose, and can remove them. With the switch off, or the AI away, the plain word search above answers.

**Not in this step:** meaning search with embeddings (pgvector). It needs another PostgreSQL image (pgvector is not in the official one) and a model that makes embeddings for every entry. Bring it in only if the plain search and the AI's translation prove not good enough on real data.

## 10. Search by meaning (decided: plan it now)

The owner chose to plan it now ("Jetzt einplanen", 13 Dec 2026): "Urlaub" should also find "Ferien am Meer". The normal search (section 9) never waits for it and works without it.

**Database.** Every app's database image changes from `postgres:18` to **`pgvector/pgvector:1.0.0-pg18-trixie`** (PostgreSQL 18 with pgvector 1.0.0, newest on 13 Dec 2026; the official image plus one extension, so data folders stay compatible). His yes covers this switch. The base's compose template and `check-stack.sh` change with it; each app moves at its next release. The fed and live tables get `embedding vector(384)` with an HNSW index; a row without a vector is simply not in the meaning part.

**Model.** A small multilingual model that runs offline: **multilingual-e5-small** (MIT licence, 384 numbers per text, German, English and Indonesian among ~100 languages, about 120 MB as an 8-bit ONNX file). It runs with ONNX Runtime (already approved for the OCR module) and needs a tokenizer (`Microsoft.ML.Tokenizers` 3.0.0, MIT, from Microsoft: a new package, needs his yes). Estimate before measuring: ~300 to 400 MB memory while it runs, 20 to 40 ms per entry on one core, so 10,000 entries in 3 to 7 minutes. A spike measures it on this machine before anything is built (section 6, F7).

**Where it runs.** Recommended: once, in the ai app (the AI gateway), as an internal `embed` service: text in, numbers out, nothing stored there; the apps' index workers ask it at night. Ten apps each loading the model would need ten times the memory.

**When.** Only in the background: the index worker (B4) computes vectors at night or when the machine is idle, at most one core, a cap per app per night (default 20,000 entries), new and changed entries first. A query's own words are turned into numbers at search time (one call, ~30 ms); if the model is away, search answers without the meaning part.

**Ranking.** The meaning hits are mixed with the word hits (reciprocal rank fusion): a hit found both ways comes first, an exact word match never drops below a merely similar meaning.

**Tests.** F7: memory and time per 10,000 entries measured and written down; "Urlaub" finds "Ferien am Meer" in German, "holiday" finds "vacation"; with the model stopped, search still answers within its time. P-tests unchanged: vectors sit in the same rows with the same access scope, so meaning search never shows what words would not.

**Decided (13 Dec 2026, the owner; the package confirmed in the base chief chat):**
- **Both models, behind a setting** ("Beides muss ich probieren, vielleicht einstellbar oder parallel"): the local multilingual-e5-small (with `Microsoft.ML.Tokenizers` 3.0.0) and an online provider through the AI gateway. The admin chooses per instance: local, online, or both side by side to compare. Online is off by default and marked "texts (mails, files) leave the server".
- The vectors of the two models never mix: each row keeps one column per model (`embedding_local vector(384)`, `embedding_online vector(n)`), each with its own index; search uses the chosen one, or shows both lists when comparing.
- **The model runs once, in the AI gateway** ("Einmal im KI-Gateway"), as an `embed` service; nothing is stored there.
- Measure first on this machine (F7), then build.

**The gateway part (agreed with the AI chief, 13 Dec 2026; contract in the ai app's docs/GATEWAY.md).** Route `POST /api/ai/v1/embed` with the app's gateway key (connect scope `ai`), with the same checks as chat: key, app switched off, AI off, rate, budget. Body `{"texts":[...],"model":"local"|"online"}`, answer `{"model":"e5-small-int8","dims":384,"vectors":[...],"usage":{...}}`; the answer always names its model. Online is OpenAI `text-embedding-3-small` only for now (Anthropic has no embeddings), from a provider the owner marks trusted, booked like chat; local books no tokens but counts calls. Limits: 256 texts of at most 2 KB per call, body at most 1 MiB, one call per app at a time, one local inference per instance (chat is never starved), index workers 30 calls a minute. The base ships the model runner as a part; the ai app hosts it in-process. The model file is baked into the ai app's image at build time, fetched from a pinned address and checked against a pinned SHA-256, so nothing is downloaded at run time.

**Measured (13 Dec 2026, F7, this machine under load 24 to 45, so the times are high):** multilingual-e5-small, 8-bit ONNX (118 MB; the only quantized file is built for AVX512-VNNI, this CPU has AVX2 only), ONNX Runtime 1.32.0 and Microsoft.ML.Tokenizers 3.0.0 on one thread: load 0.5 s, memory 265 MB steady and 335 MB peak, 31 ms per entry one at a time, so 10,000 entries in about 5 minutes; batches of 16 were slower on one thread (padding), so the worker embeds one at a time. Tokenizer ids match the model's own. Ranking was right in all three probes ("Urlaub" ranks "Ferien am Meer" first, "Rechnung Zahnarzt" finds "Zahnarztrechnung"), but the scores sit close together (0.81 to 0.91), so meaning hits are only ranked and fused, never cut by a fixed threshold. To measure again on a quiet machine, and compare against an AVX2 quantization made from the fp32 file.
