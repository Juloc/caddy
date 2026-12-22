# Working on the base

```bash
tools/check.sh
```

is the one check before a push: the build, the tests and the walkthrough of the start app (every page at 375, 820 and 1440 px, light and dark; an app of server pages, 1.0, also without script, with the server time and the counts of every page against their budgets, and one table at the end). In the base repository it walks the 0.x start app and the 1.0 one, each with its own line. Its last line is `check: green` or `check: red (...)`.

```bash
scripts/test.sh
```

runs the tests (it starts a throwaway PostgreSQL in Docker and removes it again; with `BASE_TEST_DB` set it uses that database).

```bash
scripts/outdated.sh
```

lists what is out of date (packages within the .NET line the base holds, the actions of the workflows, the images); it runs before every release.

To look at the start app, `tools/check.sh` walks it (pictures included), or make an app with `scripts/new-app.sh notes ../notes --head` and start it with Docker Compose as its README says; the start app has no Dockerfile of its own (the template's is `templates/app/Dockerfile`).

- The parts: [CLAUDE.md](../CLAUDE.md) has the map of the code and the working rules.
- Decisions with their reasons: [DECISIONS.md](DECISIONS.md). Third-party code: [THIRD-PARTY.md](../THIRD-PARTY.md).
- The contract between an app and the hub (draft; stage 1 is built): [CONTRACT.md](CONTRACT.md). The first trial against a real hub: [HUB-TRIAL.md](HUB-TRIAL.md). The agreed design is `docs/BASE.md` in the JulOS repository.

## The quick check on GitHub

`tools/check-gh.sh` (in an app `base/tools/check-gh.sh`) pushes the branch and waits for the GitHub run of `tools/check.sh --quick`; it ends with `check: green (GitHub run <url>)` or `check: red (...)` and the failing lines. Use it for a builder's quick check in a public repository: the runners are free and run in parallel, so the local queue (`devq`) stays free. It refuses a private repository (paid minutes), uncommitted changes and `main`. The full check with the walkthrough before a merge into `dev` stays local through `devq`.

## The speed of the check

The owner looks at the speed of `check.sh` about once a week (his wish of 13 December 2026): the base chief runs the check of the start app and of one real app (To-Do) on a quiet machine, writes the times of the steps and of the walkthrough with its number of views into the table below, and looks for the step that grew. The walkthrough prints its views; the step times are the lines of `check.sh`.

| date | app | machine load | walkthrough | views | whole check | note |
|---|---|---|---|---|---|---|
| 2026-12-13 | To-Do (base 2.0.0-dev.74 tools) | 1.6 | 914 s | 840 | | before decision 536; the Windows PC said 897 s and 965 s for the whole check |
| 2026-12-13 | start app (base 2.0.0) | 2 to 5 | 817 s | 684 | | before decision 536 |
| 2026-12-13 | start app (walk-speed) | about 30 | 494 s | 513 | | after decision 536, on a busy machine; first to last picture (the run before: 801 s); measure again on a quiet machine |

## The README pictures

`templates/app/screenshots.sh` (in an app `dev/screenshots.sh`) makes the pictures of the README from nothing with the walkthrough's pictures mode
(`tools/walkthrough.sh --pictures`): a throwaway instance, a test account, the made-up rows of `walkthrough-seed.sql`, every named page at 375 px
and 1440 px, light and dark, in English (DOC-04, DOC-05). The base's own four pictures in `docs/screenshots/` come from the start app:

```bash
SHOTS_OUT=/tmp/base-pictures SHOTS_PAGES="start=/ settings=/settings catalog=/base/catalog" templates/app/screenshots.sh
```

Then copy the four the README names (`start-wide-light`, `start-phone-light`, `settings-phone-dark`, `catalog-wide-dark`, and `desk-wide-light` from `/base/catalog/desk`) into `docs/screenshots/`
and look at them: made-up data only (SEC-06).

## The night's check

`.github/workflows/nightly.yml` runs about 01:00 UTC against `dev`: build, guards and tests, the walkthrough, the flow tests, and finance, JulOS,
todo and docker-app built and walked with base's `dev` head; an app that has `flows/*.flow` has them run too (375 and 1440 px, docs/FLOWS.md), and a failed step makes the night red. `scripts/nightly.sh` grades it; hard faults that wait for their fix stand in `scripts/nightly-known.txt`,
which only shrinks. The result: the job summary and the artifact `nightly-summary`, first line `nightly: green` or `nightly: red (which parts)`.

**After a green night the base tags and lifts by itself (decision 815).** `scripts/night-tag.sh`, called every ten minutes from 03:00 to 13:59 by the
owner's loop on his machine, waits for a green run of `nightly.yml` on `nightly-run` and dev's own green test run for the same commit, then tags it
`v<VERSION>` (at most one such tag a day), publishes the pre-release with its CHANGELOG section, sets `VERSION` on to the next dev number on `dev`, and
runs `scripts/lift-apps.sh <tag>` for every app of the list (report `lift-<tag>.md`). A red night: no tag and no lift. No deploy follows from it.

**Hotfix:** a fix that breaks nothing else may get an extra tag the same day, without waiting for the night: `scripts/night-tag.sh --hotfix` tags
dev's head once its own test run is green and lifts every app, or with `--only owner/repo` the one app that waits for it. Use it for a fix an app
is blocked on, not to skip the night for ordinary work. Private repositories are skipped by the lift (their check on GitHub needs a public one).

**Name clashes.** A branch that adds public types to the base runs `scripts/name-clash.sh` before it merges: it greps shallow clones of the apps (private ones too, through the machine's git credentials) to see which app of the
list declares a type of the same name (a file that imports both namespaces no longer compiles, CS0104; the new `Base.Ui.ItemHead` broke todo's own
`ItemHead` on 19 Dec). Exit 1 names the clashes; fix one by another name in the base, or the CHANGELOG marks it Breaking and names the apps. The night-tag
runs it too, from the previous `v*` tag to the commit it tags, and appends the clashes to its log line; it still tags (the lift leaves a clashing app red).
Test without the network: `scripts/test-name-clash.sh`.

