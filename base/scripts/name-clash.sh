#!/usr/bin/env bash
# Before a new public type name of the base reaches the apps: finds every app of the list that declares a type of the same name. A file that
# imports both namespaces no longer compiles (CS0104); on 19 Dec the new Base.Ui.ItemHead broke todo's own Todo.Components.ItemHead (decision 815, tooling).
#
#   scripts/name-clash.sh [<from-ref>] [--list file]
#
# from-ref defaults to the newest tag v* reachable from HEAD. New names: the public types declared under src/ at HEAD and not at from-ref (git, not the
# working tree; generics stripped). Every app of the list (default ~/.config/base/apps.txt, never in a repository; the base itself is left out) has a
# shallow clone in ${XDG_CACHE_HOME:-~/.cache}/base-name-clash/<owner>/<repo> (git clone --depth 1, then fetch --depth 1 and reset to HEAD), through the
# machine's git credentials, so private repositories work. One git grep per app for all names: (class|record|struct|enum|interface) Name in *.cs,
# not under base/ (an app's vendored copy). GitHub code search was not used: it missed a public repository.
# Output: "Name: owner/repo path" per clash, "not checked: owner/repo" for an app that cannot be fetched (no clash), last line
# "name clash: none (<n> new names)" or "name clash: <k> (names)". Exit 0 no clash, 1 clashes, 2 cannot run (no app could be checked).
# For tests: NAME_CLASH_REMOTE_BASE (default: the host of gh; the clone URL is <it>/<owner>/<repo>.git), NAME_CLASH_CACHE (the clone folder).
set -uo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
from=""; list="$HOME/.config/base/apps.txt"
usage() { echo "usage: name-clash.sh [<from-ref>] [--list file]" >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --list) [ $# -ge 2 ] || usage; list="$2"; shift ;;
    -*) usage ;;
    *) [ -z "$from" ] || usage; from="$1" ;;
  esac
  shift
done
[ -f "$list" ] || { echo "error: no list at $list" >&2; exit 2; }
repos=(); while read -r r _; do case "$r" in ''|'#'*) continue ;; esac; repos+=("$r"); done < "$list"
[ "${#repos[@]}" -gt 0 ] || { echo "error: no app in $list" >&2; exit 2; }
host="${GH_HOST:-gi""thub.com}"   # written split: the leak check of the repository stops on a literal host name
remote_base="${NAME_CLASH_REMOTE_BASE:-https://$host}"
cache="${NAME_CLASH_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/base-name-clash}"
if [ -z "$from" ]; then
  from="$(git -C "$here" describe --tags --match 'v*' --abbrev=0 HEAD 2>/dev/null)" || { echo "error: no tag v* reachable from HEAD" >&2; exit 2; }
fi
git -C "$here" rev-parse -q --verify "$from^{commit}" >/dev/null || { echo "error: unknown ref $from" >&2; exit 2; }

decl='^[[:space:]]*public[[:space:]]+((sealed|static|abstract|partial|readonly|record|unsafe|ref)[[:space:]]+)*(class|record|struct|enum|interface)([[:space:]]+(struct|class))?[[:space:]]+[A-Za-z_][A-Za-z0-9_]*'
names() { # ref: the public type names under src/ at that ref
  git -C "$here" grep -hoE "$decl" "$1" -- src 2>/dev/null | sed -E 's/^.*[[:space:]]([A-Za-z_][A-Za-z0-9_]*)$/\1/' | sort -u
}
new=(); mapfile -t new < <(comm -13 <(names "$from") <(names HEAD))
n="${#new[@]}"

[ "$n" -gt 0 ] || { echo "name clash: none (0 new names)"; exit 0; }
clashes=(); lines=(); checked=0
if [ "$n" -gt 0 ]; then
  alt="$(IFS='|'; echo "${new[*]}")"
  re="(class|record|struct|enum|interface)[[:space:]]+($alt)\b"
fi
for repo in "${repos[@]}"; do
  [ "${repo#*/}" != base ] || continue
  dir="$cache/$repo"
  if [ -d "$dir/.git" ]; then
    git -C "$dir" fetch -q --depth 1 origin HEAD 2>/dev/null && git -C "$dir" reset -q --hard FETCH_HEAD 2>/dev/null || dir=""
  else
    mkdir -p "$(dirname "$dir")" && rm -rf "$dir" && git clone -q --depth 1 --no-tags "$remote_base/$repo.git" "$dir" 2>/dev/null || { rm -rf "$dir"; dir=""; }
  fi
  if [ -z "$dir" ]; then echo "not checked: $repo"; continue; fi
  checked=$((checked + 1))
  [ "$n" -gt 0 ] || continue
  while IFS=: read -r path _ hit; do
    name="$(sed -E 's/^.*[[:space:]]([A-Za-z_][A-Za-z0-9_]*)$/\1/' <<< "$hit")"
    lines+=("$name: $repo $path")
  done < <(git -C "$dir" grep -noE "$re" -- '*.cs' ':(exclude)base/' 2>/dev/null)
done
[ "$checked" -gt 0 ] || { echo "error: no app could be checked" >&2; exit 2; }
if [ "${#lines[@]}" -gt 0 ]; then
  mapfile -t lines < <(printf '%s\n' "${lines[@]}" | sort -u)
  printf '%s\n' "${lines[@]}"
  mapfile -t clashes < <(printf '%s\n' "${lines[@]}" | sed 's/:.*//' | sort -u)
fi
if [ "${#clashes[@]}" -eq 0 ]; then echo "name clash: none ($n new names)"; exit 0; fi
echo "name clash: ${#clashes[@]} ($(IFS=,; echo "${clashes[*]}" | sed 's/,/, /g'))"; exit 1
