#!/usr/bin/env bash
# What is out of date in the base (OPS-07): packages within the .NET line we hold (an LTS line), the actions of the workflows,
# and the images of the start app. Run before every release; it asks the sources live, never a remembered version.
#
#   scripts/outdated.sh
#
# Exit code 0: nothing within the line is out of date. 1: something is; update it, or write down in docs/DECISIONS.md why it waits.
# A newer major version (a new .NET line) is only shown: moving to it is the owner's decision.
set -uo pipefail
source "$(dirname "$0")/lib.sh"
cd "$BASE_ROOT"
behind=0

echo "Packages (NuGet), newest within their major version:"
within="$(dotnet list base.slnx package --outdated --highest-minor 2>/dev/null | grep '>' | sort -u)"
if [ -n "$within" ]; then echo "$within" | sed 's/^ *> */  OUTDATED /'; behind=1; else echo "  up to date"; fi
major="$(dotnet list base.slnx package --outdated 2>/dev/null | grep '>' | sort -u)"
[ -z "$major" ] || { echo "  newer major versions (the owner decides):"; echo "$major" | sed 's/^ *> */    /'; }

echo
echo "Actions of the workflows (pinned by commit, OPS-06):"
if command -v gh >/dev/null 2>&1; then
  actions="$(grep -rhoE 'uses: [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@[0-9a-f]{40} # v[0-9.]+' .github/workflows templates/app 2>/dev/null | sort -u | while read -r _ ref _ tag; do
    repo="${ref%@*}"
    latest="$(gh api "repos/$repo/releases/latest" --jq .tag_name 2>/dev/null || echo '?')"
    if [ "$latest" = "$tag" ] || [ "$latest" = "?" ]; then echo "  $repo $tag"; else echo "  OUTDATED $repo $tag -> $latest"; fi
  done)"
  echo "$actions"
  ! grep -q OUTDATED <<< "$actions" || behind=1
else
  echo "  (gh is missing: not checked)"
fi

echo
echo "Images (a floating tag gets its patches at the next build; a new major is the owner's decision):"
grep -hoE '(FROM( --platform=[^ ]+)? [^ ]+|image: [^ ]+)' templates/app/Dockerfile templates/app/docker-compose.yml | sed 's/^FROM \(--platform=[^ ]* \)\{0,1\}//; s/^image: //' | sort -u | sed 's/^/  /'

exit $behind
