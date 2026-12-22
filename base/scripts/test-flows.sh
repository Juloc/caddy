#!/usr/bin/env bash
# Proves the flow runner (tools/flows.sh, docs/FLOWS.md) on the start app's throwaway instance: the start app's flows pass, and a planted wrong
# "expect" fails with the flow, the step and a screenshot. Needs Docker and Chromium. Last line: "flows test: green" or "flows test: red (what failed)".
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
if [ -z "${DEVQ_HELD:-}" ] && command -v devq >/dev/null 2>&1; then exec devq env DEVQ_HELD=1 nice -n 10 bash "$0" "$@"; fi
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }

printf 'open /\nclick New entry\n' > "$tmp/nostep.flow"
out="$("$src/tools/flows.sh" http://127.0.0.1:1 "$tmp/nostep.flow" 2>&1)"; status=$?
check "a line that is no step is refused before a browser starts (exit 2, the line named)" bash -c '[ "$1" -eq 2 ] && grep -q "line 2 is no step" <<< "$2"' _ "$status" "$out"

out="$(FLOW_OUT="$tmp/green" "$src/tools/walkthrough.sh" --flows "$src"/samples/StartApp/flows/*.flow 2>&1)"; status=$?
printf '%s\n' "$out" | sed 's/^/    /'
check "the start app's flows pass at both widths (exit 0)" bash -c '[ "$1" -eq 0 ] && grep -q "^flows: green" <<< "$2" && [ "$(grep -c "^ok " <<< "$2")" -eq 10 ]' _ "$status" "$out"

printf 'open /\nexpect text this text is on no page\nopen /about\n' > "$tmp/planted.flow"
out="$(WALK_BUILT=1 FLOW_OUT="$tmp/red" "$src/tools/walkthrough.sh" --flows "$tmp/planted.flow" 2>&1)"; status=$?
printf '%s\n' "$out" | sed 's/^/    /'
check "a planted wrong expect fails (exit 1) and names flow, width and step" bash -c '[ "$1" -eq 1 ] && grep -qF "FAIL planted at 375 px, step 2 \"expect text this text is on no page\"" <<< "$2" && grep -qF "FAIL planted at 1440 px, step 2" <<< "$2"' _ "$status" "$out"
check "...with a screenshot per width and a line in failures.txt" bash -c '[ -s "$1/planted-375.png" ] && [ -s "$1/planted-1440.png" ] && [ "$(wc -l < "$1/failures.txt")" -eq 2 ]' _ "$tmp/red"

# a single choice of the category picker submits on change and the page goes away under the step: that is a pass, not a TypeError
printf 'open /base/catalog?only=category-picker\nfill Rent = yes\nexpect url /base/catalog\n' > "$tmp/picker.flow"
out="$(WALK_BUILT=1 FLOW_OUT="$tmp/picker" "$src/tools/walkthrough.sh" --flows "$tmp/picker.flow" 2>&1)"; status=$?
printf '%s\n' "$out" | sed 's/^/    /'
check "a control that submits on change passes the fill step (exit 0)" bash -c '[ "$1" -eq 0 ] && grep -q "^flows: green" <<< "$2"' _ "$status" "$out"

if [ "${#failed[@]}" -eq 0 ]; then echo "flows test: green"; exit 0; fi
echo "flows test: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
