#!/usr/bin/env bash
# The night's hard check (.github/workflows/nightly.yml). Each part writes its result into a report folder; "summary" puts them together.
#
#   scripts/nightly.sh step <report> <label> <command>...       runs the command; red when it fails
#   scripts/nightly.sh walk <report> <label> <walkthrough.sh>   runs the walkthrough (with the desk, as check.sh does) and grades what it found
#   scripts/nightly.sh grade <report> <label> <log> <exit>      grades a walkthrough log that is there already
#   scripts/nightly.sh summary <report> <label>...              writes <report>/summary.md; red when a part is red or a label has no result
#
# <label> starts with the name of the app ("base", "base flows"). The walkthrough reports everything; red at night are: a page wider than its window,
# a table that scrolls the page, a layout shift over 0.05, a console error, a page that did not open and a failed behaviour.
#
# scripts/nightly-known.txt is the baseline: faults that wait for their fix do not turn the night red. One line per app and kind of fault:
#   app|kind|page@view page@view ...|why it is here
# A fault of a known kind on another page or view is new. A behaviour has "-" as its view. "walk aborts: <text in the log>" lets a walk that
# breaks off pass, and the report says that the app was not checked. The list only shrinks: what the baseline commit did not have is red.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
known="${NIGHTLY_KNOWN:-$here/nightly-known.txt}"
marker='# baseline of the night'
hard='px wide in a window|a table is wider than the window|the layout jumped while loading|: console: |: did not open|^- behaviour '

# one result: <report>/<label>.part, first line "ok <label>" or "FAIL <label>", then what to read
record() {
  local report="$1" label="$2" verdict="$3" body="$4"
  mkdir -p "$report"
  { echo "$verdict $label"; [ -z "$body" ] || printf '%s\n' "$body"; } >"$report/${label// /-}.part"
  cat "$report/${label// /-}.part"
  [ "$verdict" = ok ]
}

# the hard faults of a walkthrough log, one "kind<TAB>page@view" each: what changes from run to run (port, size of a shift or an overflow,
# the story of a failed behaviour) is left out, and the kind is cut so that the end of a long line does not count
keys() {
  grep -E '^- ' "$1" | grep -vF 'report only)' | grep -E "$hard" | sed -E \
    -e 's/\t/ /g' -e 's/\\?\|/\//g' -e 's#127\.0\.0\.1:[0-9]+#127.0.0.1#g' \
    -e "s/^- (behaviour '.*'): .*/\1\t-/" \
    -e 's/^- ([^ ]+) @([a-z-]+)( without script)?: (.*)/\4\t\1@\2\3/' -e 's/ without script$/-noscript/' \
    -e 's/^the layout jumped while loading[^\t]*/the layout jumped while loading/' \
    -e 's/^the page is [0-9]+ px wide[^\t]*/the page is wider than its window/' \
    -e 's/^([^\t]{90})[^\t]*/\1/' -e 's/ +\t/\t/' | sort -u
}

# the known list as "app<TAB>kind<TAB>page@view", one line per place
places() {
  awk -F'|' '!/^[[:space:]]*(#|$)/ { n = split($3, at, " "); for (i = 1; i <= n; i++) printf "%s\t%s\t%s\n", $1, $2, at[i] }'
}
# why an entry is there
reason() { awk -F'|' -v a="$1" -v k="$2" '$1 == a && $2 == k { print $4; exit }' "$known"; }

grade() {
  local report="$1" label="$2" log="$3" code="$4" app="${2%% *}" mine faults new seen gone body kind n
  mine="$([ ! -f "$known" ] || places <"$known" | awk -F'\t' -v a="$app" '$1 == a { print $2 "\t" $3 }')"
  if [ "$code" -ge 2 ] || ! grep -qE '^[0-9]+ views, ' "$log"; then
    while IFS=$'\t' read -r kind _; do
      if [[ "$kind" == "walk aborts: "* ]] && grep -qF -- "${kind#walk aborts: }" "$log"; then
        record "$report" "$label" ok "NOT CHECKED: the walkthrough breaks off (known): ${kind#walk aborts: }. $(reason "$app" "$kind")"
        return
      fi
    done <<<"$mine"
    record "$report" "$label" FAIL "the walkthrough did not run to its end (exit $code):"$'\n'"$(tail -n 20 "$log")"
    return
  fi
  faults="$(keys "$log")"
  new="$(grep -vxF -f <(printf '%s\n' "$mine") <<<"$faults" | grep . || true)"
  seen="$(grep -xF -f <(printf '%s\n' "$faults") <<<"$mine" | grep . || true)"
  gone="$(grep -v '^walk aborts: ' <<<"$mine" | grep -vxF -f <(printf '%s\n' "$faults") | grep . || true)"
  body="$(grep -E '^[0-9]+ views, ' "$log"); $(grep -c . <<<"$seen") known hard fault(s), $(grep -c . <<<"$new") new."
  [ -z "$new" ] || body+=$'\nnew:\n'"$(head -n 40 <<<"$new" | awk -F'\t' '{ print "- " $2 ": " $1 }')"
  if [ -n "$seen" ]; then
    body+=$'\nknown:'
    while IFS=$'\t' read -r n kind; do body+=$'\n'"- $n place(s): $kind. $(reason "$app" "$kind")"; done < <(cut -f1 <<<"$seen" | sort | uniq -c | sed -E 's/^ *([0-9]+) /\1\t/')
  fi
  [ -z "$gone" ] || body+=$'\nno longer seen, take it off the known list:\n'"$(awk -F'\t' '{ print "- " $2 ": " $1 }' <<<"$gone")"
  if [ -z "$new" ]; then record "$report" "$label" ok "$body"; else record "$report" "$label" FAIL "$body"; fi
}

