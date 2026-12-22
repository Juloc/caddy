#!/usr/bin/env bash
# Proves, without the network, that name-clash.sh finds an app's type of the same name as a new public type of the base: a throwaway git repo with a tag and a
# later commit that adds public sealed class ItemHead, public record FooSpec<T> and an internal class; local bare repos instead of the apps (NAME_CLASH_REMOTE_BASE).
#
#   scripts/test-name-clash.sh
#
# Last line: "name clash test: green" or "name clash test: red (what failed)"; the exit code says the same.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
has() { grep -qF -- "$1" <<< "$2"; }
G=(-c user.name=test -c user.email=test@example.com -c commit.gpgsign=false -c tag.gpgsign=false)
g() { git "${G[@]}" "$@"; }

repo="$tmp/base"; mkdir -p "$repo/scripts" "$repo/src/Base.Ui"
cp "$src/scripts/name-clash.sh" "$repo/scripts/"
printf 'namespace Base.Ui;\npublic sealed class Old { }\n' > "$repo/src/Base.Ui/Old.cs"
g -C "$repo" init -q -b main; g -C "$repo" add -A; g -C "$repo" commit -q -m old; g -C "$repo" tag v1.0.0
printf 'namespace Base.Ui;\npublic sealed class ItemHead { }\npublic record FooSpec<T>(T Value);\ninternal class Hidden { }\n' > "$repo/src/Base.Ui/New.cs"
# a working-tree file that is not committed must not count
printf 'public class Stray { }\n' > "$repo/src/Base.Ui/Stray.cs"
g -C "$repo" add src/Base.Ui/New.cs; g -C "$repo" commit -q -m new
N="$repo/scripts/name-clash.sh"
printf '# apps\nowner/base\nowner/todo notrailer\nowner/finance\n' > "$tmp/apps.txt"

# the apps: local bare repos as remotes (owner/<name>.git)
remote="$tmp/remote"; mkdir -p "$remote/owner"
mkapp() { # name, then "path=content" pairs
  local name="$1" w="$tmp/seed-$1"; shift
  git init -q --bare -b main "$remote/owner/$name.git"; rm -rf "$w"; mkdir -p "$w"
  for kv in "$@"; do mkdir -p "$w/$(dirname "${kv%%=*}")"; printf '%s\n' "${kv#*=}" > "$w/${kv%%=*}"; done
  g -C "$w" init -q -b main; g -C "$w" add -A; g -C "$w" commit -q -m app; g -C "$w" remote add origin "$remote/owner/$name.git"; g -C "$w" push -q origin main
}
mkapp todo "src/Todo/Components/ItemCells.cs=internal sealed class ItemHead : IComponent { }" "src/Use.cs=// the ItemHead component, used here: <ItemHead />" "base/src/Base.Ui/FooSpec.cs=public record FooSpec<T>(T V);"
mkapp finance "base/src/Base.Ui/ItemHead.cs=public sealed class ItemHead { }" "src/Finance.cs=var x = new ItemHead();"
mkapp stranger "src/ItemHead.cs=public class ItemHead { }"
git init -q --bare -b main "$remote/owner/gone.git"   # empty: cannot be fetched at HEAD
printf '# apps\nowner/base\nowner/todo notrailer\nowner/finance\nowner/missing\n' > "$tmp/apps.txt"
export NAME_CLASH_REMOTE_BASE="$remote" NAME_CLASH_CACHE="$tmp/cache"

echo "a clash"
out="$("$N" --list "$tmp/apps.txt" 2>&1)"; rc=$?
check "exit 1" test "$rc" -eq 1
check "the one clash is named with repo and path" has "ItemHead: owner/todo src/Todo/Components/ItemCells.cs" "$out"
check "exactly one clash line" test "$(grep -c '^[A-Za-z]*: owner/' <<< "$out")" -eq 1
check "last line counts one clash" test "$(tail -n1 <<< "$out")" = "name clash: 1 (ItemHead)"
check "an app that cannot be fetched is listed, not a clash" has "not checked: owner/missing" "$out"
check "the base itself and the unlisted repo are not searched" bash -c '[ ! -d "$1/owner/base" ] && [ ! -d "$1/owner/stranger" ]' _ "$tmp/cache"
check "a name only under base/ (FooSpec) is no clash" bash -c '! grep -q "^FooSpec" <<< "$1"' _ "$out"

echo "no new names"
out="$("$N" HEAD --list "$tmp/apps.txt" 2>&1)"; rc=$?
check "exit 0, none (0 new names)" bash -c '[ "$1" -eq 0 ] && [ "$2" = "name clash: none (0 new names)" ]' _ "$rc" "$out"

echo "cannot run"
"$N" --list "$tmp/missing.txt" >/dev/null 2>&1; check "no list: exit 2" test "$?" -eq 2
"$N" nosuchref --list "$tmp/apps.txt" >/dev/null 2>&1; check "unknown ref: exit 2" test "$?" -eq 2

if [ "${#failed[@]}" -eq 0 ]; then echo "name clash test: green"; exit 0; fi
echo "name clash test: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
