# The family's patterns (agreed with the owner, 12 December 2026)

One way for each kind of step, so a person who has learned it in one app finds it the same in all others. Two parts with their own rules:

- **The apps (P1 to P6)** are pages: lists, details, forms. These rules hold in every app, in a browser tab and inside a desk window.
- **The desk (D1 to D4)** is not a page but a desktop like Windows 11 or macOS: a taskbar, icons, windows, one system. The owner: in JulOS there is no normal page except the sign-in; everything else is an app in a window.

It builds on the rules the owner already chose (UI-10 to UI-28, decisions 421, 424, 465, 470) and on the user test of 12 December and the proposals of the app chats (several ways for one thing, pages that hold one button, side panels in one app and sub-pages in another). The pictures are mockups made from the real kit at 375 and 1440 px.

**Rule of thumb for apps.** To show more of what is on screen, expand it in place. A short task that ends where it began is a dialog over the page it came from. A long task, or something a person wants to link to or find in the menu, is a page. There are never two ways for the same thing, and no page holds only one button.

## P1 · A list of things to open (apps)

- **PC:** an explorer table (UI-17). Each row is one thing with its state in words. The table is sortable and has one toolbar above it with search, filters and Select. Filter chips appear only when a list can hold more than about six items.
- **Phone:** two-line rows (UI-23): the name, then the most important fact. The one quick action of a row (a tick or a switch) sits at the right.
- **Opening:** a tap on a row opens its own page (P2). The row's other actions are in its "⋯", the same in every list.
- **"+ New":** on a PC at the right of the page head. On a phone it is a round button at the bottom right, above the pill and never inside it, so it never covers a place. An app has one way to add.

![P1 at 375](patterns/p1-list-375.jpg) ![P1 at 1440](patterns/p1-list-1440.png) ![P1 at 375, dark](patterns/p1-list-375-dark.jpg)

## P2 · Details of one item (apps)

The owner (12 December): no side panel for details; each item has its own page.

- **Default:** a tap or click on the row opens the item's own page, the same on a PC and a phone. The page shows the facts on top and the actions in one row, and the way back sits top left. A link to it always works.
- **Only where it truly helps** does an item open in place instead: a short detail with at most three extra facts and no actions of its own (a log line, a notification) expands in its row, or a small dialog opens over the list. In both cases only one item is open at a time, never all of them together.
- **One way only:** there is no side panel, no extra sheet beside the page, and no second detail view. The explorer's side panel (UI-22, decision 421) goes away.
- **Lists a person switches through often** (chats, sessions) may show the list and the open item side by side on a PC, as one page.

![P2 at 375](patterns/p2-detail-375.jpg) ![P2 at 1440](patterns/p2-detail-1440.jpg)

## P3 · Editing (apps)

- **One value** (a name, a switch, a date) is changed in place and saved at once, followed by "Saved" with Undo.
- **A few fields (up to about six)** are edited in a dialog over the page it was opened from, never over an empty page. On a PC the dialog is centred; on a phone it is a sheet from the bottom. Its foot is one row: Cancel, then the main button at the right. Delete is not in it; it stays in the item's "⋯".
- **A long form, several steps or an upload** gets its own page with the way back, saved by the action pill (UI-26). A long "New" form asks only for the fields it needs and folds the rest under "More settings".
- **New** uses the same form as editing.
- **Small lists in the settings** (labels, areas, people): a tap opens one dialog for both new and edit, and "Remove" is inside that dialog.

![P3 at 375](patterns/p3-edit-375.jpg) ![P3 at 1440](patterns/p3-edit-1440.png) ![P3 at 375, dark](patterns/p3-edit-375-dark.jpg)

## P4 · Confirming (apps)

- **A step that can be undone** (moving to the bin, ticking off, hiding, moving) needs no question. It happens at once, and a toast says what happened, with **Undo** for about eight seconds. Deleted things go to a bin for 30 days. base gets the parts for this: the Undo toast and keeping a deleted row.
- **A step that cannot be undone** (delete for good, empty the bin, sign out other devices, uninstall, a key change) gets a small dialog over the page you are on. It names the thing ("Delete 'Water the plants' for good?") and has one button with the action's own name ("Delete for good"). That button is the confirmation (decision 465): there is no second page and no typing.
- **Several items** are counted and named in the question.

![P4 at 375](patterns/p4-confirm-375.jpg) ![P4 at 1440](patterns/p4-confirm-1440.png)