# the known list only shrinks: a place the baseline commit did not have is red. The baseline of the list is the first commit with the marker line; an app that
# joins the night later (docker-app) gets its own: the first commit that named a fault of it ("<app>|"), so its first night's faults go in once and then only shrink
shrinks() {
  local report="$1" root first added app own
  root="$(cd "$here/.." && pwd)"
  first="$(git -C "$root" log --reverse --format=%H -S"$marker" -- scripts/nightly-known.txt 2>/dev/null | head -n 1)"
  [ -n "$first" ] || return 0
  added=""
  for app in $(places <"$known" | cut -f1 | sort -u); do
    own="$first"
    if ! git -C "$root" show "$first:scripts/nightly-known.txt" | grep -q "^$app|"; then
      own="$(git -C "$root" log --reverse --format=%H -S"$app|" -- scripts/nightly-known.txt 2>/dev/null | head -n 1)"
      [ -n "$own" ] || continue        # not committed yet: the working copy's first faults of a new app are its baseline
    fi
    added+="$(places <"$known" | awk -F'\t' -v a="$app" '$1 == a' | grep -vxF -f <(git -C "$root" show "$own:scripts/nightly-known.txt" | places) | grep . || true)"$'\n'
  done
  added="$(grep . <<<"$added" || true)"
  [ -z "$added" ] || record "$report" "base known-list" FAIL "the list of known faults grew; it may only shrink:"$'\n'"$added"
}

cmd="${1:-}"; [ $# -eq 0 ] || shift
case "$cmd" in
  step)
    report="$1"; label="$2"; shift 2
    mkdir -p "$report"; log="$report/${label// /-}.log"
    if "$@" >"$log" 2>&1; then record "$report" "$label" ok "$(grep -E '^(check|flows): |^ok   ' "$log" | tail -n 12)"
    else record "$report" "$label" FAIL "$(tail -n 30 "$log")"; fi ;;
  walk)
    report="$1"; label="$2"; walk="$3"; shift 3            # what follows the walk command are its arguments (dev/demo.sh --walk)
    mkdir -p "$report"; log="$report/${label// /-}.log"; code=0
    # WALK_NODESK: an app that leads visits to its desk (DeskOptions.OwnPlaces: the start app with --desk-demo, JulOS) is walked page by page, not as the desk
    WALK_NODESK="${WALK_NODESK:-1}" WALK_APP_ARGS="${WALK_APP_ARGS:---desk-demo}" "$walk" "$@" >"$log" 2>&1 || code=$?
    pictures="$(sed -n 's/^Pictures: \(.*\) (look at them.*/\1/p' "$log" | tail -n 1)"
    [ -z "$pictures" ] || [ ! -d "$pictures" ] || cp -r "$pictures" "$report/${label// /-}-pictures"
    grade "$report" "$label" "$log" "$code" ;;
  grade) grade "$@" ;;
  keys) keys "$1" ;;
  summary)
    report="$1"; shift
    mkdir -p "$report"; red=()
    shrinks "$report" >/dev/null || true
    for label in "$@"; do
      part="$report/${label// /-}.part"
      [ -f "$part" ] || record "$report" "$label" FAIL "no result: its job stopped before this part" >/dev/null
    done
    for part in "$report"/*.part; do
      read -r verdict label <"$part"
      [ "$verdict" = ok ] || red+=("$label")
    done
    if [ "${#red[@]}" -eq 0 ]; then status="nightly: green ($# parts)"; else status="nightly: red ($(IFS=';'; echo "${red[*]}" | sed 's/;/, /g'))"; fi
    left="$([ ! -f "$known" ] || places <"$known" | awk -F'\t' '{ n[$1]++; all++ } END { printf "%d", all; for (a in n) printf "%s%s %d", (i++ ? ", " : " ("), a, n[a]; if (i) printf ")" }')"
    { echo "$status"; echo "known faults left on the baseline: ${left:-0}"; for part in "$report"/*.part; do echo; echo "## $(head -n 1 "$part")"; [ "$(wc -l <"$part")" -le 1 ] || { echo; echo '```'; tail -n +2 "$part"; echo '```'; }; done; } >"$report/summary.md"
    echo "$status"
    [ "${#red[@]}" -eq 0 ] ;;
  *) echo "usage: nightly.sh step|walk|grade|summary <report> ... | keys <log>" >&2; exit 2 ;;
esac
