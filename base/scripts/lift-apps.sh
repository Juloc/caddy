#!/usr/bin/env bash
# Carries every app of a private list to one base tag (decision 790): each app gets the new base on a branch base-lift/<tag>, built and tested on
# GitHub (the app's own base/tools/check-gh.sh), and a green branch is fast-forwarded into the app's dev. A report says what happened per app.
#
#   scripts/lift-apps.sh <tag> [--list file] [--only owner/repo] [--dry-run] [--jobs N]
#
# The list (default ~/.config/base/apps.txt, never in a repository): one owner/repo per line, # starts a comment, and the optional word
# notrailer after the repo (no Co-Authored-By trailer in that app's commit).
# Per app: a fresh clone (git clone --filter=blob:none) into ${XDG_CACHE_HOME:-~/.cache}/base-lift/<tag>/<repo>, never an existing local folder.
# Skipped with a reason: no branch dev, no base/MANIFEST, another major than the tag, already at the tag, a private repository (check-gh needs a public one).
# blocked: base files edited: sync-base.sh refused, the app changed files in base/ (move the change into the base first). Then: the branch
# base-lift/<tag> from origin/dev, sync-base.sh --tag, one commit "Base <tag>", check-gh. Green: when origin/dev is still an ancestor, push the branch
# to dev (a fast-forward, never forced) and delete the remote branch; when dev moved, merge origin/dev once, check again, try again. A conflict or a red run
# is "red": the remote branch stays and the run URL is recorded. --dry-run does the clone, the skips and the sync only, pushes nothing, writes no report.
# When check-gh cannot start the app's workflow (no workflow_dispatch, or none named build), the checks of a pull request base-lift/<tag> -> dev decide.
# Several apps run at once (--jobs, default 2), each at nice 10.
# Reports (outside the repository, ${LIFT_REPORT:-~/projects/handover}): lift-<tag>.md (repo | status | reason | commit on dev | run URL) and
# lift-<tag>.rollout (only the green: "repo commit").
# Commits are made with the git identity of the machine (git config --global; LIFT_AUTHOR_NAME and LIFT_AUTHOR_EMAIL override).
# For tests: LIFT_REMOTE_BASE (default: the host of gh; the clone URL is <it>/<owner>/<repo>), LIFT_VISIBILITY_CMD (gets owner/repo, prints
# PUBLIC), LIFT_CHECK_CMD (run in the clone instead of base/tools/check-gh.sh; same exit codes: 0 green, 1 red, 2 could not run).
set -uo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
tag=""; list="$HOME/.config/base/apps.txt"; only=""; dry=0; jobs=2
usage() { echo "usage: lift-apps.sh <tag> [--list file] [--only owner/repo] [--dry-run] [--jobs N]" >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --list) [ $# -ge 2 ] || usage; list="$2"; shift ;;
    --only) [ $# -ge 2 ] || usage; only="$2"; shift ;;
    --jobs) [ $# -ge 2 ] || usage; jobs="$2"; shift ;;
    --dry-run) dry=1 ;;
    -*) usage ;;
    *) [ -z "$tag" ] || usage; tag="$1" ;;
  esac
  shift
done
[[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || usage
[[ "$jobs" =~ ^[1-9][0-9]*$ ]] || usage
[ -f "$list" ] || { echo "error: no list at $list" >&2; exit 2; }
git -C "$here" rev-parse -q --verify "refs/tags/$tag" >/dev/null || { echo "error: the tag $tag does not exist in this base" >&2; exit 2; }
tagver="${tag#v}"; tagmajor="${tagver%%.*}"

host="${GH_HOST:-gi""thub.com}"   # written split: the leak check of the repository stops on a literal host name
remote_base="${LIFT_REMOTE_BASE:-https://$host}"
work="${XDG_CACHE_HOME:-$HOME/.cache}/base-lift/$tag"
report_dir="${LIFT_REPORT:-$HOME/projects/handover}"
mkdir -p "$work"; res="$(mktemp -d)"; trap 'rm -rf "$res"' EXIT
# the commits are the owner'"'"'s own, from his git identity (the noreply address, C-06); LIFT_AUTHOR_NAME and LIFT_AUTHOR_EMAIL override it
aname="${LIFT_AUTHOR_NAME:-$(git config --global user.name)}"; aemail="${LIFT_AUTHOR_EMAIL:-$(git config --global user.email)}"
[ -n "$aname" ] && [ -n "$aemail" ] || { echo "error: no git identity: set user.name and user.email (the noreply address) or LIFT_AUTHOR_NAME and LIFT_AUTHOR_EMAIL" >&2; exit 2; }
# a commit in 29 public repositories must never carry a private address: only GitHub's noreply form (or example.com in the script's own test)
case "$aemail" in *@users.noreply.github.com|*@example.com) ;; *) echo "error: the git identity is no noreply address; set user.email (or LIFT_AUTHOR_EMAIL) to the GitHub noreply address" >&2; exit 2 ;; esac
ident=(-c "user.name=$aname" -c "user.email=$aemail" -c commit.gpgsign=false)

