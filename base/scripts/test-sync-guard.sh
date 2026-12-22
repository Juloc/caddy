#!/usr/bin/env bash
# Proves, without the network and without touching real tags, that sync-base.sh and check-app.sh stay inside the major version of an
# app (decision 140): a throwaway git repository with tags v0.5.1, v0.9.0, v0.10.0, v0.11.0-rc.1, v1.0.0-dev.1 (and later v1.0.0) and an app at 0.5.1.
#
#   scripts/test-sync-guard.sh
#
# Last line: "sync guard: green" or "sync guard: red (what failed)"; the exit code says the same.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
repo="$tmp/repo"; failed=()
g() { git -C "$repo" -c user.name=test -c user.email=test@example.com -c commit.gpgsign=false -c tag.gpgsign=false "$@"; }
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
has() { grep -qF -- "$1" <<< "$2"; }

# the smallest base that copy_base and the scripts need: lib.sh, the three scripts, and a version per tag
mkdir -p "$repo/scripts" "$repo/src/Base.Core" "$repo/src/Base.Data" "$repo/src/Base.Accounts" "$repo/src/Base.Web" "$repo/ui" "$repo/docs" "$repo/templates/app"
cp "$src"/scripts/{lib,sync-base,check-app,new-app}.sh "$repo/scripts/"
for m in Core Data Accounts Web; do echo "// $m" > "$repo/src/Base.$m/Marker.cs"; done
echo "/* ui */" > "$repo/ui/base.css"; echo "# rules" > "$repo/docs/RULES.md"; echo "# readme" > "$repo/templates/app/base-README.md"
g init -q -b main
release() { echo "$1" > "$repo/VERSION"; g add -A; g commit -q -m "release $1"; g tag "v$1"; }
release 0.5.1; release 0.9.0; release 0.10.0; release 0.11.0-rc.1; release 1.0.0-dev.1

app="$tmp/app"; mkdir -p "$app"
mkapp() { rm -rf "$app"; mkdir -p "$app"; (source "$repo/scripts/lib.sh"; BASE_SRC="$tmp/seed"; rm -rf "$BASE_SRC"; mkdir -p "$BASE_SRC"; git -C "$repo" archive "v$1" | tar -x -C "$BASE_SRC"; copy_base "$app") >/dev/null; echo "base version: **$1**" > "$app/CLAUDE.md"; }
ver() { tr -d '[:space:]' < "$app/base/VERSION"; }
S="$repo/scripts/sync-base.sh"; C="$repo/scripts/check-app.sh"

echo "pre-release tag v1.0.0-dev.1 exists, no stable 1.x"
mkapp 0.5.1
out="$("$S" "$app" 2>&1)"; rc=$?
check "sync stays at the newest stable 0.x (0.10.0: not 0.9.0, not a pre-release)" test "$rc" -eq 0 -a "$(ver)" = 0.10.0
check "no hint while no stable 1.x exists" bash -c '! grep -q "newer major" <<< "$1"' _ "$out"
mkapp 0.5.1
out="$("$S" "$app" --pre 2>&1)"
check "--pre inside major 0 takes v0.11.0-rc.1, not v1.0.0-dev.1" test "$(ver)" = 0.11.0-rc.1
mkapp 0.5.1
out="$("$S" "$app" --major 2>&1)"; rc=$?
check "--major without a stable 1.x stays at 0.10.0 (the highest stable major)" test "$rc" -eq 0 -a "$(ver)" = 0.10.0
mkapp 0.5.1
out="$("$S" "$app" --major --pre 2>&1)"
check "--major --pre takes v1.0.0-dev.1" test "$(ver)" = 1.0.0-dev.1

mkapp 1.0.0-dev.1
out="$("$C" "$app" 2>&1)"
check "check-app of an app at a pre-release 1.0.0-dev.1 takes the pre-release line without --pre (no 'no stable release tag')" bash -c '! grep -q "no stable release tag" <<< "$1" && grep -q "the base is 1.0.0-dev.1" <<< "$1"' _ "$out"
mkapp 0.5.1
out="$("$C" "$app" 2>&1)"
check "check-app of a stable app still ignores pre-releases (0.10.0, not 0.11.0-rc.1)" has "the base is 0.10.0" "$out"

