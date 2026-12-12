# Plan: Caddy on the family pattern sheet (owner's yes of 12 December)

Base builds the parts in rounds (1 phone shell, 2 dialogs/Undo/confirm, 3 desk) and announces each tag. Caddy switches each piece only when base's part is there (C-14: no own copy of a family pattern). Faults and "confusing" findings referred to here: [USER-TEST-2026-12-12.md](USER-TEST-2026-12-12.md).

## Now (no base part needed)
- Base 2.0.0-dev.69 with the next round (calm phone bar, page title on a phone).
- Schutz from eight tabs to four (C5): Sperren (with Vorschläge), Ereignisse, Regeln (Sperrlisten and Länder as sections), Ausnahmen (with Unbekannte Anmeldungen).
- Certificates in one place (C2): the list beside Domains with a domain filter; a domain's page links to it.
- Live requests in one place (C6): on Statistik → Protokoll; "Zahlen" links there.
- A domain's page as one page with sections instead of five tabs (C11); edit always in the same place.

## After base round 1 (phone shell)
- Phone pill: four places plus "More" (Übersicht, Routen, Domains, Schutz; More: Statistik, Apps, Anbieter, Einstellungen). Round "+" for the area's main action; on a PC "+ Neu" in the page head (C7).
- Settings as one page with sections inside the normal menu (C9): personal first, then "Administration" (proxy settings, people, connections) for admins.

## After base round 2 (dialogs, Undo, confirm)
- Routes: no side panel (C1). A route's own page shows its facts (Erreichbarkeit, letzte Anfragen, Zustand) and its form; the list switch stays as the one-value edit in place with Undo.
- Few-field forms (new domain, new provider, new person, a DNS entry) as a dialog over the page they came from with a one-row foot; the route form (more than six fields) stays a page.
- Delete: a route, a DNS entry, a block, an app grant are deleted at once with Undo and the 30-day bin; a domain or provider still in use gets the small dialog that says why not. Caddy's own `DeletedRoutes` (memory, 10 minutes) goes away for base's bin.
- One save for a route (C3): "Speichern" applies at once and shows the result as a message; the review page stays for many waiting changes.

## After base round 3 (desk)
- Caddy as a window in the JulOS desk (it is `Embeddable` already); test it there.
