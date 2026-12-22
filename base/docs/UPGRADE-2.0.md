# Moving an app from base 1.4 to 2.0

base 2.0 is the family's new look and way of working: one dialog over the page for a short change, a bin with Undo for every delete, the item's own page for its details, one menu per phone screen, one family of rows, tables and dates, and a desk like Windows 11 on a PC. This page says what an app does to move; the full list of changes, with what breaks for each, is in [CHANGELOG.md](../CHANGELOG.md) from `2.0.0-dev.1` to `2.0.0-dev.74`.

## Before

1. Back up the app's two volumes (`data` and `db`) as its README says. The update adds database tables and widens some checks; it never removes data, but the way back is the backup (below).
2. Read the "What breaks" lines of the changelog for the parts the app uses (`grep -n 'What breaks' CHANGELOG.md`).

## The move

1. `scripts/check-app.sh ../app` shows how far the app is behind; `scripts/sync-base.sh ../app` renews its copy of the base from the release.
2. Add `<PackageVersion Include="Microsoft.Bcl.Cryptography" ...>` to the app's own `Directory.Packages.props` (the sync does not touch that file; the version stands in the changelog).
3. Build and run the app's `tools/check.sh`. Red tests that state an old wording or date format are updated to the new one; red tests that guard a rule are fixed in the code.
4. Look through `scripts/walkthrough-pages.txt` (made once by new-app.sh, never synced): a line for a page that only takes POST since 2.0 (`/<thing>/<id>/delete` and the like) must go. A GET answers 405, the tab lands on an error page and the walk stops at the next page ("Failed to fetch").
5. Take out the app's stopgaps that base now covers (each is marked with a comment naming the base): the dialog `formaction` fix, the settings group order, own form ids for dialogs, the desk's pills.
6. Look at the app at 375 px and 1440 px, light and dark: a dialog opens over the page and saves to its own form, a delete shows Undo, the settings show each group once.
7. Take the workflow and the tool: `scripts/sync-base.sh` renews `base/tools/check-gh.sh`; copy `templates/app/build.yml` over `.github/workflows/build.yml` (it now runs `base/tools/check.sh --quick` on a push to any branch and on pull requests). In a public app, `base/tools/check-gh.sh` is the quick check on GitHub.

## What the database gets

The base's own migrations `013` to `026` (accounts) and `005` (web) run by themselves at the first start: new tables for outside accounts, the AI's changes and their undo, passkeys, notifications, registration, push, files, sign-in steps and remembered devices. Three of them widen a check or allow an empty value (`020`, `025`, `026`); none drops a table or a column with data.

## The way back

Migrations only go forward. To go back to 1.4: stop the app, restore both volumes from the backup taken before, and start the image of the old version. Data written after the update is not in that backup.