## P5 · Choosing (apps)

- **On or off:** a switch.
- **One of up to five:** a segmented control. On a phone it gets its own row and never breaks a word.
- **One of many:** a dropdown with search.
- **Several things from a list:** tick boxes in rows. Choosing rows starts with **Select** on a phone (on a PC the boxes are always there); the action pill then shows the count and the actions for the selection.
- **A place in the app:** the menu. On a PC that is the side menu; on a phone it is the pill with at most five slots, which with six or more places means four places and "More". An app has at most about seven places. Sub-parts of a page are tabs at the top of the page (UI-11), at most about four; more become sections inside a tab.

![P5 at 375](patterns/p5-choose-375.jpg) ![P5 at 1440](patterns/p5-choose-1440.jpg) ![P5 More menu at 375](patterns/p5-more-375.jpg)

## P6 · Where things are (apps)

- **The main action of a page** is at the right of the page head on a PC. A tab's own action sits in the same place.
- **Settings, notifications, the account and sign-out** are behind the ⋮ on a phone (decision 470) and in the foot of the menu on a PC (UI-16).
- **The settings** list the personal areas first (account, look, AI), then one group "Administration" (people, installation, connections) shown only to administrators. All connections are on one page with folding sections: the hub, other apps and outside accounts.
- **The way back** has one fixed place, top left (UI-13).
- **A toast** about what just happened appears at the top on a phone and at the bottom right on a PC. It never covers the pill, a bar of the app or the button just pressed, and once faded it no longer catches taps.

![P6 at 375](patterns/p6-where-375.jpg) ![P6 toast at 375](patterns/p6-where-toast-375.jpg) ![P6 at 1440](patterns/p6-where-1440.png)

## D1 to D4 · The desk

![Desk at 1440](patterns/p-desk-1440.jpg)

- **D1 Taskbar (PC).** One bar at the bottom: the start button, pinned apps, and the open windows grouped per app. Hovering shows a preview, and an app with several windows shows the list of its windows. The clock and the tray sit at the right. Everything that is open is in this one place. The wall carries the person's icons (a column from the top left); a click selects, a double-click or Enter opens.
- **D2 Only windows.** After the sign-in there is no page that replaces the desk. Every place of an app, including the desk's own settings, store and approvals and base's account and people pages, opens as a window. A window may have a list of sections on its left, like the settings of Windows 11.
- **D3 Windows on request.** An app inside a window can ask the desk to open another window with an address (a checked message), so it needs no tab row of its own. A link typed into the address bar opens the desk with that window.
- **D4 Phone.** The home screen has several pages with dots, a wallpaper, and widgets placed in the grid. A swipe down from the top shows the notifications and quick settings. An open app fills the screen, and Back returns to the home screen. The recents list is the phone's "everything that is open".

## The owner's decisions (12 December 2026)

The owner said yes to this sheet ("Ja, bauen") with his changes to P2 (details on their own page) and to the menus (a small gap between options). He answered the open questions:

1. **Remote's sessions** become windows of the Remote app in the taskbar, which shows the list of its windows as Windows 11 does. The dock pills of decision 475 give way to this.
2. **The settings** stay inside the app's normal menu as a page with sections, so the app's menu stays visible. UI-12 changes.
3. **The person button on a PC** opens a small menu with Account, Look and Sign out, as on the desk.
4. **An app inside a desk window** keeps its own menu but has no tab row or window system of its own (the recommendation, not asked again).
5. **Tiles for things you start** (apps, Remote's connections) and rows for data: the recommendation, still to be confirmed when the parts are built.

## What changes in the apps (after the owner's yes)

- **Side panels for details go away.** Docker's, Caddy's and To-Do's details become the item's own page (P2); UI-22 changes.
- **Edit and confirm pages over an empty page go away.** Few fields become a dialog over their page (P3). A step that can be undone gets Undo instead of a question (P4).
- **The round "+"** sits at the bottom right above the pill on a phone and in the page head on a PC (P1).
- **The phone pill** gets "More"; Caddy's eight protection tabs become sections (P5).
- **The settings** get one connections page and the "Administration" group (P6).
- **JulOS** turns all its places into windows, and Remote's sessions become windows in the taskbar (D1 to D3).
- **The rules** UI-12 (settings), UI-14 (the person button) and UI-22 (side panel) change with the first parts that follow this sheet.
