# Plan: the parts the apps wait for (13 Dec 2026)

The owner forbade stopgaps (CODE-07, decision 574): apps report what base lacks, base builds it properly and with priority. Fourteen apps sent their lists (collected in the coordinator's handover/base-asks.md). This plan orders them. A wave becomes a dev tag only after the full check with walkthrough is green; nothing is tagged to have a tag out.

Rules for every slice: one builder per slice on its own branch, fixed decision numbers, `tools/check.sh --quick` only (it starts the database; "skipped" counts as not run), no new packages, no own cryptography, no stopgaps. A new look element is built from the app's current markup only when the owner has already seen it in that app; an element nobody has drawn yet needs a mockup the owner approves first.

## Already there (apps switch now)

Icons reply/reply-all/forward/send/paperclip/draft (dev.2), `ServiceInfo.Transient` (dev.2), `IPersonDeleting` (dev.2), `FileSaver.SaveAsync` (dev.2), `ServiceInfo.NoUndo` and the AI tools switch (dev.3), `Base.Ocr` (dev.3), CONTRACT §4 shared rows (dev.3), dialog foot links (dev.3), `Ic.Calendar`, `ToolbarChip` text key, Toolbar search with counted chips, `TerminalScreen`, `PageAttribute.StyleNonce`, top-layer row menus (dev.2).

## Wave A, server parts several apps wait for (dev.4)

- **A1 public outbound guard** (dev, rechner 5, mail 1, gehalt 4): the internal guard of `HubDirectory` becomes one public part: a guarded `SocketsHttpHandler` factory (option: private networks allowed) and a guarded `ConnectAsync(host, port)` for typed servers (TLS ports, no literals or local names, every resolved address checked at connect). `HubDirectory` uses it.
- **A2 small public parts**: `ToolArgs.Fingerprint` public (julos); reading a person's hub `sub` and the hub connection's address (rechner 6, 7); `OutsideStore` removes a client (todo 5); `RowSecret` over `SecretBox` (gehalt 2); a text fold helper (NFKC-like folding that works under InvariantGlobalization: full-width, ligatures, composed accents; kata 2); `ISqlRead` shared by `SqlScope` and `SqlTx` (caddy 10); `Bin` on an owner key (todo 3); OCR idle release (receipts).
- **A3 answers and hooks** (school-notes 1.0 waits for 1 and 3): a guarded file answer for raw doors (bytes, type, name, no-store, nosniff, the permission) and a streamed-file result (school-notes 3, finance 5, 6); `PageResult.HandBack(scheme, host, query)` with the scheme named once in `BaseAppOptions` (school-notes 1); a veto before a person is deleted on `IPersonDeleting` (409, fail closed, every path; school-notes 2).

## Wave B, options on existing parts and faults (dev.4 or dev.5)

- **B1**: Card `Id`, LinkButton `Mini`, a pressed toggle chip for GET forms, time-rail minimum height (calendar); `ConfirmDialog.TitleValues` (docker-app 1); remote's six icons (keyboard, terminal, volume, clipboard, zoom in, zoom out); caddy 3 (sheet foot at 375) and caddy 9 (`<b-swipe>` on `.swipe`) checked and fixed.
- **B2**: LiveFeed time in the viewer's zone and Words in a FeedItem (caddy 2, 6); a rich TableGroup title (todo 4); DayList rows without selection (finance 2); FoldCard head with sums (finance 9); pages B-01 (titles wrap), B-03 (the "+" never covers content), B-06 (the new-version note covers nothing, can be closed); chart palette for two and stacked series and the update-list dot in the accent (rechner 9, 11).

## Wave C, bigger server parts (dev.5 and on)

Job queue with leases, backoff and a fence, plus a system caller so a worker can run a service (receipts 2, gehalt 6, rechner 8); web share target (receipts 3); bin snapshots for shared admin tables with conflict answers (caddy 1); app audit table (gehalt 1, finance); step-up "this once" (finance 7); share links and thumbnails by path (files 1, 2); a sandboxed frame for outside HTML (mail 2); the Jularr parts (own schema, props inside base/, backup before migrations, importing old password hashes, device pairing); the Paperless reader (gehalt 5).

## Wave D, new look elements (after a mockup or from the app's markup)

From the app's markup: calendar's all-day row, agenda list, month and week on a phone; caddy's page section, status dot, link list, strips; rechner's tiles and machine bar; docker-app's dense table, fold-open grid, column widths, busy button, list rows; files' full-window page (also remote 2), calm phone bar, page items in the bar's menu; todo's post-and-swap and bottom sheet; kata's speak button (blocks Kata 0.1); finance's chart extras, tree picker, job panel.
Need a mockup first: nas wake dialog with progress (blocks the NAS release) and the weekly time-window editor, calendar's date field in the app's language, mail's approval card (mockup in mail, not approved), the AI chat part (thread, composer, Markdown), docker-app's code editor and diff view.

## For the owner

- OPS-01: the docker app runs as root by his choice (docker-app decision 140); does OPS-01 name this exception?
- Mail 7: an approved dangerous tool needs a fresh second factor per call (ToolGate); with "the button is the confirmation", should one passkey press on a card (or a group card) cover its calls?
- Jularr 6: built browser code (video player, PDF reader, emulator) against CODE-06.
- Kata's learning module stays Kata's own subject until a second app needs it.
