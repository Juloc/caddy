#!/usr/bin/env bash
# Proves, without the network, that lift-apps.sh does what decision 790 says: local bare repositories as the apps' remotes, a throwaway base with the tags
# v2.0.0 and v2.0.1, and a stub instead of check-gh.sh (LIFT_CHECK_CMD). Cases: green then a fast-forward into dev; dev moved during the check then a merge
# and a second check; an app that edited base files is blocked; an app already at the tag, one without dev and a private one are skipped; notrailer; the reports.
#
#   scripts/test-lift-apps.sh
#
# Last line: "lift apps: green" or "lift apps: red (what failed)"; the exit code says the same.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
has() { grep -qF -- "$1" <<< "$2"; }
G=(-c user.name=test -c user.email=test@example.com -c commit.gpgsign=false -c tag.gpgsign=false)
g() { git "${G[@]}" "$@"; }

# the throwaway base: the smallest tree that copy_base needs, tags v2.0.0 and v2.0.1
repo="$tmp/base"; mkdir -p "$repo/scripts" "$repo/src/Base.Core" "$repo/src/Base.Data" "$repo/src/Base.Accounts" "$repo/src/Base.Web" "$repo/ui" "$repo/docs" "$repo/templates/app"
cp "$src"/scripts/{lib,sync-base,lift-apps}.sh "$repo/scripts/"
for m in Core Data Accounts Web; do echo "// $m" > "$repo/src/Base.$m/Marker.cs"; done
echo "/* ui */" > "$repo/ui/base.css"; echo "# rules" > "$repo/docs/RULES.md"; echo "# readme" > "$repo/templates/app/base-README.md"
g -C "$repo" init -q -b main
release() { echo "$1" > "$repo/VERSION"; echo "// $1" > "$repo/src/Base.Core/Marker.cs"; g -C "$repo" add -A; g -C "$repo" commit -q -m "release $1"; g -C "$repo" tag "v$1"; }
release 2.0.0; release 2.0.1

# one app: a bare remote owner/<name> with branch dev holding a base copy of v2.0.0
remote="$tmp/remote"; mkdir -p "$remote/owner"
mkapp() { # name version
  local name="$1" ver="$2" w="$tmp/seed-$1"
  git init -q --bare -b dev "$remote/owner/$name"
  rm -rf "$w"; mkdir -p "$w"
  (source "$repo/scripts/lib.sh"; BASE_SRC="$tmp/seedsrc"; rm -rf "$BASE_SRC"; mkdir -p "$BASE_SRC"; git -C "$repo" archive "v$ver" | tar -x -C "$BASE_SRC"; copy_base "$w") >/dev/null
  echo "base version: **$ver**" > "$w/CLAUDE.md"; echo app > "$w/app.txt"
  g -C "$w" init -q -b dev; g -C "$w" add -A; g -C "$w" commit -q -m "app"; g -C "$w" remote add origin "$remote/owner/$name"; g -C "$w" push -q origin dev
}
mkapp green 2.0.0; mkapp moved 2.0.0; mkapp edited 2.0.0; mkapp current 2.0.1; mkapp quiet 2.0.0; mkapp priv 2.0.0
git init -q --bare -b main "$remote/owner/nodev"
# "edited": a file of base/ was changed in the app
echo "// hacked" >> "$tmp/seed-edited/base/src/Base.Core/Marker.cs"; g -C "$tmp/seed-edited" commit -q -am "edit base"; g -C "$tmp/seed-edited" push -q origin dev

# the stubs: visibility (priv is private) and the check (pushes the branch, answers green; "moved" gets a new commit on dev during its first check)
cat > "$tmp/vis.sh" <<'V'
#!/usr/bin/env bash
case "$1" in */priv) echo PRIVATE ;; *) echo PUBLIC ;; esac
V
cat > "$tmp/check.sh" <<'C'
#!/usr/bin/env bash
name="$(basename "$PWD")"
echo x >> "$LIFT_TEST_DIR/calls-$name"
git push -q -u origin HEAD || exit 2
if [ "$name" = moved ] && [ ! -f "$LIFT_TEST_DIR/moved-done" ]; then
  touch "$LIFT_TEST_DIR/moved-done"
  rm -rf "$LIFT_TEST_DIR/side"; git clone -q --branch dev "$LIFT_REMOTE_BASE/owner/moved" "$LIFT_TEST_DIR/side"
  echo later > "$LIFT_TEST_DIR/side/later.txt"; git -C "$LIFT_TEST_DIR/side" add -A
  git -C "$LIFT_TEST_DIR/side" -c user.name=test -c user.email=test@example.com -c commit.gpgsign=false commit -q -m "someone else"
  git -C "$LIFT_TEST_DIR/side" push -q origin dev
fi
echo "check: green (GitHub run https://example.com/runs/$name)"
C
chmod +x "$tmp/vis.sh" "$tmp/check.sh"
cat > "$tmp/apps.txt" <<L
# test list
owner/green
owner/moved
owner/edited   # base files edited
owner/current
owner/quiet notrailer
owner/priv
owner/nodev
L
export LIFT_AUTHOR_NAME=Juloc LIFT_AUTHOR_EMAIL=juloc@example.com LIFT_REMOTE_BASE="file://$remote" LIFT_VISIBILITY_CMD="$tmp/vis.sh" LIFT_CHECK_CMD="$tmp/check.sh" LIFT_TEST_DIR="$tmp" XDG_CACHE_HOME="$tmp/cache" LIFT_REPORT="$tmp/report"
L="$repo/scripts/lift-apps.sh"
rm="$tmp/report"

