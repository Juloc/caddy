#!/usr/bin/env bash
# Brings the copy of the base inside an app (its folder base/) up to the newest stable release (a tag vX.Y.Z) of the app's major
# version (the first number of base/VERSION), never to what is still being built on main and never into a higher major by accident.
#
#   scripts/sync-base.sh <app folder> [--force] [--head] [--major] [--pre] [--tag vX.Y.Z[-pre]]
#
# --major takes the newest stable release of the highest major (the deliberate move to the next major). It renews the copy only: an app of 0.x is never
# moved to 1.0 by this script (the layout changes: scripts/migrate-1.0.sh does that), it is refused with that hint. When a newer major exists
# and --major is not given, one line says so. --pre also takes pre-release tags (vX.Y.Z-dev.1), inside the app's major unless --major is given too.
# --tag takes exactly that tag (a stable one or a pre-release such as v2.0.1-dev.43), also an older one. It refuses a tag that does not exist and a tag of
# another major than the app's (scripts/lift-apps.sh uses it to carry every app to one tag).
# --head takes this working tree as it is instead, unreleased changes included (to try them in an app; sync again after the release).
# Refuses when files in base/ were edited in the app (they would be lost); look at them with check-app.sh, move the change
# into the base repository, then run this again. --force overwrites them. Afterwards: read CHANGELOG.md of the base, build, test,
# and update the base version named in the app's CLAUDE.md.
# An app that has no scripts/ui-allow.txt yet gets it written from today's hits (base/tools/ui-guard.sh --write, KIT-07), so a lift never turns an app red at its
# next check; commit that file. It only shrinks from then on.
set -euo pipefail
source "$(dirname "$0")/lib.sh"

app="${1:-}"; [ $# -eq 0 ] || shift
force=""; source_mode=release; cross=0; pre=""; tag=""
while [ $# -gt 0 ]; do
  case "$1" in --force) force=--force ;; --head) source_mode=head ;; --major) cross=1 ;; --pre) pre=pre ;;
    --tag) [ $# -ge 2 ] || fail "--tag needs a tag"; tag="$2"; shift ;; *) fail "unknown argument: $1" ;; esac
  shift
done
[ -n "$app" ] && [ -f "$app/base/MANIFEST" ] || fail "usage: sync-base.sh <app folder> [--force] [--head] [--major] [--pre] [--tag vX.Y.Z]   (the folder must contain base/MANIFEST)"
app="$(cd "$app" && pwd)"

if [ "$force" != "--force" ] && ! (cd "$app/base" && tr -d '\r' < MANIFEST | sha256sum --quiet -c >/dev/null 2>&1); then
  fail "files in $app/base were changed in the app. See scripts/check-app.sh; use --force to overwrite them."
fi
old="$(tr -d '[:space:]' < "$app/base/VERSION")"
if [ -n "$tag" ]; then use_tag "$tag" "$(base_major "$old")"
else use_source "$source_mode" "$([ "$cross" -eq 1 ] && echo any || base_major "$old")" "$pre"; fi
major_hint
# a sync never changes the layout of an app: an app of 0.x (JSON door, one page with a script) cannot take the modules of 1.0 (server pages) as they are
case "$(layout_of_app "$app")$(layout_of_source)" in
  01) fail "$app is an app of 0.x and $BASE_FROM is a base of 1.0: a sync does not cross that. scripts/migrate-1.0.sh <app> renews the copy, rewrites the project references and writes what is left to do by hand." ;;
  10) fail "$app is an app of 1.0 and $BASE_FROM is a base of 0.x: a sync does not go back." ;;
esac
copy_base "$app"
new="$(tr -d '[:space:]' < "$app/base/VERSION")"
[ ! -f "$app/CLAUDE.md" ] || sed -i "s/\(base version: \*\*\)[0-9][0-9A-Za-z.+-]*\(\*\*\)/\1$new\2/" "$app/CLAUDE.md"
warn_text_clashes "$app"
if [ ! -f "$app/scripts/ui-allow.txt" ] && [ -x "$app/base/tools/ui-guard.sh" ] && [ -d "$app/src" ]; then "$app/base/tools/ui-guard.sh" --root "$app" --write || true; fi
echo "base $old -> $new ($BASE_FROM) in $app. Read the CHANGELOG of the base, then build and test the app."
