#!/usr/bin/env bash
# Proves how tools/walkthrough.sh picks the app's project when WALK_PROJECT is unset: the web project, never a library that sorts before it
# (App.Core before App under LC_ALL=C), and of several web projects the one named like the repository (origin, then folder; without case), else the shortest name. No Docker, no browser.
# Last line: "walkthrough project test: green" or "... red (what failed)".
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
eval "$(sed -n '/^pick_project() {$/,/^}$/p' "$src/tools/walkthrough.sh")"
export -f pick_project
proj() { mkdir -p "$1"; printf '%s\n' "$2" > "$1/$(basename "$1").csproj"; }
lib='<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="Base.Web.csproj" /></ItemGroup></Project>'
web='<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="Base.Web.csproj" /></ItemGroup></Project>'
exe='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><ProjectReference Include="Base.Web.csproj" /></ItemGroup></Project>'

mkdir -p "$tmp/a"; proj "$tmp/a/src/App.Core" "$lib"; proj "$tmp/a/src/App" "$web"
check "a library that sorts before the web project is not picked (LC_ALL=C)" bash -c 'cd "$1" && [ "$(LC_ALL=C pick_project a)" = src/App ]' _ "$tmp/a"
check "...nor under another locale" bash -c 'cd "$1" && [ "$(LC_ALL=en_US.UTF-8 pick_project a)" = src/App ]' _ "$tmp/a"
mkdir -p "$tmp/b"; proj "$tmp/b/src/Alpha" "$web"; proj "$tmp/b/src/Zeta" "$exe"
check "of two programs the one named like the repository folder wins" bash -c 'cd "$1" && [ "$(pick_project Alpha)" = src/Alpha ] && [ "$(pick_project other)" = src/Zeta ]' _ "$tmp/b"
mkdir -p "$tmp/d"; proj "$tmp/d/src/JulOS.SignIn" "$web"; proj "$tmp/d/src/JulOS" "$web"
check "the name matches without case (a checkout folder julos)" bash -c 'cd "$1" && [ "$(pick_project julos)" = src/JulOS ]' _ "$tmp/d"
check "the origin's name wins over a worktree's folder name" bash -c 'cd "$1" && [ "$(pick_project JulOS julos-flows)" = src/JulOS ]' _ "$tmp/d"
check "with no name that matches, the shortest program name wins (JulOS before JulOS.SignIn)" bash -c 'cd "$1" && [ "$(LC_ALL=C pick_project other)" = src/JulOS ]' _ "$tmp/d"
mkdir -p "$tmp/c"; proj "$tmp/c/src/Only" "$lib"
check "with no program the first project that uses Base.Web is the fallback" bash -c 'cd "$1" && [ "$(pick_project c)" = src/Only ]' _ "$tmp/c"

if [ "${#failed[@]}" -eq 0 ]; then echo "walkthrough project test: green"; exit 0; fi
echo "walkthrough project test: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
