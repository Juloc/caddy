# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased (1.0.0)

- The shared base 2.0.1-dev.159
- Every page has one list of actions at every width, no press changes a page by script, phone messages arrive at once
- Editing opens as a window over the page, menus open at their key, plain links and flags in the statistics
- Editing opens as a window over the page, menus open at their key, plain links and flags in the statistics
- Editing, adding and deleting open as a window over the page, the dots of a domain open where they stand. The small tabs of the statistics are plain links. Visitors show the flag of their country instead of two letters.
- Domains and apps as cards that open, the log as high as the window, countries in blue in the chart of the protection
- The protection pages: the chart of refused requests with its numbers on every tab, countries as a tab of their own, blocks and events as calm tables
- The protection pages are new: on every tab one card with the refused requests as a chart and its numbers, the span beside the heading, and tabs for blocks, events, rules, countries and exceptions. Blocks and events are one line each with a search; countries are a tab of their own with a switch for every country and continent. Nothing about what is blocked or saved has changed.
- The statistics page is new: one row of choices (period, host, two switches), one card with the chart and its numbers, then the hosts beside pages, slowest requests, visitors and refused; on a phone the choices are behind the filter key
- The routes page: the name of a route has its room at every window width
- The routes page: one calm line per route with its target, whether it answers, who reaches it and its requests; on a phone two lines
- **The routes page is new.** One bar with search, domain, what to show and the switch to the history. Every route shows its target, whether it answers, who reaches it, the requests of the last 24 hours, its statistics, edit and its switch; a wide window also shows errors, certificate and type.
- You choose who reaches a route another app made; an address that is still open says so
- **You choose who reaches a route an app made.** Its page now has the two cards "Alle" and "Anmeldung nötig" and "Speichern". "Anmeldung nötig" stays for that address whatever enters it, also after a delete and after going back to an older state; "Alle" counts only for the app you chose it for and for the same target: another target gets what the app asks. Deleting the route yourself removes the choice. Until the proxy runs the sign-in, the page, the list and the message after saving say that the address is still open. The page says where the same service is still open. Opening a route that asked for a sign-in is asked first. The keys "Ausschalten" and "Löschen" show their words on a phone too.
- Pages no longer move while they load on a slow connection, and no page goes through a service worker any more; notifications stay.
- The app keeps its bar of places inside JulOS on a phone; wide windows on a computer.
- The newest shared base (2.0.1-dev.135): one look with the other apps, back leads where you came from, and a refused permission says why.
The first full release. What is new since 0.5.0, in plain words:

