#!/usr/bin/env bash
# Proves the page-list logic of tools/walkthrough.cs (TEST-04) without a browser: the start page of an app that has none at "/", the comments, and who runs the behaviours of the start app's own pages
# (the base repository always; an app only when its pages file says @behaviours). Last line: "walkthrough pages: green" or "walkthrough pages: red (what failed)".
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
parse() { DOTNET_NOLOGO=1 nice -n 10 dotnet run "$src/tools/walkthrough.cs" -- --parse-pages "$@" 2>/dev/null; }

printf '# comment\n\n/items/new\n@start /routes\n/items/{{select id from t limit 1}}\n' > "$tmp/own.txt"
printf '# comment\n@behaviours\n/about\n' > "$tmp/named.txt"
: > "$tmp/empty.txt"
out="$(parse "$tmp/own.txt")"
check "an app with its own start page: @start is read, the comment and the blank line are not pages" bash -c 'grep -qx "start=/routes" <<< "$1" && grep -qx "/items/new" <<< "$1" && ! grep -q "^#" <<< "$1" && [ "$(grep -c "^/" <<< "$1")" -eq 2 ]' _ "$out"
check "...its behaviours do not run (they belong to the start app's pages)" bash -c 'grep -qx "behaviours=no" <<< "$1"' _ "$out"
check "...a {{select}} line is kept for the walk to resolve" bash -c 'grep -qF "/items/{{select id from t limit 1}}" <<< "$1"' _ "$out"
check "the base repository runs the behaviours whatever the file says" bash -c 'grep -qx "behaviours=yes" <<< "$1"' _ "$(parse "$tmp/own.txt" in-base)"
out="$(parse "$tmp/named.txt")"
check "an app that names them with @behaviours gets them, its start page stays /" bash -c 'grep -qx "behaviours=yes" <<< "$1" && grep -qx "start=/" <<< "$1"' _ "$out"
out="$(parse "$tmp/empty.txt")"
check "no pages file content: start page /, no behaviours" bash -c 'grep -qx "start=/" <<< "$1" && grep -qx "behaviours=no" <<< "$1"' _ "$out"
printf '/about\n403 /refused\n404 /gone?x=1\n200 /plain\n' > "$tmp/status.txt"
out="$(parse "$tmp/status.txt")"
check "a line '403 /path' names a page that answers that status on purpose; a line without the mark expects 200" bash -c 'grep -qx "/refused expects 403" <<< "$1" && grep -qx "/gone?x=1 expects 404" <<< "$1" && grep -qx "/about" <<< "$1" && grep -qx "200 /plain" <<< "$1"' _ "$out"
out="$(parse "$src/samples/StartApp/walkthrough-pages.txt" in-base)"
check "the start app's own file (in the base) reads as it did" bash -c 'grep -qx "/items/new" <<< "$1" && grep -qx "/settings/ai" <<< "$1" && grep -qx "start=/" <<< "$1"' _ "$out"
out="$(DOTNET_NOLOGO=1 nice -n 10 dotnet run "$src/tools/walkthrough.cs" -- --pill-page 2>/dev/null)"
check "the phone-pill check takes the first page that has a pill (a start page without one is a desk home), and finds none when no page has one" bash -c 'sed -n 1p <<< "$1" | grep -qx "pill /second" && sed -n 2p <<< "$1" | grep -qx "none -"' _ "$out"

if [ "${#failed[@]}" -eq 0 ]; then echo "walkthrough pages: green"; exit 0; fi
echo "walkthrough pages: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
