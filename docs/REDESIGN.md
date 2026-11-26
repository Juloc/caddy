# Redesign of the interface (owner, from 2026-11-26)

The owner goes through the app page by page. For each page: what it has to do, what is wrong today, three clickable drafts, his choice. Nothing is built until every page is decided; then one plan, built in one go (a Sonnet 5.5 agent at medium effort).

Drafts are throw-away files outside the repository; what counts is written here.

## For every page

- **Look:** friendly Material 3 like JulOS. Tonal surfaces, no coloured stripes at the side of boxes, no rows of identical figure boxes, no axis and grid clutter. Few words, to the point.
- **Accent:** cyan (#00e5ff, oklch 0.844 0.146 209) as a bright fill with dark text on it; lines and icons in a darker ink of the same hue (oklch about 0.55). Today the base can only take a hue (`--accent-hue`) and gives every app the same lightness, so cyan would come out dark: see "Wishes for the base".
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

## Wishes for the base

See also `docs/IDEAS.md`. These go into the base repository (the shared design of the app family) and come back with `scripts/sync-base.sh`:

1. A bright accent per app: the app names its colour (for Caddy cyan), the base derives the fill, the text on it, the dark ink for lines and icons and the soft surfaces, keeping the contrast rules. Today an app can only set a hue.
2. Raspberry for faults and a soft amber for warnings (decided by the owner for this app; whether the other apps take them too is the base's question).
3. Bold text on every button.
4. A floating pill as bottom navigation, and a bottom pill for the main action of a page.
5. Hair lines for rows in cards.

## Pages still to decide

Routen (with apply and history), Domains (certificates, DNS records, DDNS), Schutz (blocks, rules, own addresses, gate), Statistik (built once, owner found it ugly; goes through again), Einstellungen, sign-in and gate pages, import.
