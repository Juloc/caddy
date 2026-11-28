# Redesign of the interface (owner, from 2026-11-26)

The owner goes through the app page by page. For each page: what it has to do, what is wrong today, three clickable drafts, his choice. Nothing is built until every page is decided; then one plan, built in one go (a Sonnet 5.5 agent at medium effort).

Drafts are throw-away files outside the repository; what counts is written here.

## For every page

- **Look:** friendly Material 3 like JulOS. Tonal surfaces, no coloured stripes at the side of boxes, no rows of identical figure boxes, no axis and grid clutter. Few words, to the point.
- **Accent (changed 2026-11-28 to match the icon):** petrol `#23a6a4` on a pastel cyan-mint background; before: cyan (#00e5ff, oklch 0.844 0.146 209) as a bright fill with dark text on it; lines and icons in a darker ink of the same hue (oklch about 0.55). Today the base can only take a hue (`--accent-hue`) and gives every app the same lightness, so cyan would come out dark: see "Wishes for the base".
- **Red:** raspberry (oklch about 0.56 0.21 5) for faults. A curve or bar is one colour only: all raspberry in a fault, never green line over red area.
- **Warning:** a soft pale amber surface with strong amber for text and icons (next to cyan: amber, hue about 75), not a big orange area.
- **Buttons:** always bold text.
- **Main action:** in a glass pill at the bottom centre (`+ Route`, and `Anwenden (n)` when changes wait), on every page in the same place.
- **Navigation on the phone:** a big floating pill at the bottom (JulOS), not a full-width strip.
- **No page title** where the page speaks for itself (Übersicht has none).
- **Lines in lists and tables:** hair lines close to the background (about 7 % of the text colour), not the strong `--line`.
- **Live:** what changes on the server shows by itself (numbers, curves, rows) while the page is open and visible; nothing is polled while it is hidden (CPU budget, SCOPE rule 5). Layout never jumps: the head of a page keeps its height.
- **Events:** never as messages at the bottom. On the page they show in their tile (the new row lights up briefly); on other pages as a dot at the menu entry (a count or "!" in raspberry for faults).
- **Something not set up** (no DDNS, no blocks yet): the tile stays and says so quietly, with the way to set it up.
- **Tiles open their page** (requests → Statistik, protection → Schutz, certificates and DDNS → Domains).

## Übersicht (decided 2026-11-26: draft A)

- No title. On top one head of fixed height (88 px on wide screens): green "Läuft · angewendet 18:37 · 12 Routen · 4 Domains"; amber "3 Änderungen warten · 1 Zertifikat läuft ab" with its buttons in the same line; raspberry "Proxy antwortet nicht · seit 18:52 · letzte gute Fassung 18:37" with "Erneut prüfen" and "Zurückrollen"; for a new installation "Bereit · noch keine Route".
- Four tiles, two by two on wide screens, one column on the phone. The upper part of the tiles in one row has the same height, so their lists start on one line.
  - **Anfragen heute:** number, error rate, a curve of the day, top 3 hosts with their count. Live.
  - **Schutz:** active blocks, requests turned away today, a curve of turned-away requests, the last three blocks with reason and time left. Live; a new block slides in and lights up.
  - **Zertifikate:** count and "alle gültig", or amber with the one that runs out and its date; the next two with their end date.
  - **DDNS:** state, name and address, last check; raspberry when the provider fails.
- "Zuletzt geändert": three lines (what, when).
- The certificate warning leaves the top of every page; it lives in this head and its tile.
- Bottom pill: `+ Route`, and `Anwenden (n)` when changes wait.

## Dialogs and controls (decided 2026-11-26, for the whole app)

- No side panels. An action opens a **big centred dialog** that shows everything at once (two columns on wide screens, a sheet from below on the phone). Solid surface, never see-through. No "Mehr" expanders.
- **Controls of our own:** rounded (about 14 px), a soft shadow, a faint edge, little contrast; focus as a soft cyan ring. Selects with their own chevron (no native look), toggles of our own (light track, white knob, cyan when on). No underlined Material inputs.
- **Explanations go into the placeholder** of the field, not as a line under it. Labels are short.
- **Terms:** the usual technical words (Reverse Proxy, Redirect, Respond, Caddyfile); "Ziel" instead of "Upstream"; "Login davor" instead of "Gate"; **Aktiv / Deaktiviert** (buttons "Deaktivieren" / "Aktivieren") instead of an/aus.
- Saving a route has a checkbox **"Sofort anwenden"**, on by default; unticked, the change waits for "Anwenden (n)".
- "Aktivieren/Deaktivieren" and "Löschen" sit at the bottom left of the dialog, not as a switch in the form.

## Routen (decided 2026-11-26)

- Reiter **Routen | Verlauf** on top; next to it a search field and a segmented filter (Alle, Wartet (n), Mit Login, Deaktiviert).
- **A table as a tree, one block per domain, folding.** The domain row has only: fold chevron, name, number of routes, `+` (new route in this domain), `⋮` (Domain bearbeiten, Statistik der Domain, DNS-Einträge, Domain löschen) and a switch for the whole domain. A deactivated domain greys every row under it. No certificate and no dates in the domain row.
- **Levels:** the domain itself (its own route, or a quiet "keine eigene Route" with `+`) at the top; **subdomains one level under it**; paths of a host one more level under the host. Tree lines show how they hang together.
- Host shown as **sub** bold + `.domain` grey; the domain itself bold; `*` for all names.
- Columns: checkbox, host (with kind icon in a small tonal square), target (a redirect shows its target as a chip; hovering it lights up the target row), requests today, a statistics button (opens Statistik filtered to the host) and an edit button, the Aktiv switch.
- **Markers as symbols, not boxes:** a lock for "Login davor", a small cyan dot for "noch nicht angewendet" (text on hover), amber clock with days when the certificate runs out soon.
- Selecting rows shows a dark pill at the bottom: "n gewählt · Aktivieren · Deaktivieren · Löschen".
- On the phone: one card per domain with the rows as a list (icon, host, target, statistics, switch).
- **Route dialog:** left column Host (segmented: Subdomain / Domain selbst / Alle (*); subdomain field and domain select; the resulting address shown below in a cyan box), Pfad (empty by default, placeholder "leer = alles, oder z. B. /api"), Zertifikat (select), Login davor; right column Typ as four tiles (Reverse Proxy, Redirect, Respond, Caddyfile) and only the fields of that type (Reverse Proxy: Ziel host and port, HTTPS zum Ziel, Zertifikat des Ziels nicht prüfen, Host-Header weitergeben).
- **Anwenden** is a big dialog too: left the changes in words, a note (certificate covered or to be ordered) and the steps (Prüfen, Anwenden, Kontrolle) running visibly; right the technical JSON change.
- **Verlauf: a timeline.** Days as headings ("Heute", "Gestern", date); per apply a card on a line with a round node (green applied, amber rolled back, raspberry refused), the host or "n Änderungen", time and person, each change as one line, the reason for a failure in a quiet box, a "back to this version" icon on applied ones. **No bottom pill on the Verlauf tab.**
- **Import** of the old Caddyfile moves to Einstellungen (and is offered on an empty route page).

## Domains (decided 2026-11-26: strips with the head on top)

- One card per domain, side by side parts instead of everything under each other; the page may use more width than the usual content width (about 1320 px).
- **Head row** of each card: a ring with the days until the next certificate runs out (cyan, amber under 14 days, raspberry "!" when one has run out), the name, quiet chips (Wildcard or Einzeln, DNS or HTTP with the provider, number of routes), then buttons for statistics of the domain, edit, and `⋮`.
- **Below, three columns next to each other** (one under the other on the phone): **Zertifikate** (name, days left as a coloured mark, a check-again button on hover), **DNS-Einträge** (wider: type as a small mono chip, name, value; a symbol when the record belongs to a route or to DDNS; `+`), **DDNS** (name, address, last check; `+`). Up to five rows each, then "alle n anzeigen" opens the part in a big dialog with its full table.
- A domain without DNS provider says so in the DNS column ("Kein DNS-Anbieter · verbinden"); no DDNS says "Keiner · einrichten".
- **Dialogs:** Domain (name; Zertifikat as two choice tiles Wildcard / Einzeln; Domain selbst mit abdecken; Nachweis as two tiles DNS / HTTP; DNS-Anbieter as a dropdown with "+ Neuer Anbieter"); Löschen and Deaktivieren at the bottom left, no Aktiv switch. DNS-Eintrag (type, name with the placeholder "leer = example.com", value, TTL; on the right "Was passiert" in words: the new record, how long until it is visible everywhere, read back afterwards, undo for 24 hours; button "Schreiben").
- **DNS-Anbieter leave this page** and get **their own page in the menu** ("Anbieter"): the accounts with state (last read), "Lesen testen", "Schreiben testen", a dialog with provider, name, customer number, API key and password (placeholder "leer lassen = bleibt wie er ist"; stored encrypted, never shown again).
- **Own dropdown** everywhere: a button with the value and a chevron, the open list styled too (rounded, shadow, the chosen entry tinted with a check). This and every other control fix goes into the base so all apps get it.
- Bug to fix in the build: an open dialog stays on screen when the page changes.

## Schutz (decided 2026-11-26)

- **Head:** four quiet number boxes with a tonal icon each: Sperren aktiv, gesperrt abgelehnt (heute), über dem Tempolimit abgelehnt (heute), Vorschläge offen. No live dot, no unexplained curve.
- Under them **one explained chart:** "Abgelehnte Anfragen heute, pro Stunde", hours on the axis, a legend with two colours of one hue (raspberry strong: "gesperrt", raspberry light: "über dem Tempolimit"); hovering a bar says "09–10 Uhr: 8 gesperrt, 120 über dem Tempolimit".
- **Tabs:** Sperren (n) | Vorschläge (n) | Ereignisse | Regeln | Ausnahmen (n).
  - Sperren: table Adresse (mono), Grund, Von (Regel / Tempolimit / von Hand, with icon), Seit, Endet in (text and a thin bar of the time left), buttons "Aufheben" (tonal) and "Nie mehr" (quiet; opens a small confirm: release and add to Ausnahmen).
  - Vorschläge: one quiet line on top ("Diese Adressen haben eine Regel getroffen, die nur vorschlägt. Gesperrt ist noch nichts."), table Adresse, Regel, Was, Wann, buttons "Sperren" (strong) and "Ignorieren" (quiet).
  - Ereignisse: live table Zeit, Adresse, Was (gesperrt abgelehnt / über dem Tempolimit), Anfrage.
  - **Regeln as a table** (Regel with tonal icon, Wenn, Dann, Heute, Aktiv switch). **Every rule is a sentence**; its numbers are small fields that can be changed in place (no edit button). "Dann" is a chip: "ablehnen (429)" for the Tempolimit, "vorschlagen", or "sperren 1 Std." (raspberry). A click on the row opens the big dialog (all numbers, path or tool lists, Dann as choice "Nur vorschlagen / Sperren" with the duration, on the right who the rule hit today; Deaktivieren bottom left).
  - The rules: **Tempolimit** (more than n requests per minute, up to m at once; then refuse the excess with 429; repeat offenders are blocked briefly by the guard itself), Dauerfeuer, Fast nur Fehler, Scanner, Angriffswerkzeug.
  - Ausnahmen: table Adresse, Was, Herkunft (automatisch: server, DDNS, signed-in devices; von Hand), "Entfernen" for own ones.
- **No global "Automatisch sperren" switch any more:** each rule chooses "vorschlagen" or "sperren" with a duration. **Needs a server change** (today one switch and one duration for all rules).
- Bottom bar only on Sperren ("Adresse sperren") and Ausnahmen ("+ Ausnahme"). Dialog "Adresse sperren": address (placeholder "IPv4, IPv6 oder Netz"), reason, duration as choice buttons (15 Min. … 30 Tage); right "Was passiert" (403 until when; own addresses and front proxies are never blocked; release any time).
- **Live without jitter:** live updates change only the numbers and rows that changed; never rebuild the page under the pointer (a re-render every second made buttons wobble).
- Terms: Sperren, Aufheben, Vorschläge, Ausnahmen, Tempolimit, "gesperrt" / "über dem Tempolimit" abgelehnt.

## Colour style of the controls (decided 2026-11-26: "Sanft")

- Menu selection, selected tab, primary buttons, row buttons and the bottom bar use **one** treatment: the soft cyan surface (`--accent-soft`) with its dark text. Bright cyan only for switches that are on, the ring and charts. Quiet buttons have no surface.
- Tabs sit in a white rounded bar with a light shadow; the bottom bar is a white rounded card (radius like the tabs), not a glass pill.
- Row buttons are one small own style (34 px, radius 11, bold): tonal, strong, quiet.

## Anbieter (decided 2026-11-26: own menu entry, a table whose rows fold open)

- **Own entry in the menu**, "Anbieter" with the key icon, between Domains and Schutz (six entries; on the phone the pill's items get a little narrower).
- **A table:** fold chevron, Zugang (a small tonal letter mark, name, provider and customer number), Domains as chips, Lesen and Schreiben as state with time ("vor 2 Min.", "Login abgelehnt · vor 1 Std.", "nie getestet"), a **"Testen"** button (reads, then writes a test record and deletes it; the states change in place while it runs) and an edit button.
- **A row folds open** (several at once) to the details: left the account (provider, customer number, "API-Key gespeichert, verschlüsselt", domains), right the **last calls to the provider** with time, state and what was done ("Einträge gelesen", "DDNS geprüft", "Zertifikat: TXT gesetzt, entfernt", the error in words), and the count this week.
- **Dialog:** provider as tiles (netcup; Cloudflare and Hetzner shown as "später", not selectable), name ("Wie du ihn nennst"), customer number, API key and password (placeholder "leer lassen = bleibt wie er ist" when editing), a note that they are stored encrypted and never shown again and that saving reads once to check. Löschen bottom left, disabled with the reason while domains use the account.
- Empty page: "Noch kein DNS-Anbieter" with one line on what it is for; the bottom bar "+ Anbieter".
- Needs from the server: the list of recent provider calls per account (today the calls are not kept as a list).

## Einstellungen (decided 2026-11-26: one list, changed in the row)

- **One list of groups** under each other (like phone settings): **Für dich** (Darstellung, Anmeldung und Sicherheit, Geräte, Anmeldeverlauf), **Proxy** (Zertifikate, Login-Seite vor Routen, Statistik, Erreichbarkeit prüfen), **System** (Personen, Hub, Umzug: Import, Installation, Über Caddy). No bottom bar.
- Each row: tonal icon, name, one short line, the current value on the right.
- **No dialogs here. Simple settings are changed right in the row and saved on change:** Darstellung as a small segmented choice (System / Hell / Dunkel), Let's-Encrypt e-mail, address of this app for the login page, probe address as small fields, Statistik as "412 MB von [4 GB ▾]" plus its switch.
- **Bigger parts fold open under their row** (Anmeldung und Sicherheit, Geräte, Anmeldeverlauf, Personen, Hub, Import, Installation), with their fields there; those coming from the base get the new style in the base.
- Fields that need more than one value (certificate warning days 21 / 7, staging, public port) sit in the folded part of their row.
- **Import** (moved here from Routen): drop or paste a Caddyfile; nothing is applied; afterwards it shows which routes and domains would come and what cannot be taken over; the last import with date and count.

## Tables: one action column everywhere (owner, 2026-11-26)

The drafts showed different action cells because they were made one by one. In the build every table has the same action column: right-aligned, at most one tonal text button for the main action of the row (Testen, Aufheben, Sperren), otherwise quiet icon buttons (statistics, edit) in the same order and size; the Aktiv switch, where there is one, is the last column.

## Anmelde- und Gate-Seiten (decided 2026-11-26: a card in the middle, for every app)

- One white card in the middle (radius 28, soft shadow) on the page background; on the phone the card fills the width. **For all apps of the family: into the base**; an app sets only its name, its line ("Caddy · Proxy von example.com") and its colour.
- **Anmelden:** app mark, "Anmelden", one line; "Mit dem Hub anmelden" (neutral button) on top, "oder mit eigenem Konto", then user name, password, code (placeholders, no labels under the fields), the main button "Anmelden"; at the bottom language and light/dark as quiet text buttons.
- **Vor einer geschützten Seite:** the same, with the target in a soft cyan box ("notes.example.com · danach geht es direkt dorthin") and the button "Weiter zu notes.example.com".
- **Weiterleitung:** a round soft icon turning, "Angemeldet", "Du wirst zu notes.example.com weitergeleitet …".
- **Nicht erlaubt:** raspberry soft icon, "Hier nicht erlaubt", one sentence naming the host, buttons "Anderes Konto" and "Zu Caddy". **Link abgelaufen:** clock icon, one sentence, button "notes.example.com neu öffnen". Every other gate error says its reason in one sentence the same way.
- **Erster Start:** "Einrichten", a three-step marker, set-up code (placeholder "Einrichtungscode aus dem Log des Containers"), user name, password, then "Weiter: zweiter Faktor".
- **Buttons do not flash or change their shape when pressed** (the base's buttons round their corners differently on press today; that goes). The main button uses the soft style ("Sanft"), not bright cyan.

## Handy (decided 2026-11-26)

- **Bottom menu: one floating white pill you swipe sideways**, holding all pages (Übersicht, Routen, Domains, Anbieter, Schutz, Statistik, Einstellungen); about 68 px per item, the current page scrolls to the middle, the edges fade softly.
- **The main action sits as a bar in the middle above the menu**, like on wide screens ("+ Route", next to it "Anwenden (n)" when changes wait); pages without an action have none.
- **Filters, tabs, periods:** one row you swipe sideways, never two wrapped rows.
- **Number boxes** become a swipeable strip of small boxes, so the chart is quickly in view.
- **Tables become lists** with two lines (name with its symbols above, target or reason below, the switch or one main action on the right). Routes keep their tree: subdomains and paths indented.
- **Domains** become one compact card each: ring, name, plan, three chips to tap (Zertifikate, DNS, DDNS).
- Dialogs open as a sheet from below.
- **Nothing in the app's chrome can be selected as text** (menu, tabs, buttons, chips, row heads), above all on the phone; text that is content stays selectable where copying makes sense (addresses, hosts, values, log lines).

## The base as the shared design (owner, 2026-11-26)

- The base is the family's design and component project: **every base version contains all components**, complete and in our own style; apps take a version as a whole and keep it until they sync the next one.
- **A good PWA base** belongs to it: installable, its own icon and splash, the right theme colour per app, sensible offline behaviour (the shell loads, data says it is offline), updates without stale files.
- Each app adds only its definition (name, accent, its pages); components are never built in an app if another app could need them.

## Handy: every function, page by page (2026-11-26)

Every function of the wide screen exists on the phone; nothing is left out, only arranged differently. Checked against the drafts at 375 px; the faults seen there are listed as rules.

- **Everywhere:** no horizontal scrolling of the page itself; tables never run out of the screen (they become lists); a row's main action is reachable without a hover; tooltips (chart, markers) open on tap; dialogs are sheets from below with the buttons fixed at the bottom; the bottom menu and the action bar never cover the last row (page padding below them).
- **Übersicht:** head in one or two lines (it may grow in height on the phone only by wrapping its text, not by new content); the four tiles one under another in the order Anfragen, Schutz, Zertifikate, DDNS; their lists of three rows stay; tapping a tile opens its page.
- **Routen:** tabs Routen | Verlauf and the filter chips in one swipeable row, search as a field above; the tree as a list per domain card (domain head with ⋮ and its switch; subdomains and paths indented; lock and cyan dot as symbols); a tap on a row opens the route as a sheet with every field of the dialog (host mode, path, certificate, login, type tiles, target fields, Sofort anwenden, Deaktivieren, Löschen); statistics of a route through the sheet's head; **selecting several**: a "Auswählen" button in the domain head or a long press on a row turns on check boxes, the dark selection bar then replaces the action bar; Verlauf as the timeline, full width; Anwenden as a sheet with the changes, the steps and the JSON folded.
- **Domains:** one compact card per domain (ring, name, plan, ⋮); the chips Zertifikate / DNS / DDNS open a sheet with that part's full list and its "+"; DNS record and DDNS dialogs as sheets with "Was passiert" under the fields.
- **Anbieter:** a list of accounts (letter mark, name, state line); a tap folds the details open in place (account, last calls); "Testen" and the edit button in the folded part.
- **Schutz:** the four numbers as a swipeable strip; the chart full width with the legend under it (never squeezed next to the title); tabs as a swipeable row; Sperren and Vorschläge as two-line rows with "Aufheben" / "Sperren" on the right; Ereignisse as a calm feed; Regeln as rows with the sentence wrapped under the name, the numbers still changeable in place, the Dann chip and the switch; Ausnahmen as rows.
- **Statistik:** host picker and period in one swipeable row; the numbers as a strip; the chart full width, legend under it, tap shows the box; the lists as tabs (Hosts, Pfade, Langsamste, Clients, **Live** as a fifth tab, since there is no column beside); tapping a host filters, the chip "Nur … ×" sits at the start of the filter row.
- **Einstellungen:** the same list; controls that do not fit in the row (e-mail, address fields) move under the row's name, full width; folded parts as on wide screens.
- **Anmelden / Gate:** the card fills the width with 16 px margin; the code field opens the number keyboard.

## DNS und DDNS im Detail (decided 2026-11-26)

- **The domain card folds open in place** (chevron in its head, or a click on the head): closed it shows the three short summaries (Zertifikate, DNS-Einträge, DDNS); open it shows the full DNS table on the left and certificates and DDNS on the right. No separate page, no dialog for this.
- **DNS table:** name, type chip, value (mono), "Gehört zu" (Route or DDNS as a symbol with word), edit and delete buttons; `+` and "Verlauf" in the part's head.
- **Delete:** a dialog says what is deleted, how long until it is gone everywhere, and that it can be undone for 24 hours. **When a route or DDNS hangs on the record:** a raspberry warning naming it ("app.example.com → upstream-a:9000 hängt an diesem Eintrag …") and a **check box** "Ich weiß, dass … dann nicht mehr erreichbar ist"; the delete button stays off until it is ticked.
- **Undo in the row:** a deleted record stays in the table struck through with "gelöscht vor n Min." and a "Rückgängig" button for 24 hours; the same undo is in the history.
- **Change:** the dialog shows old and new value and the same warning when something hangs on it.
- **Unclear records are marked in their row** (amber tint, "nicht bestätigt" or "woanders geändert") with a "Klären" button: not confirmed → "Beim Anbieter nachsehen" (main), "Noch einmal schicken", "Vergessen"; changed elsewhere → both values side by side, "Den Wert vom Anbieter übernehmen" (main) or "Meinen Wert wieder schreiben".
- **History:** a "Verlauf" button in the DNS head opens the timeline of DNS changes of that domain (written, deleted with undo, not confirmed, changed elsewhere, DDNS writes).
- **DDNS dialog:** type A / AAAA as two choices, name (placeholder "z. B. home"), "Prüfen alle" as choices (1 Min., 5 Min., 15 Min., 1 Std.), "Bestehenden Eintrag übernehmen"; on the right "Erster Lauf": the address both services agree on, what would be written, and that a new address is written only after it was seen twice a minute apart. Löschen and Pausieren / Fortsetzen bottom left.

## Statistik (decided 2026-11-26: live beside)

- **Filters on top**, not in a bottom bar (the bottom bar is for actions): the period as tabs (24 Stunden, 7 Tage, 30 Tage, 90 Tage, 1 Jahr) and a **host picker with a search field** (typing filters the list; each host with its count). A chosen host shows as a removable chip "Nur app.example.com ×".
- **Four number boxes** with a tonal icon and the change against the period before: Anfragen, Seitenaufrufe, Daten, Fehler (with "95 % unter n ms").
- **Chart: a stacked area**, "Anfragen pro Stunde / pro 6 Stunden / pro Tag / pro Woche": smooth curved layers on top of each other (2xx at the bottom, then 3xx, 4xx, 5xx as thin layers), a thin line in the surface colour between layers, three faint guide lines, hours or days on the axis. Colours: 2xx **medium cyan** (about oklch 0.76 0.13 209), 3xx very light cyan, 4xx soft amber, 5xx raspberry. Not the dark petrol. A legend under the title; a click on a legend entry hides that kind. Hovering a time span lights it up and shows a dark box with the span and every kind with its number.
- **Lists in tabs** Hosts | Pfade | Langsamste | Clients: each row rank, name (mono for paths and addresses, host small and grey), number, a second figure (data, 502, "gesperrt", "du", or a "Sperren" button), and a **thin line under the name** for the share. **A click on a host (also the host of a path) filters the whole page** to that host; clicking again clears it.
- **Live beside it** (right column, sticky): a calm feed, one row per request with a colour dot for the kind of answer, method, host bold, path, time, status and address, duration; "Anhalten / Weiter" button. Rows are added at the top without rebuilding anything; filtered to the chosen host.
- A quiet reader line at the bottom (read up to, storage used of the ceiling, days of single requests kept).

## Still to go through

Nothing: every page and the technical side are decided (2026-11-26). Next: the one build plan.

## After the interface: the technical side (decided 2026-11-26)

Measured on the test stack with no page open (2026-11-26): the app 0.07 % of one core (20 ms in 30 s), 127 MB resident; Caddy about 20 MB; PostgreSQL's main process about 21 MB plus a few MB per connection. From M5: 100 requests per second cost 0.30 % of a core (0.64 % with the live log open); a backlog of one million lines 18 % of a core for 82 s; single requests take 116 MB per million rows in PostgreSQL, hour and day sums about 370 bytes a row.

1. **Logs and statistics move into DuckDB**, a column store embedded in the app (a file next to the app's data, no container, nothing running while idle, SQL as today). Everything read from the access log goes there: single requests, hour and day sums, the guard's events, the live ring stays in memory. PostgreSQL keeps settings, routes, domains, DNS, blocks, accounts and the reader's checkpoint if it must stay transactional with something there (to be decided in the plan: the checkpoint moves with the rows into DuckDB so they stay one transaction). Expected: about 10–20 MB per million requests instead of 116 MB; to be shown by measurement in the build.
   - **CODE-02 is a MUST** ("a new package is a change to this rule"): DuckDB's .NET package (`DuckDB.NET.Data`, with its native library) needs a **change of CODE-02 in the base repository** first; the reason goes into `docs/DECISIONS.md` and the base's rule text. Nothing is added here before that.
   - Retention and the ceiling stay as decided (single requests 7 days, hour sums 90 days, day sums forever, `stats.maxMegabytes`), now applied to the DuckDB file; old days are dropped whole.
2. **The app's memory goes down with frugal .NET settings:** workstation GC, `GCConserveMemory`, a heap hard limit; target below 80 MB idle. If it holds, the settings become the base's default for every app.
3. **Live pages use one stream per open, visible page that sends only changes**, fed from memory (the reader's counters and ring), never a database query per tick; closed or hidden, the stream closes.
4. **Fixed, measurable targets with a script every build passes:** idle app below 0.1 % of a core and below 80 MB; PostgreSQL below 100 MB; an open live page below 2 % of a core; the script measures and says passed or not, and the numbers go into `docs/STATE.md`.

## How it gets built (owner, 2026-11-26)

1. **One plan first**, made from this file, before any code.
2. **Components go into the base first**, in our own style, with an entry in the catalogue (KIT-02): input, own dropdown with search, toggle, big dialog / bottom sheet, tabs, tables (also as tree with folding), row buttons (tonal, strong, quiet), number box with icon, stacked bar chart with legend and hover box, live feed, the white bottom action bar, the floating navigation pill. The base gets a new version; caddy takes it with `scripts/sync-base.sh`.
3. **Each app has its own definition** (accent colour and the like) on top of the shared components, so an app is built quickly and changed easily, and every app gets component fixes with the next sync.
4. Then the pages of caddy, page by page against this file; built and changed by an agent at medium effort.

## Wishes for the base

See also `docs/IDEAS.md`. These go into the base repository (the shared design of the app family) and come back with `scripts/sync-base.sh`:

1. A bright accent per app: the app names its colour (for Caddy cyan), the base derives the fill, the text on it, the dark ink for lines and icons and the soft surfaces, keeping the contrast rules. Today an app can only set a hue.
2. Raspberry for faults and a soft amber for warnings (decided by the owner for this app; whether the other apps take them too is the base's question).
3. Bold text on every button.
4. A floating pill as bottom navigation, and a bottom pill for the main action of a page.
5. Hair lines for rows in cards.
6. CODE-02: allow DuckDB's .NET package for logs and statistics (see the technical side).
7. Buttons keep their shape and colour on press (no corner change, no flash); the main button in the soft style.
8. The controls of "Dialogs and controls" (inputs, own dropdown with a styled list, toggles, big centred dialogs). Every fix of a component goes into the base, so all apps of the family get it.

