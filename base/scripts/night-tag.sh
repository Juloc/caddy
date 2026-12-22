#!/usr/bin/env bash
# The base's dev tag after a green night, and the lift of the apps to it (decision 815). Machine-local: called every few minutes by the owner's loop,
# it does nothing until there is something to do, so a second call is harmless.
#
#   scripts/night-tag.sh                      after a green night: tag the night's head, publish the pre-release, set VERSION on, lift every app
#   scripts/night-tag.sh --hotfix [--only owner/repo]   a fix that breaks nothing else: tag dev's head now (its own run green), lift one app or all
#   ... [--dry-run] says what it would do and changes nothing; [--no-lift] tags without lifting.
#
# Regular (once a day at most): the latest run of nightly.yml on the branch nightly-run is green and less than a day old, its head is on dev and
# untagged, dev's own run of the tests workflow is green for it, and no other regular tag was made today. A red night: nothing (night-check names it).
# Hotfix: dev's head, its own tests run green; no night, no daily limit (the owner's yes of 19 Dec; the rule is in docs/DEVELOPMENT.md).
# Then: the annotated tag v<VERSION> at that commit ("night: ..." or "hotfix: ..."), the GitHub pre-release with the CHANGELOG section of that version,
# one commit on dev that sets VERSION (and Kit/VERSION) to the next dev number with a new CHANGELOG heading, and scripts/lift-apps.sh <tag>
# (report lift-<tag>.md in ${LIFT_REPORT:-~/projects/handover}). One line goes to ${NIGHT_TAG_LOG:-~/projects/handover/auto-log.md}.
# Works in its own clone (${XDG_CACHE_HOME:-~/.cache}/base-night-tag), never in a chat's checkout. No deploys.
set -uo pipefail

here="$(cd "$(dirname "$0")/.." && pwd)"
hotfix=0; only=""; dry=0; lift=1
while [ $# -gt 0 ]; do
  case "$1" in
    --hotfix) hotfix=1 ;;
    --only) [ $# -ge 2 ] || { echo "usage: night-tag.sh [--hotfix] [--only owner/repo] [--dry-run] [--no-lift]" >&2; exit 2; }; only="$2"; shift ;;
    --dry-run) dry=1 ;;
    --no-lift) lift=0 ;;
    *) echo "usage: night-tag.sh [--hotfix] [--only owner/repo] [--dry-run] [--no-lift]" >&2; exit 2 ;;
  esac
  shift
done
[ -z "$only" ] || [ "$hotfix" = 1 ] || { echo "error: --only is for a hotfix; a night's tag lifts every app" >&2; exit 2; }

log="${NIGHT_TAG_LOG:-$HOME/projects/handover/auto-log.md}"
say() { echo "$*"; }
note() { [ "$dry" = 1 ] && { echo "(dry run) log: $*"; return; }; echo "$(date '+%Y-%m-%d %H:%M') | night-tag | $*" >> "$log"; }

exec 9>"${XDG_RUNTIME_DIR:-/tmp}/base-night-tag.lock"; flock -n 9 || { say "another night-tag runs"; exit 0; }

origin="$(git -C "$here" remote get-url origin)"
repo="$(sed -E 's#^.*[:/]([^/]+/[^/]+)$#\1#; s#\.git$##' <<<"$origin")"
clone="${XDG_CACHE_HOME:-$HOME/.cache}/base-night-tag"
[ -d "$clone/.git" ] || git clone -q "$origin" "$clone" || { say "error: cannot clone $repo"; exit 1; }
git -C "$clone" fetch -q --tags --prune origin || { say "error: cannot fetch"; exit 1; }

# which commit
if [ "$hotfix" = 1 ]; then
  sha="$(git -C "$clone" rev-parse origin/dev)"; kind="hotfix"
else
  run="$(gh run list -R "$repo" --workflow nightly.yml --branch nightly-run -L 1 --json status,conclusion,headSha,createdAt,url \
        --jq '.[0] | "\(.status) \(.conclusion) \(.headSha) \(.createdAt) \(.url)"' 2>/dev/null)" || { say "error: no nightly run readable"; exit 1; }
  read -r status conclusion sha created url <<<"$run"
  [ "$status" = completed ] || { say "the night is not done yet"; exit 0; }
  [ "$conclusion" = success ] || { say "the night is red ($url): no tag, no lift"; exit 0; }
  age=$(( $(date +%s) - $(date -d "$created" +%s) ))
  [ "$age" -lt 86400 ] || { say "the last green night is older than a day: nothing to tag"; exit 0; }
  kind="night"
fi
git -C "$clone" merge-base --is-ancestor "$sha" origin/dev || { say "error: ${sha:0:8} is not on dev"; exit 1; }
if [ -n "$(git -C "$clone" tag --points-at "$sha" 'v*')" ]; then say "${sha:0:8} is tagged already"; exit 0; fi
if [ "$kind" = night ]; then
  today="$(date +%F)"
  for t in $(git -C "$clone" tag -l 'v*' --sort=-creatordate | head -n 5); do
    [ "$(git -C "$clone" for-each-ref --format='%(creatordate:short)' "refs/tags/$t")" = "$today" ] || continue
    case "$(git -C "$clone" tag -l --format='%(contents:subject)' "$t")" in night:*) say "a night's tag was made today already ($t)"; exit 0 ;; esac
  done
fi
ok="$(gh run list -R "$repo" --workflow tests --branch dev --commit "$sha" --json conclusion --jq '[.[] | select(.conclusion == "success")] | length' 2>/dev/null)"
[ "${ok:-0}" -gt 0 ] || { say "dev's own run is not green for ${sha:0:8} (yet): no tag"; exit 0; }