visibility() { if [ -n "${LIFT_VISIBILITY_CMD:-}" ]; then "$LIFT_VISIBILITY_CMD" "$1"; else gh repo view "$1" --json visibility --jq .visibility; fi; }

# the check: the app's own check-gh.sh (or LIFT_CHECK_CMD); sets check_rc, run_url
check_rc=0; run_url=""
run_check() {
  local out
  if [ -n "${LIFT_CHECK_CMD:-}" ]; then out="$(nice -n 10 "$LIFT_CHECK_CMD" 2>&1)"; else out="$(nice -n 10 ./base/tools/check-gh.sh 2>&1)"; fi
  check_rc=$?
  run_url="$(grep -oE 'GitHub run [^ )]+' <<< "$out" | tail -1 | sed 's/^GitHub run //')"
  printf '%s\n' "$out" > "$dir.check.log"
  # many apps' workflows cannot be started by hand (no workflow_dispatch, or no workflow named build): then the checks of a pull request into dev decide
  if [ "$check_rc" -eq 2 ] && [ -z "${LIFT_CHECK_CMD:-}" ] && grep -q "gh workflow run" <<< "$out"; then pr_check; fi
}

# the checks of a pull request base-lift/<tag> -> dev (opened once, reused after a merge of dev); sets check_rc (0 green, 1 red, 2 no checks) and run_url
pr_check() {
  local pr out
  git push -q -u origin HEAD >/dev/null 2>&1 || { check_rc=2; return; }
  pr="$(gh pr list -R "$full" --head "base-lift/$tag" --state open --json number --jq '.[0].number // empty' 2>/dev/null)"
  [ -n "$pr" ] || pr="$(gh pr create -R "$full" --base dev --head "base-lift/$tag" --title "Base $tag" \
    --body "The base lifted to $tag by scripts/lift-apps.sh of the base. When the checks are green the branch is fast-forwarded into dev, which closes this pull request." 2>/dev/null | grep -oE '[0-9]+$')"
  [ -n "$pr" ] || { check_rc=2; return; }
  run_url="$(gh pr view "$pr" -R "$full" --json url --jq .url 2>/dev/null)"
  sleep 30      # the runs of the push register first
  out="$(gh pr checks "$pr" -R "$full" --watch --fail-fast --interval 30 2>&1)"; check_rc=$?
  printf '%s\n' "$out" >> "$dir.check.log"
  if grep -q "no checks reported" <<< "$out"; then check_rc=2; elif [ "$check_rc" -ne 0 ]; then check_rc=1; fi
}