- **A new start page.** One line under the heading says how things are: green when all is well, amber when something waits or runs out, red when something is wrong, with the one button that helps. Under it stands a list of what needs you, and only when something does.
- The start page shows today's requests by the hour for your busiest addresses, beside it what was changed last, and four cards: requests, protection, certificates and your own address.
- The small curves on the start page name their hours. Point at one, or touch it, and it says the hour and the number.
- Blocked addresses on the start page show the flag of their country.
- The colour of the app is baby blue.
- For an AI: what opens a way from outside, changes DNS or changes the protection always asks you, also when a route is only staged. Answers that hold text of strangers (names in the log, addresses) are marked as such.
- "Errors" on the start page and in the statistics are faults of an app (5xx) only. What was turned away or not found no longer counts.
- Protected addresses: a request that sends something, or opens a socket, has to come from the address's own pages. Links, windows in the desk, programs and sign-ins that return as an address work as before; a sign-in whose answer is a form sent from another address does not.
- **Routes in levels.** Under each domain stand its hosts with the subdomain in bold, a path or a deeper host under the one it belongs to. Every route says in the same kind of tag whether its target answers. The name has the most room; a sign-in, an app it came from, a certificate that runs out soon or an apply it waits for stand quietly under it.
- **Domains at a glance.** Each domain is a card with its certificate, its numbers and its first hosts.
- **A new, calmer look, the same as in the other apps of the family.** The actions of a page are in one place: at the bottom of the page on a computer, in the top bar on a phone. Long addresses break at their dots instead of being cut. Forms of the protection pages are dialogs with "Cancel" and "Save".
- **The AI can do what you can do on a page, except give itself rights or touch secrets.** About 70 more tools: domains, DNS records (stage, preview, apply, undo), dynamic DNS jobs, blocks and the lists of addresses that are never blocked, sign-ins, the protection rules, block lists and countries, the limiter, the certificate check, DNS provider tests, and switching an app's access off or deleting it. Each change waits for your button in JulOS; what deletes, discards, applies to the live proxy or lets more addresses through is marked dangerous. Never a tool: DNS provider keys, making or widening an app's access (or switching it on), a new app key, and the sign-in ticket of the gate. The four route tools (add, change, switch, remove a route) are main tools now, and `apply_staged`, `rollback_to_last_good` and `discard_staged` are dangerous. Reads that change nothing are marked as reads.
- **The AI asks you before it opens a second way to a protected app.** A route without a sign-in that would lead to the same app (same address and port) as a route with a sign-in or an access group now goes through the approved apply, like a change beside a protected host.
- **More DNS providers: Cloudflare, deSEC, Hetzner and IONOS, besides netcup.** You choose the kind per provider account (page Providers, "Provider"); the four new kinds need one API token instead of a customer number, key and password. Records, the DNS pages, DDNS and the two tests (read, write) work the same with each. The README lists what token each needs, and how to use the app with no provider at all (one `*` record at your registrar) or with Strato, which has no DNS API. Not tried against real accounts. Migration 035.
- **Certificates by DNS for every provider but Netcup are asked for through the app.** When a domain proves itself by DNS with a provider other than Netcup, the proxy no longer holds that provider's keys: it asks Caddy's app, which sets and removes the challenge record with the keys it already keeps. Each provider is therefore written once, and its keys are no longer copied into the folder the proxy reads. The proxy and the app share one token for this, made new at every start of the app; the door answers only the proxy, only for the challenge record of a name the proxy gets a certificate for, and at most 120 times an hour. Netcup is unchanged. The first apply after the update adds a closed address (/api/acme, answered 404 on every public host) to the proxy configuration of every setup, Netcup included, and changes the certificate setting of a domain that uses such a provider.
- The page of an app shows the heading "Last calls of the app" once, not twice.
- **Caddy can be connected to the AI of JulOS.** Caddy offers the right "tools" to the hub, so after you connect it once, the AI can read Caddy and prepare route changes; anything near a sign-in still asks you first.
- The widget "Proxy status" in its wide size names the certificate that runs out first and its days left (and how many more), instead of only counting them.
- Saving the keys of a DNS provider never sends you to another page to confirm: the button "Save" is the confirmation, and a save without it asks "Really?" on the same page with everything you typed kept.
- **A fresh server can be set up from JulOS.** JulOS hands Caddy a domain once (a wildcard with a DNS provider, or up to ten single names), and Caddy makes the provider, the domain and the first routes, gets the certificates and reports how far each name is (its address in DNS, its certificate, its route). The key that does this may do nothing else, only once and only while there is no domain; afterwards it is an installation key on that domain. Two new variables for the first start: `CADDY_BOOT_UPSTREAM` (until there is a domain, a visit by IP address leads to JulOS's page, over https with a certificate of the internal issuer) and `CADDY_ACME_ISSUER=internal`; `CADDY_BOOT_ROUTES` makes names such as `julos.local` as your own routes at the first start; `CADDY_DNS_CHECK=off` is for tests. Migration 034.
- **A friendly wait page while an app updates.** The Docker app (or another app of the family) can switch a wait page on for a host before it updates the app behind it: a visitor whose request the app cannot answer sees "Update läuft, gleich wieder da." (answer 503, tries again by itself every 10 seconds, no app name) instead of an error; an app that still answers is never hidden. The page can link "Details" to a progress page on one of your own hosts. It ends by itself after at most 30 minutes. A key may set it on its own hosts; an installer key also on any host of its domains, routes you made by hand included. Migration 032.
- Docker network gateway addresses take effect without a manual step: every apply (yours, an app's, the block lists', the wait page's) uses the gateways found now, and after a start the running configuration is brought up to date once ("Gateway addresses updated" in the history). A gateway address on your list of own addresses or on the never-block list is ignored and cannot be saved there ("This is a Docker network gateway; it can never count as home."); the exceptions page marks such an entry. Migration 033.
- The preview of an apply and the apply itself now read the same settings: "Apply" no longer fails with "changed since the preview" and the preview no longer shows your own addresses as removed.
- An app's address that would lead to the same target as a route with a sign-in is refused (`gated_target`); a move of a protected route has to stay protected.
- The home-network rule no longer counts Docker network gateway addresses as home, and the country rule no longer skips them. The app finds the gateways of its own Docker networks itself; the exceptions page of Protection shows them and takes more ("Docker network gateways"). The stack file publishes ports 80 and 443 on IPv4 only.
- **The AI asks you before it changes a host with a sign-in.** When the AI's route tools would change a host that has a sign-in or an access group (a new path beside it, switching the sign-in off, taking a group away, deleting it), the apply, and going back to the last good state, are separate tools that you approve each time, with the changes and the hosts shown first. Changes at other hosts apply as before.
- **The Docker app can take over a route you made by hand** (only an app with an installer grant, and only when it asks for it with `adopt`). It may take a route that leads to the same place it would build anyway, or one the Docker app says is the same container as its address (`same_as`, only for the app's plain name; the route then leads to the container), or one whose target has not answered for 24 hours. It never takes a route of another app, a home-only or custom route, one with a path from abroad, a switched-off one, or a sign-in route it would open. The change is in the history as "Taken over by <app>" and you can go back to the revision before it. Otherwise it is told clearly who holds the name (`held_by_hand`, `held_by_app`).
- **The Docker app can move an app's address without hitting the limits.** The new address is made first and the old one removed after; that move no longer counts against "Routes at once" or "New names a day" (it still counts as one change). A new installer connection gets 100 routes and 30 new names a day; one made earlier with the old 5 and 5 is raised to that by an update, and a number you set yourself stays. The page of an app now says "Routes: 5 of 100", "New names today: 1 of 30" and "Changes today: 3 of 60".
- **Caddy tells you when something is wrong.** A target that has not answered for 5 minutes and a certificate that is expired or has fewer than 14 days left reach every administrator in the bell and on the phone, and JulOS collects them; one warning per outage, one "answers again", a certificate at most once a day. A new widget "Proxy status" (small, wide, large) shows the same for the desk.
- Routes: one path of a route can be reachable from abroad, for a signed webhook such as a deploy hook (advanced fold, "Reachable from abroad"). Only a POST to exactly that path skips the country rule; the block list still applies. The route page shows it with a tag, the apply preview names it, and Protection says how many paths there are. Migration 029.
- Routes: a route can be marked "Reachable from every country" (advanced fold): the country rule does not apply to its host, for example so search engines can read it; the block list still applies. Not for a home-network route.
- Routes: a redirect target no longer breaks inside a word or a {placeholder} (it breaks after a slash, dot, question mark or ampersand, or before a placeholder).
- Routes: the list shows a state only when it tells something ("Off" or "Waiting"); a route that is on and applied shows no green "Active" beside "does not answer". The route's own page still shows the state.
- Base 2.0.1-dev.13: the "A new version is ready" note is gone; a new version arrives by itself at the next page load (base decision 742).
- Base 2.0.1-dev.12: a phone row button with a plain word keeps its padding (base decision 741); Caddy's own override in Protection.css is gone.
- **A new look and a phone-friendly app.** Quieter pages, a menu at the side (a short bar with "More" on the phone), sign-in in two steps, light and dark, German and English.
- **Routes show whether the service answers.** A dot and a short text per route ("answers, 12 ms", "does not answer, since 14 min."), a filter for services that are down, and a note on the overview.
- **Routes in one view.** A list that stays readable on every screen, search that also finds the target, a side panel with the last requests of a host, switched-off routes in grey, and "Undo" after deleting a route you made by hand.
- **Addresses for installed apps.** Apps you install can ask for their own address on the domain you choose; routes can be limited to your home network.
- **Protection in four tabs.** Blocks (with suggestions), Events, Rules (with block lists and countries) and Exceptions (with unknown sign-ins). Your own addresses are never blocked.
- **A domain is one page.** DNS records, certificates, DDNS and routes are sections of one page, and all certificates have a page of their own with days left and a check button.
- **Settings are one page.** Yours first, then the administration; small forms open as a dialog over the page.
- **The proxy's own log.** Errors, certificate orders and configuration changes show live in the statistics, with search, pause and download. Live requests show your local time.
- **Clearer messages.** A wrong name says what is allowed, a domain or provider still in use says so before you try to delete it, and the history names every change in words.
- **When updating:** nothing to do. Choose the domain for proposed app addresses once in the settings.

## Unreleased (1.0.0-dev.3)

- **Statistics read smaller pieces**: a backlog is read 1 MiB at a time (was 2 MiB) and a piece that runs the statistics out of memory is halved on the next round.
- **Base copy 2.0.1-dev.7**: the live rows follow base's feed (the time of a row is written by base in the reader's zone); the three red tests of `dev` are fixed in the tests.
- **Layout pass (phone)**: a route's second line wraps instead of cutting its parts to a few letters; the block lists are one compact row each; Remove, Mine and Block keep their padding; the exempt line reads like the other notes. Statistics keeps every row on a phone (hiding rows with no way to open them would lose data).
- **Routes table (wide)**: the health text and a redirect's target wrap instead of ending in dots; the State column is narrower.
- **A route has one view**: a click on a route opens its page with its facts (Erreichbarkeit, Zustand, letzte Anfragen) on top and the form below; the side panel is gone.
- **One "Speichern" for a route**: it saves and applies at once and shows the result as a message; "Prüfen und anwenden" stays for many waiting changes.
- **Delete without a question, with "Rückgängig"**: a route (also several chosen ones), an app (its key works again), a DNS record without a route (taken off the list of changes) and a release of a block; routes and apps stay 30 days in the bin.
- **The apply pages build the proxy document once per state**: the plan, the live part and the expected digest of the same data no longer each go over every route (PERF-01); what is shown and applied is the same text as before.
- **Statistics: the live requests show your local time**, like the proxy log beside them (they showed UTC).
- **Deleting a domain or a DNS provider that is still in use** now says so at once ("3 Routen nutzen diese Domain noch"), links the routes and has no delete button, instead of asking and refusing afterwards.
- **Wrong names say what is allowed**: subdomain, target host, domain name, path, redirect target and extra wildcards no longer only say "Das ist nicht gültig."
- **Phone and tablet polish**: hints under switches wrap instead of ending in "…"; the certificate pill in a domain card is short ("unter 1 Tag") and never cut; Domains and Zertifikate have the same head; the proxy settings end in a normal "Speichern" row that never covers a field; a domain and an app show their name as the heading; tab and chip rows that swipe show a soft edge and open at the chosen tab; the three country choices stand in one row; the certificate list shows the last check and the last attempt at tablet width.

- **Routes list**: a route that is switched off (or of a switched-off domain) shows "aus" in grey instead of a red "antwortet nicht"; the target is readable at every width (access, origin and certificate columns show only on a very wide table, the state from 1000 px, the health from 800 px) and the table head no longer garbles at tablet width; the switch and the host link of a route have a 44 px touch area on a phone.
- **Routes list search** also finds the target (`192.0.2.5`, `app-server:8080`) and the redirect target.
- **Delete a route**: the message afterwards has "Rückgängig" (kept 30 days in the bin).
- **New route**: an empty subdomain with "Subdomain" chosen says "Bitte ausfüllen" at the field instead of saving the domain itself; "Zertifikat des Ziels nicht prüfen" shows only when HTTPS to the target is on.
- **Changes and step back** name every field in words ("Herkunft geändert" instead of "madeBy"); the history button reads "Zu diesem Stand zurück".
- **Protection has four tabs** instead of eight: Sperren (with Vorschläge under the blocks), Ereignisse, Regeln (the rules, then Sperrlisten and Länder as sections of the same page) and Ausnahmen (with Unbekannte Anmeldungen under the list). The old addresses lead to the section.
- **Certificates in one place**: the list beside Domains has a domain filter; a domain's page has a line with its certificate and a button to the list, filtered to that domain (no second copy).
- **Live requests in one place**: Statistik, Protokoll, chip "Anfragen". "Zahlen" has a button "Live-Anfragen" in its head that leads there.
- **A domain is one page with sections** (DNS-Einträge, Zertifikate, DDNS, Routen) instead of four tabs; the pencil for editing is always in the head and each section has its own add button. The old tab addresses lead to the section. The extra wildcards are changed only in the domain's edit form.
- **Domain cards on a phone**: the three figures (certificate, routes, DDNS) are rows, so the certificate pill and its date are never cut.
- **Phone menu**: the pill shows Übersicht, Routen, Domains, Schutz; Statistik, Apps and Anbieter are under "Mehr".
- **Settings** are one page: your own first, then "Administration" (proxy settings, people, connections, installation). New domain, new provider, new DNS entry and new DDNS job open as a dialog over the page.

## Unreleased (1.0.0-dev.2)

- **Routes show whether their target answers.** Every proxy route has a dot and a short text ("antwortet · 12 ms", "antwortet nicht · seit 14 Min."), in the list, on the phone and in the side panel (with the last ten requests of the host). Caddy checks every minute with a plain connection to the target and also reads the access log, so a service on a network the app cannot reach is not wrongly shown as down. A filter "Ziel antwortet nicht" appears when a target does not answer, and the overview says so in its head. With the side panel open the list keeps only the host, the state and the switch, so nothing is squeezed.
- **All certificates on one page** (a tab beside Domains): days left, valid until, issuer, domain, last check with its error, and "Jetzt prüfen". The overview's "Certificates" button leads there.
- **Caddy can be opened in a window of the JulOS desk** (only by the connected hub).
- Dev builds (`v1.0.0-dev.N` tags) are published as images too.

## 1.0.0-dev.1 (running on the server since 2026-12-08)

- **The proxy's own log.** The proxy now writes its errors, its certificate orders and its configuration changes to a file of its own, and the statistics have a tab "Protokoll" that shows them live (with search, pause and download) next to the live requests. After an update the overview says when the proxy still runs the older form of the configuration; "Apply" takes it over (no route changes). Saving new DNS provider keys is one press of the button: the extra page "Confirm it is you" is gone.

- **The new look of the app family.** A text menu at the side, a quieter page in graphite instead of petrol, without the wave in the background; sign-in in two steps (password, then code).

- **Addresses for installed apps.** The Docker app can be connected as an "Installation" (Apps, new): it asks for a proposed address for each app it installs (the app's id on the domain you choose in Settings > Proxy > "Adressen für neue Apps", `todo-2` and so on when it is taken), makes the route with the service it installs and removes it again on uninstall. A route can be limited to the home network (private addresses and your own addresses from Protection): everyone else gets a short 403 before anything else. Such routes show "Heimnetz" in the list and have their own filter; the list is dense on wide screens, without divider lines. Everything an installation makes has the normal protection, and you can still only switch its routes off or delete them. **When updating:** nothing to do; choose the domain for proposals once.

- **Your own addresses.** A fixed list of your own addresses (Protection, tab "Unbekannte Anmeldungen") is never blocked and never slowed, like the exceptions. Addresses learned from your signed-in sessions are now only never slowed: they can be blocked. The new tab lists sign-ins to Caddy and through the gate from addresses that are not on your list, with a hint when one looks like your network, and two buttons per row: Mine (adds it to the list) and Block. Nothing is blocked by itself.

## 0.5.0 (2026-12-04)

- **Route tools for the owner's AI** (`docs/ROUTE-TOOLS.md`): stage a route (create, change, switch, delete), preview, apply and roll back, as tools. A tool never changes a locked host (setting `proxy.lockedHosts`: the ways the owner reaches the server) and a tool's apply is refused when one would differ; after the load the locked hosts are watched for a minute and the apply rolls itself back when one stays down. **When updating:** fill in "Gesperrte Hosts" on the proxy settings page before the AI's first use.

## 0.4.1 (2026-12-03)

- Base 1.3.1, with the password eye, Copy and Download of the recovery codes, and the big code field back.

## 0.4.0 (2026-12-03)

Caddy moves to base 1.3.0 with the new look (no lines, soft shadows, one colour), and every page is a server page that works without script. Newest first.

- **Base 1.3.0 in: the airy look.** Pages keep their layout; the base's look has no lines, soft shadows and one colour. Renames in Caddy's own CSS (`.btn.go`, `.ct`, `.trio.n4`); `Texts/tools.en.txt` describes the 37 tools for the base's tool door.
- **Base 1.2.0 in (2026-12-02).** Every service of the areas User and Admin is marked for the AI's tool door: 37 are `[Tool]` (plain reads, ten of them main), 83 are `[NoTool]` with a reason; the dangers are declared (deletes, applies, blocks, trusts, app grants: `Dangerous`). Saving DNS provider keys now runs again by itself after the confirmation (one press).
- **New: what was refused, and by which rule.** Every refusal of the proxy now says which rule refused (the answer carries `X-Caddy-Refused`: `rate`, `block`, `list` or `country`; the access log keeps it). Protection: the chart of refused requests has four layers (over the rate limit, blocked addresses, block lists, countries), "Refused: blocked" counts the lists and the countries too, and the tabs "Block lists" and "Countries" show how many requests each list and each country refused in the chosen span (today, 7, 30, 90 days); the numbers start when the proxy runs the new configuration. Statistics: "Blocked" is a type of its own in the chart (taken out of the client errors and out of the error rate), and the new switch "Blockierte ausblenden" takes them out of the numbers and the lists, like "Meine Zugriffe ausblenden"; blocked requests are told apart from the day of the update on. The marker is removed from every upstream's answer, and the overview's "refused today" counts the same refusals as Protection. The statistics file changes its shape once in place (migration of the file, no data lost); migration 024 adds the table of counts.
- **Every page is a server page** and works without script: the overview (head, tiles, changes, live regions that follow a stream), routes (grouped list, route form, bulk, history, apply preview and result), domains (list, form, the DNS tab with staged changes, certificates, DDNS, routes), providers, apps and the gate's pages (`/gate/<packed>`, `/gate-denied/<code>`), protection (seven tabs, block lists and countries), statistics (filters in the address, the part with the numbers, the live log), the person's settings and the proxy's own settings in cards. The 0.x pages, scripts, texts and styles are removed.
- **Breaking, addresses:** the JSON addresses of 0.x that only Caddy's own pages called are gone; those that scripts or other apps call stay (`/api/proxy/*`, `/api/revisions*`, `/api/dns/{id}/*`, `/api/routes/{id}`, `/api/blocks`, `/api/shield*`, `/api/stats/*`, `/api/ddns-jobs`, the gate's and the apps' doors). The sign-in is the base's pages (`/sign-in`, `/setup`); the gate's page for a protected host is `/gate/<packed>`.
- **Changed, settings:** every setting has one place; the limiter, the rules and the block lists are set on the Protection pages, not on the proxy's settings page.
- **Changed, the last round:** the gate's pages use the base's door card, and the sign-in card of a gate visit says "Afterwards you go on to {host}" (the host is the one the server checked); the statistics choose their span with the base's chooser (`?span=24h|7d|30d|90d|1y|all` replaces `?period=`, `365d` is `1y`) and show the change against the period before in the base's number boxes; the menu's badges (certificates, DDNS, blocks) show on every page; on a phone the main action of a row stays (release a block, pause or resume a job, remove an exception) and a DNS record that can be changed leads to its edit page; a proxy setting that is a list takes one value to a line (a comma or a space no longer separates); the country rule's boxes are checked against what the form offered; the protection rules' switches are posted to `/protection/rules/<name>/active`; a custom route's refused setting (`custom.key`) now says so in words.
- **Fixed, German interface:** the reason of a revision that an app asked for ("asked for by pages: …", in the history of the routes, the overview's "last changed" and the revision's page) and the text of the block lists' own apply are now said in the reader's language; revisions stored before keep working (the old English sentences are recognised). The overview's list of blocks says the rule of an automatic block and "From the statistics" in the reader's language too (as the protection page already did).
- **Fixed:** the tip of an hour in Protection's chart reads "00–01 Uhr" in German and "00–01 h" in English again (base 1.0.1 translates a point's title).
- **Removed:** the import of the old app's database (it ran once, on the day of the switch; its migration stays).
- **Fixed, look and wording (review of the walkthrough pictures):** on a phone the routes keep their buttons and marks in view (a long domain ends in an ellipsis, the marks stand on the line under the name), the domains list and the apps list do the same, and an empty tile of the overview is only as tall as its sentence; the Protection tile's big number is what was refused today, with the active blocks named beside it; "Release" and "Test" are no longer tick marks, "Never block again" has its own icon and a fixed place so "Release" lines up; the attack-tool rule's switch is labelled "Use this rule"; the note "any free name" shows only with that choice; the page of an apply has the title of the history ("3 changes", "Back to an earlier state") and its steps say which failed and which were not reached, and a failure is said once; DDNS rows, exceptions, the key dialog and the DDNS dialog read cleanly on a phone; the lock of a route stays beside its "Active" pill; the history of DNS changes follows time; a block started from a suggestion is filled in with the rule's sentence in the reader's language; the gate's refusal pages have a heading and an action of their own; one word for switching off ("Switch off", "Ausschalten") and one for routes that need a sign-in ("Sign-in required", "Anmeldung nötig").
- **Fixed:** the overview's DDNS tile no longer says "Up to date" on a red tile (its headline is the state of the first job in trouble).
- **For updaters:** the move was not tried against a copy of the live database, a real proxy, provider or certificate. Read [docs/migration-1.0.md](docs/migration-1.0.md) ("Not checked") and keep a backup before you update.
- **The look of base 1.1.0 (lavender crisp, the pill)** comes with the sync; Caddy keeps its petrol accent `#23a6a4` and its raspberry for faults. The head of the overview no longer paints its main button as a filled colour (the base's main button is a soft tint now): it takes the ink of the head.
- **Changed, confirmations:** a question that is not a delete says so with its own icon (switch off an app: cross; reload the proxy: refresh; block an address from the statistics: shield); a delete shows the bin as before (the base's `Confirm` has no icon unless it is named).
- **Changed, charts:** the legend of a chart hides or shows a layer (base 1.1.0, with script); the block lists in Protection's chart and "Blocked" in the statistics are the base's quiet grey (`neutral`), the countries keep their colour.
- **Changed, the proxy's settings:** the empty fields of the proxy's address, the admin socket, the secret folder and this app's address as the proxy reaches it show their default as a placeholder.
- **Declared, page budgets:** base 1.0.2 counts every database connection of a request, so the pages that call the stores' own connections (apply, the lists and the countries, a domain's DNS records, the guard's state, the gate's ticket) declare a `[Budget(Trips = ...)]` with the reason, until the stores move to one connection.
- **Removed:** the stopgap CSS for the head of a table group (the base gives the name the room) and for a notice with a button.
- Routes: the dialog has a separate "Zugang" section (everyone or sign-in required) and one save button that saves and applies, with "Nur speichern" next to it; disable and delete carry icons; a route opens in a new tab ("Öffnen"), host and target are links.
- Overview: says when the proxy runs empty although a state is live (e.g. a new proxy container without its saved state) and offers to load that state again.
- Schutz: an address can be blocked for ever ("Für immer"); such a block shows "unbefristet" and lasts until it is released.
- **Fix:** an address in Ausnahmen and the owner's signed-in devices are never slowed by the rate limiter any more (before, only the list in the settings was; the owner was stopped while using JulOS). Needs the new proxy image too.
- Schutz: a choice of the span on top, like Statistik (today, 7, 30 or 90 days): the two numbers of refused requests and the chart follow it, per hour for today and per day for a span; the lists keep showing now.
- Security: saving new keys of a DNS provider needs the person to confirm it is them in the last five minutes (AUTH-15 of base 0.4.7).
- Base 0.4.7: on a phone, disable and delete keep icon and name; an opened save button shows "Nur speichern" as a full button above it; Caddy's own icon everywhere; routes as blocks; times of day from the base; the health check costs almost no CPU (bash over /dev/tcp instead of starting a runtime); memory goes back after a sign-in.
- Base 0.4.8: the curves of the overview and the bars of Apps, Statistik and Schutz are the base's `spark()` and `meter()` (screen readers now hear the bars' values).
- Versions kept current (OPS-07 of base 0.4.11, looked up live): Caddy 2.11.4 → 2.11.9, Go 1.25 → 1.27 and Alpine 3.22 → 3.24 for the proxy image, Npgsql 10.0.4, JsonWebTokens 8.23.0.
- Fixes from the rule audit: every server error code has a text in both languages, no code reads the system clock directly, the gate answers unknown requests with a code.

## 0.3.0 (2026-11-28)

- **Breaking, stack:** minimal Compose files (OPS-02 of base 0.4.3). The app service is `caddy-app`; the app and the proxy share one volume mounted at `/run/caddy` (`admin/`, `secrets/`, `logs/`, `guard/`) instead of four; the two images set user, folders, capability, health check and start command themselves; production has three services and four volumes (`data`, `db`, `caddy`, `shared`) with the database password fixed in the file. Images of 0.2.0 do not fit the new file: set the tags to the next release. Moving an installation: `docs/MIGRATE-STACK.md`.
- Protection: block lists (Spamhaus DROP, FireHOL Level 1; fetched daily and put into use by themselves from the live state) and country rules (DB-IP data; block or allow only chosen countries and continents; at most 100,000 networks), with flags next to addresses. Page: Schutz, tab "Listen & Länder".
- Milestone 8, part 1: every page uses the full width; a domain has a page of its own with tabs (DNS records, DDNS and more) instead of a fold-out row; statistics show the host with each path and hide your own requests by default ("Meine Zugriffe ausblenden").
- Look: a petrol accent and a pastel background in the style of Caddy's new icon (the icon itself shows once base 0.4.5 serves an app's own icon file). Base 0.4.4; faults stay raspberry.
- Fixes: the DDNS loop reads its next due time (it fell back to 30 s every round); DDNS names `*` and `*.sub`; the statistics reader takes half a batch after a memory error instead of failing on the same piece for ever.
- README with demo screenshots.

## 0.2.0 (2026-11-27)

- Milestone 7: apps of the family ask for their own routes. The owner connects an app on the new page "Apps" (domains, names, public or protected, limits, a key shown once); the app calls `/api/apps/v1` on the internal network; its routes are applied from the live state only, never with the owner's unapplied work, and show as "von <app>" in Routen. Independent security review, its 17 findings fixed.
- Domains: "Weitere Wildcards" (*.X.<domain>) on a wildcard domain, routes like `preview.pages` covered by them.
- DDNS can keep a wildcard record (`*`) on the address; a domain inside another domain's zone says so instead of failing.

## 0.1.3 (2026-11-27)

- Proxy routes keep open WebSockets and streams for up to an hour after an apply (`stream_close_delay`); before, every apply cut all terminals and remote desktops going through the proxy.

## 0.1.2 (2026-11-27)

- Overview: no stray "null" when the head has no button.
- Import: the notes on protected routes and access groups say what happens now (protected routes arrive with "Needs sign-in", switched off).

## 0.1.1 (2026-11-27)

- Netcup: the DNS challenge waits 10 minutes for the TXT record and checks for up to 15 (Caddy's default 2 minutes failed every certificate order on the real installation).

## 0.1.0 (2026-11-27)

- Made from base 0.2.1 with `new-app.sh`.
- Statistics live in a DuckDB file (`stats.duckdb` in the data folder) instead of PostgreSQL; the old rows are moved at the first start (migration 017 drops the old tables).
- Live streams that send only changes: `/api/live/overview`, `/api/live/protection`, `/api/live/stats`.