echo "stable v1.0.0 exists"
release 1.0.0
mkapp 0.5.1
out="$("$S" "$app" 2>&1)"; rc=$?
check "sync stays at 0.10.0" test "$rc" -eq 0 -a "$(ver)" = 0.10.0
check "sync prints the hint with --major" has "newer major exists (v1.0.0)" "$out"
check "the hint is one line" test "$(grep -c "newer major" <<< "$out")" -eq 1
mkapp 0.5.1
out="$("$C" "$app" 2>&1)"
check "check-app compares against 0.10.0" has "the base is 0.10.0" "$out"
check "check-app prints the hint" has "newer major exists (v1.0.0)" "$out"
check "check-app says the copy misses 2 releases or fewer (no BEHIND for 0.x only)" bash -c '! grep -q "BEHIND" <<< "$1"' _ "$out"
out="$("$C" "$app" --major 2>&1)"
check "check-app --major compares against 1.0.0" has "the base is 1.0.0" "$out"
mkapp 0.5.1
out="$("$S" "$app" --major 2>&1)"
check "--major moves to 1.0.0 (stable above its own pre-release)" test "$(ver)" = 1.0.0
check "CLAUDE.md names the new version" grep -q 'base version: \*\*1.0.0\*\*' "$app/CLAUDE.md"
mkapp 1.0.0-dev.1
out="$("$S" "$app" 2>&1)"
check "an app at 1.0.0-dev.1 syncs inside major 1 to 1.0.0" test "$(ver)" = 1.0.0
mkapp 0.5.1
out="$("$S" "$app" --pre 2>&1)"
check "--pre inside major 0 still takes v0.11.0-rc.1" test "$(ver)" = 0.11.0-rc.1
check "new-app takes the highest major (the tag it reports is v1.0.0)" bash -c 'cd "$1" && source scripts/lib.sh && use_source release any && [ "$BASE_FROM" = "release v1.0.0" ]' _ "$repo"

echo "an app of a major without a stable tag"
mkapp 0.5.1; echo 7.0.0 > "$app/base/VERSION"
out="$("$S" "$app" --force 2>&1)"; rc=$?
check "fails clearly (exit 1, names the major)" bash -c '[ "$1" -eq 1 ] && grep -q "no stable release tag of major 7" <<< "$2"' _ "$rc" "$out"

echo "a base with another layout (1.0 has src/Base.Ui and src/Base.Service; an app of 0.x has not)"
mkdir -p "$repo/src/Base.Service" "$repo/src/Base.Ui"; echo "// Service" > "$repo/src/Base.Service/Marker.cs"; echo "// Ui" > "$repo/src/Base.Ui/Marker.cs"
release 2.0.0
mkapp 0.5.1
out="$("$S" "$app" --major 2>&1)"; rc=$?
check "an app of 0.x is refused by a sync into 1.0, with the hint to migrate-1.0.sh" bash -c '[ "$1" -ne 0 ] && grep -q "migrate-1.0.sh" <<< "$2"' _ "$rc" "$out"
check "...and keeps its copy as it was" test "$(ver)" = 0.5.1 -a ! -d "$app/base/src/Base.Ui"
mkapp 2.0.0
check "a base of 1.0 brings Base.Service and Base.Ui and no top-level ui/ (no module embeds it)" test -d "$app/base/src/Base.Service" -a -d "$app/base/src/Base.Ui" -a ! -d "$app/base/ui"
out="$("$S" "$app" 2>&1)"; rc=$?
check "an app of 1.0 syncs inside its major" test "$rc" -eq 0 -a "$(ver)" = 2.0.0
out="$("$C" "$app" 2>&1)"
check "check-app compares an app of 1.0 with the base of 1.0 (up to date)" has "up to date" "$out"

echo "an app whose copy is a pre-release of a major that has no tag yet (the base is building 3.0 on dev: 3.0.0-dev.1, no v3 tag)"
echo 3.0.0-dev.1 > "$repo/VERSION"; g add -A; g commit -q -m "dev 3.0.0-dev.1"
rm -rf "$app"; mkdir -p "$app"; (source "$repo/scripts/lib.sh"; BASE_SRC="$tmp/seed"; rm -rf "$BASE_SRC"; mkdir -p "$BASE_SRC"; git -C "$repo" archive HEAD | tar -x -C "$BASE_SRC"; copy_base "$app") >/dev/null
out="$("$C" "$app" 2>&1)"; rc=$?
check "check-app does not stop at the source (no 'no stable release tag'; it goes on to the rules)" bash -c '! grep -q "no stable release tag" <<< "$1" && grep -q "^Rules" <<< "$1"' _ "$out"
check "...compares with the working tree and says why" bash -c 'grep -q "the base is 3.0.0-dev.1 (this working tree" <<< "$1" && grep -q "no tag of major 3 yet" <<< "$1"' _ "$out"
check "...and sets no tag" test -z "$(g tag -l 'v3*')"
out="$("$S" "$app" 2>&1)"; rc=$?
check "sync-base still refuses to take an untagged tree by itself (exit 1)" test "$rc" -eq 1

if [ "${#failed[@]}" -eq 0 ]; then echo "sync guard: green"; exit 0; fi
echo "sync guard: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