version="$(git -C "$clone" show "$sha:VERSION" | tr -d '[:space:]')"
tag="v$version"
if git -C "$clone" rev-parse -q --verify "refs/tags/$tag" >/dev/null; then
  note "BLOCKED | $tag exists at another commit; VERSION at ${sha:0:8} was not set on"; say "error: $tag exists already"; exit 1
fi
notes="$(git -C "$clone" show "$sha:CHANGELOG.md" | awk -v v="## $version " 'index($0, v) == 1 { on = 1; next } on && /^## / { exit } on' | sed '/./,$!d')"
[ -n "$notes" ] || notes="See CHANGELOG.md."
subject="$kind: $tag at ${sha:0:8}"
say "tag $tag at ${sha:0:8} ($kind)"
# name clash (tooling under decision 815): a new public type name of the base that an app declares too breaks that app's build (CS0104). Only logged: the
# lift builds every app and leaves a clashing one red. Exit 2 (cannot run, or the commit predates the script) never stops the tag.
clash_note=""
if git -C "$clone" checkout -q --detach "$sha" 2>/dev/null && [ -x "$clone/scripts/name-clash.sh" ]; then
  clash_out="$("$clone/scripts/name-clash.sh" 2>&1)"; clash_rc=$?
  case "$clash_rc" in
    0) say "$(tail -n1 <<<"$clash_out")" ;;
    1) say "$clash_out"; clash_note="; $(tail -n1 <<<"$clash_out"): $(head -n -1 <<<"$clash_out" | paste -sd ';' | sed 's/;/; /g')" ;;
    *) say "name clash: could not run ($(tail -n1 <<<"$clash_out"))" ;;
  esac
fi
if [ "$dry" = 1 ]; then
  say "(dry run) would tag, publish the pre-release, set VERSION on and $( [ "$lift" = 1 ] && echo "lift ${only:-every app}" || echo "not lift")"; exit 0
fi

aname="$(git config --global user.name)"; aemail="$(git config --global user.email)"
case "$aemail" in *@users.noreply.github.com) ;; *) say "error: the git identity is no noreply address"; exit 1 ;; esac
ident=(-c "user.name=$aname" -c "user.email=$aemail" -c commit.gpgsign=false -c tag.gpgsign=false)

git -C "$clone" "${ident[@]}" tag -a "$tag" "$sha" -m "$subject" && git -C "$clone" push -q origin "refs/tags/$tag" \
  || { note "FAILED | could not push the tag $tag"; exit 1; }
gh release create "$tag" -R "$repo" --prerelease --verify-tag --title "${tag#v}" --notes "$notes" >/dev/null \
  || note "the tag $tag stands, its pre-release could not be made"

# VERSION on: 2.0.1-dev.66 -> 2.0.1-dev.67, with a new CHANGELOG heading (a release version is not set on here)
if [[ "$version" =~ ^(.*-dev\.)([0-9]+)$ ]]; then
  next="${BASH_REMATCH[1]}$(( BASH_REMATCH[2] + 1 ))"
  for try in 1 2; do
    git -C "$clone" fetch -q origin && git -C "$clone" checkout -q --detach origin/dev
    [ "$(tr -d '[:space:]' < "$clone/VERSION")" = "$version" ] || { say "VERSION on dev is no longer $version: left as it is"; break; }
    echo "$next" > "$clone/VERSION"; [ -f "$clone/src/Base.Ui/Kit/VERSION" ] && echo "$next" > "$clone/src/Base.Ui/Kit/VERSION"
    python3 - "$clone/CHANGELOG.md" "$version" "$next" "$(date +'%-d %b')" <<'EOF'
import sys
p, v, n, day = sys.argv[1:]
s = open(p).read()
head = f"## {v} (on dev;"
i = s.find(head)
if i >= 0:
    j = s.index("\n", i)
    rest = s[i + len(head):j]          # " the release will be 2.0.1)"
    s = s[:i] + f"## {n} (on dev;{rest}\n\n## {v} (tagged {day})" + s[j:]
    open(p, "w").write(s)
EOF
    git -C "$clone" add VERSION CHANGELOG.md src/Base.Ui/Kit/VERSION 2>/dev/null
    git -C "$clone" "${ident[@]}" commit -q -m "Version $next (untagged): $version is tagged ($kind)" \
      && git -C "$clone" push -q origin HEAD:dev && break
    say "dev moved while VERSION was set on; again"
  done
fi

if [ "$lift" = 1 ]; then
  git -C "$clone" fetch -q origin && git -C "$clone" checkout -q --detach origin/dev      # the lift script of dev's head, which knows the tag
  args=("$tag"); [ -n "$only" ] && args+=(--only "$only")
  nice -n 10 "$clone/scripts/lift-apps.sh" "${args[@]}" > "${XDG_CACHE_HOME:-$HOME/.cache}/base-night-tag-lift.log" 2>&1
  rc=$?
  report="${LIFT_REPORT:-$HOME/projects/handover}/lift-$tag.md"
  counts="$(grep -oE '\| (green|red|blocked|skipped)' "$report" 2>/dev/null | sort | uniq -c | awk '{ printf "%s%s %s", (n++ ? ", " : ""), $1, $3 }')"
  note "done | $tag at ${sha:0:8} ($kind), lift ${only:-all apps}: ${counts:-no report (exit $rc)}; report lift-$tag.md${clash_note}"
else
  note "done | $tag at ${sha:0:8} ($kind), no lift${clash_note}"
fi