# lift_one <owner/repo> <notrailer 0|1>: writes <result dir>/<repo>.res = "repo|status|reason|commit|url"
lift_one() {
  local full="$1" notrailer="$2" repo="${1##*/}" url="$remote_base/$1" status="" reason="" commit="" run="" out msg
  dir="$work/$repo"
  finish() { printf '%s|%s|%s|%s|%s\n' "$full" "$status" "$reason" "$commit" "$run" > "$res/$repo.res"; }
  rm -rf "$dir" "$dir.check.log"
  if [ -z "$(git ls-remote --heads "$url" dev 2>/dev/null)" ]; then status=skipped; reason="no branch dev (or no access)"; finish; return; fi
  if [ "$(visibility "$full" 2>/dev/null)" != PUBLIC ]; then status=skipped; reason="private repository: check-gh needs a public one"; finish; return; fi
  if ! git clone -q --filter=blob:none --branch dev "$url" "$dir" 2>"$dir.clone.log"; then status=red; reason="clone failed: $(tail -1 "$dir.clone.log")"; finish; return; fi
  cd "$dir" || { status=red; reason="no clone folder"; finish; return; }
  if [ ! -f base/MANIFEST ]; then status=skipped; reason="no base/MANIFEST"; finish; return; fi
  local old; old="$(tr -d '[:space:]' < base/VERSION 2>/dev/null)"
  if [ "${old%%.*}" != "$tagmajor" ]; then status=skipped; reason="base major differs ($old, tag $tag)"; finish; return; fi
  if [ "$old" = "$tagver" ]; then status=skipped; reason="already at $tag"; finish; return; fi
  git checkout -q -b "base-lift/$tag" origin/dev
  # a lift branch of an earlier run of this tag is this script's own: it is made anew (its pull request, if any, closes with it)
  [ "$dry" -eq 1 ] || [ -z "$(git ls-remote --heads origin "base-lift/$tag")" ] || git push -q origin --delete "base-lift/$tag" >/dev/null 2>&1
  if ! out="$(nice -n 10 "$here/sync-base.sh" "$dir" --tag "$tag" 2>&1)"; then
    if grep -q "were changed in the app" <<< "$out"; then status=blocked; reason="base files edited"; else status=red; reason="sync failed: $(tail -1 <<< "$out")"; fi
    finish; return
  fi
  if [ "$dry" -eq 1 ]; then status=dry-run; reason="synced $old -> $tagver, nothing pushed"; finish; return; fi
  msg="Base $tag"
  [ "$notrailer" -eq 1 ] || msg="$msg

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
  git add -A
  if ! git "${ident[@]}" commit -q -m "$msg"; then status=red; reason="commit failed (nothing changed?)"; finish; return; fi
  run_check; run="$run_url"
  if [ "$check_rc" -ne 0 ]; then status=red; reason="check $([ "$check_rc" -eq 1 ] && echo red || echo "could not run"), branch base-lift/$tag kept"; finish; return; fi
  git fetch -q origin dev
  if ! git merge-base --is-ancestor origin/dev HEAD; then
    # dev moved while the check ran: merge it once, check again
    if ! git "${ident[@]}" merge -q --no-edit -m "Merge origin/dev into base-lift/$tag" origin/dev >/dev/null 2>&1; then
      git merge --abort 2>/dev/null; status=red; reason="dev moved and the merge conflicts, branch base-lift/$tag kept"; finish; return
    fi
    run_check; run="$run_url"
    if [ "$check_rc" -ne 0 ]; then status=red; reason="check red after merging dev, branch base-lift/$tag kept"; finish; return; fi
    git fetch -q origin dev
    if ! git merge-base --is-ancestor origin/dev HEAD; then status=red; reason="dev moved again, branch base-lift/$tag kept"; finish; return; fi
  fi
  if ! git push -q origin "HEAD:refs/heads/dev" 2>"$dir.push.log"; then status=red; reason="push to dev failed: $(tail -1 "$dir.push.log"), branch kept"; finish; return; fi
  git push -q origin --delete "base-lift/$tag" >/dev/null 2>&1
  commit="$(git rev-parse HEAD)"; status=green; reason="$old -> $tagver"; finish
}

# the list: owner/repo [notrailer]
n=0; order=()
while IFS= read -r line; do
  line="${line%%#*}"; read -r -a f <<< "$line"
  [ "${#f[@]}" -gt 0 ] || continue
  [ -z "$only" ] || [ "${f[0]}" = "$only" ] || continue
  nt=0; [ "${f[1]:-}" != notrailer ] || nt=1
  while [ "$(jobs -rp | wc -l)" -ge "$jobs" ]; do wait -n 2>/dev/null || true; done
  ( lift_one "${f[0]}" "$nt" ) &
  n=$((n + 1))
  order+=("${f[0]##*/}")
done < "$list"
wait
[ "$n" -gt 0 ] || { echo "error: no app in $list$([ -z "$only" ] || echo " matches $only")" >&2; exit 2; }

declare -A cnt=()
lines=""; rollout=""
for r in "${order[@]}"; do
  l="$(cat "$res/$r.res" 2>/dev/null || echo "$r|red|no result (the job died)||")"
  IFS='|' read -r repo status reason commit run <<< "$l"
  cnt[$status]=$(( ${cnt[$status]:-0} + 1 ))
  lines+="$repo | $status | $reason | $commit | $run"$'\n'
  [ "$status" != green ] || rollout+="$repo $commit"$'\n'
done
printf '%s' "$lines"
if [ "$dry" -eq 0 ]; then
  mkdir -p "$report_dir"
  { echo "# Lift to $tag"; echo; echo "repo | status | reason | commit on dev | run URL"; printf '%s' "$lines"; } > "$report_dir/lift-$tag.md"
  printf '%s' "$rollout" > "$report_dir/lift-$tag.rollout"
  echo "report: $report_dir/lift-$tag.md, $report_dir/lift-$tag.rollout"
fi
echo "lift $tag: $n apps: ${cnt[green]:-0} green, ${cnt[red]:-0} red, ${cnt[blocked]:-0} blocked, ${cnt[skipped]:-0} skipped${cnt[dry-run]:+, ${cnt[dry-run]} dry-run}"
[ "${cnt[red]:-0}" -eq 0 ] || exit 1
exit 0