echo "a tag that does not exist, and --tag in sync-base"
out="$("$L" v9.9.9 --list "$tmp/apps.txt" 2>&1)"; rc=$?
check "lift refuses a tag the base does not have" test "$rc" -ne 0
mkdir -p "$tmp/t" && cp -r "$tmp/seed-green" "$tmp/t/app"
out="$("$repo/scripts/sync-base.sh" "$tmp/t/app" --tag v9.9.9 2>&1)"; rc=$?
check "sync-base --tag refuses a missing tag" test "$rc" -ne 0
echo 3.0.0 > "$repo/VERSION"; g -C "$repo" add -A; g -C "$repo" commit -q -m v3; g -C "$repo" tag v3.0.0
out="$("$repo/scripts/sync-base.sh" "$tmp/t/app" --tag v3.0.0 2>&1)"; rc=$?
check "sync-base --tag refuses a tag of another major" bash -c '[ "$1" -ne 0 ] && grep -q "major" <<< "$2"' _ "$rc" "$out"
out="$("$repo/scripts/sync-base.sh" "$tmp/t/app" --tag v2.0.1 2>&1)"; rc=$?
check "sync-base --tag v2.0.1 takes exactly that tag" test "$rc" -eq 0 -a "$(tr -d '[:space:]' < "$tmp/t/app/base/VERSION")" = 2.0.1

echo "dry run"
out="$("$L" v2.0.1 --list "$tmp/apps.txt" --dry-run --only owner/green 2>&1)"; rc=$?
check "dry run syncs and pushes nothing" bash -c '[ "$1" -eq 0 ] && grep -q "dry-run" <<< "$2" && [ ! -e "$3/lift-v2.0.1.md" ] && [ -z "$(git ls-remote --heads "$4" base-lift/v2.0.1)" ]' _ "$rc" "$out" "$rm" "$remote/owner/green"

echo "the lift"
out="$("$L" v2.0.1 --list "$tmp/apps.txt" --jobs 3 2>&1)"; rc=$?
rep="$(cat "$rm/lift-v2.0.1.md" 2>/dev/null)"; roll="$(cat "$rm/lift-v2.0.1.rollout" 2>/dev/null)"
tip() { git -C "$remote/owner/$1" rev-parse dev; }
msg() { git -C "$remote/owner/$1" log -1 --format=%B dev; }
check "exit code 0 (no red)" test "$rc" -eq 0
check "green: dev is a fast-forward to the commit 'Base v2.0.1' with the trailer" bash -c '[ "$(git -C "$1" log -1 --format=%s dev)" = "Base v2.0.1" ] && [ "$(git -C "$1" rev-list --count dev)" -eq 2 ] && grep -q "Co-Authored-By: Claude Opus 5.5" <<< "$2" && [ "$(git -C "$1" log -1 --format=%an dev)" = Juloc ]' _ "$remote/owner/green" "$(msg green)"
check "green: the base copy is v2.0.1 and the remote lift branch is gone" bash -c '[ "$(git -C "$1" show dev:base/VERSION | tr -d "[:space:]")" = 2.0.1 ] && [ -z "$(git ls-remote --heads "$1" "base-lift/*")" ]' _ "$remote/owner/green"
check "moved: dev is a merge that holds the other commit, the check ran twice" bash -c '[ "$(git -C "$1" rev-list --parents -n1 dev | wc -w)" -eq 3 ] && git -C "$1" show dev:later.txt >/dev/null && [ "$(wc -l < "$2/calls-moved")" -eq 2 ]' _ "$remote/owner/moved" "$tmp"
check "edited: blocked, dev untouched, nothing pushed" bash -c 'grep -q "^owner/edited | blocked | base files edited" <<< "$1" && [ "$(git -C "$2" rev-list --count dev)" -eq 2 ] && [ -z "$(git ls-remote --heads "$2" "base-lift/*")" ]' _ "$rep" "$remote/owner/edited"
check "current: skipped, already at the tag" has "owner/current | skipped | already at v2.0.1" "$rep"
check "no dev: skipped" has "owner/nodev | skipped | no branch dev" "$rep"
check "private: skipped" has "owner/priv | skipped | private" "$rep"
check "notrailer: committed without the trailer" bash -c '[ "$(git -C "$1" log -1 --format=%s dev)" = "Base v2.0.1" ] && ! grep -q "Co-Authored-By" <<< "$2"' _ "$remote/owner/quiet" "$(msg quiet)"
check "report line of a green app: status, commit on dev, run URL" has "owner/green | green | 2.0.0 -> 2.0.1 | $(tip green) | https://example.com/runs/green" "$rep"
check "rollout has the green ones only (green, moved, quiet)" bash -c 'diff <(cat <<< "$1") <(printf "%s\n" "owner/green $2" "owner/moved $3" "owner/quiet $4") >/dev/null' _ "$roll" "$(tip green)" "$(tip moved)" "$(tip quiet)"
check "the summary counts" has "lift v2.0.1: 7 apps: 3 green, 0 red, 1 blocked, 3 skipped" "$out"

echo "a second run changes nothing (all green ones are at the tag now)"
out="$("$L" v2.0.1 --list "$tmp/apps.txt" 2>&1)"
check "second run: 0 green, the three are skipped as already at the tag" has "7 apps: 0 green, 0 red, 1 blocked, 6 skipped" "$out"

if [ "${#failed[@]}" -eq 0 ]; then echo "lift apps: green"; exit 0; fi
echo "lift apps: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
