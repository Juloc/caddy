#!/usr/bin/env bash
# Proves tools/ui-guard.sh (KIT-07) on a tiny made-up app in a temp folder: a token-only CSS passes, a layout rule is a hit, a free class is a hit,
# a layout class passes, an expression is a hit, a removed hit asks to shrink the list, --write then passes.
#
#   scripts/test-ui-guard.sh
#
# Last line: "ui guard script: green" or "ui guard script: red (what failed)"; the exit code says the same.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
G="$src/tools/ui-guard.sh"; app="$tmp/app"; failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
has() { grep -qF -- "$1" <<< "$2"; }
hasnt() { ! grep -qF -- "$1" <<< "$2"; }
run() { out="$("$G" --root "$app" "$@" 2>&1)"; rc=$?; }

mkdir -p "$app/src/App/wwwroot" "$app/src/App/bin" "$app/src/App/obj" "$app/scripts" "$app/src/App/base"
cat > "$app/src/App/wwwroot/app.css" <<'CSS'
/* tokens only */
:root { --accent: #2a6; --logo: url("data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg'/>"); }
:root[data-scheme="dark"] { --accent: #6c9; }
@media (prefers-color-scheme: dark) { :root:not([data-scheme]) { --accent: #6c9; } :root[data-scheme=dark] { --accent: #6c9; } }
CSS
cat > "$app/src/App/Page.cs" <<'CS'
var x = El.Div().Class("stack s").Child(El.Div().Class("cluster"));
CS
# files the guard must not look at
echo '.x { color: red; }' > "$app/src/App/bin/a.css"; echo '.x { color: red; }' > "$app/src/App/obj/a.css"; echo '.x { color: red; }' > "$app/src/App/base/a.css"
echo 'El.Div().Class("nope");' > "$app/src/App/base/B.cs"

run
check "token-only css and layout classes pass with no list" test "$rc" -eq 0 -a -n "$out"
check "bin, obj and base are not read" hasnt "nope" "$out"

echo '.card { padding: 4px; }' >> "$app/src/App/wwwroot/app.css"
run
check "a layout rule is a hit" bash -c '[ "$1" -eq 1 ] && grep -qF "$(printf "css\tsrc/App/wwwroot/app.css\t.card")" <<< "$2"' _ "$rc" "$out"
check "the message names CODE-07" has "CODE-07" "$out"
sed -i '$d' "$app/src/App/wwwroot/app.css"
echo ':root { color: red; --a: 1; }' >> "$app/src/App/wwwroot/app.css"
run
check "a :root rule with a real declaration is a hit" test "$rc" -eq 1
sed -i '$d' "$app/src/App/wwwroot/app.css"

echo 'var y = El.Div().Class("group-card");' >> "$app/src/App/Page.cs"
run
check "a free class is a hit" bash -c '[ "$1" -eq 1 ] && grep -qF "$(printf "class\tsrc/App/Page.cs\tgroup-card")" <<< "$2"' _ "$rc" "$out"
echo 'var z = El.Div().Class(name);' >> "$app/src/App/Page.cs"
run
check "a call with an expression is a hit" has "(expression)" "$out"
sed -i '$d' "$app/src/App/Page.cs"

run --write
check "--write writes the list" test "$rc" -eq 0 -a "$(cat "$app/scripts/ui-allow.txt")" = "$(printf 'class\tsrc/App/Page.cs\tgroup-card')"
run
check "then it passes" test "$rc" -eq 0

echo 'var y2 = El.Div().Class("group-card");' >> "$app/src/App/Page.cs"
run
check "a second use of the same literal is a new hit (a hit counts n times)" test "$rc" -eq 1
sed -i '$d' "$app/src/App/Page.cs"

sed -i '/group-card/d' "$app/src/App/Page.cs"
run
check "a removed hit asks to shrink the list" bash -c '[ "$1" -eq 1 ] && grep -qF "remove them" <<< "$2" && grep -qF group-card <<< "$2"' _ "$rc" "$out"
run --write
run
check "--write after the removal passes again with an empty list" test "$rc" -eq 0 -a ! -s "$app/scripts/ui-allow.txt"

if [ ${#failed[@]} -gt 0 ]; then echo "ui guard script: red ($(IFS=','; echo "${failed[*]}"))"; exit 1; fi
echo "ui guard script: green"
