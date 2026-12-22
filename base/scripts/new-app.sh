#!/usr/bin/env bash
# Makes a new app of 1.0 from the base: a copy of the base (base/) and of the start project (server pages from C# components, services, texts files),
# with its own name, namespace and colour, its tests (with the page budgets), its Docker files, its CI workflow and its docs.
#
#   scripts/new-app.sh <name> <target folder> [--accent <hue 0-359> | --color <#rrggbb>] [--title "Name people see"] [--head] [--pre]
#
#   name     short technical name in kebab-case (C-18): lower case, digits, dash. It names the repository, the folder, the image, the Compose project and the cookie.
#   target   a folder that does not exist yet or is empty; its own name is kebab-case too (C-18)
#   --accent the colour of the app as an angle on the colour wheel (COLOR-01), default 299
#   --color  the colour of the app as a colour (#rrggbb): written as --accent-color (and as AccentColor where the app's definition names an accent)
#   --title  the name people see: free text ("My App"); default: the name with capitals
#   --head   make it from this working tree as it is, unreleased changes included (to try them); by default from the newest stable release (tag vX.Y.Z, highest major)
#   --pre    pre-release tags (vX.Y.Z-dev.1) are candidates too
#
# Which project is the start project, and what it is called, stands in lib.sh (START_APP_*): this script knows nothing else about it.
# Afterwards: cd <target> && docker compose up -d --build, open http://localhost:8080, read the setup code with docker compose logs app.
set -euo pipefail
source "$(dirname "$0")/lib.sh"

name="${1:-}"; target="${2:-}"; shift $(( $# >= 2 ? 2 : $# ))
accent=299; color=""; title=""; source_mode=release; pre=""
while [ $# -gt 0 ]; do
  case "$1" in
    --accent) accent="${2:-}"; shift 2 ;;
    --color) color="$(tr 'A-F' 'a-f' <<< "${2:-}")"; shift 2 ;;
    --title) title="${2:-}"; shift 2 ;;
    --head) source_mode=head; shift ;;
    --pre) pre=pre; shift ;;
    *) fail "unknown argument: $1" ;;
  esac
done

[[ "$name" =~ ^[a-z][a-z0-9-]{1,30}$ ]] || fail "usage: new-app.sh <name> <target folder> [--accent <hue>] [--title <text>]   (name: lower case, digits, dash)"
[ -n "$target" ] || fail "the target folder is missing"
[[ "$(basename "$target")" =~ ^[a-z0-9][a-z0-9-]*$ ]] || fail "the name of the target folder is kebab-case (C-18): lower case letters, digits and dashes, like $name"
[[ "$accent" =~ ^[0-9]{1,3}$ ]] && [ "$accent" -lt 360 ] || fail "--accent is an angle from 0 to 359"
if [ -n "$color" ]; then
  [[ "$color" =~ ^#[0-9a-f]{6}$ ]] || fail "--color is a colour like #00e5ff"
  # the hue of the colour (HSL, close enough for the places that still read AccentHue)
  accent="$(awk -v r=$((16#${color:1:2})) -v g=$((16#${color:3:2})) -v b=$((16#${color:5:2})) 'BEGIN {
    mx = r; if (g > mx) mx = g; if (b > mx) mx = b; mn = r; if (g < mn) mn = g; if (b < mn) mn = b; d = mx - mn
    if (d == 0) h = 0; else if (mx == r) h = 60 * ((g - b) / d); else if (mx == g) h = 60 * ((b - r) / d + 2); else h = 60 * ((r - g) / d + 4)
    if (h < 0) h += 360; printf "%d", h % 360 }')"
fi
if [ -e "$target" ] && [ -n "$(ls -A "$target" 2>/dev/null)" ]; then fail "the target folder '$target' is not empty"; fi

# notes -> Notes, my-app -> MyApp, "My App"
ns=""; words=""
IFS='-' read -ra parts <<< "$name"
for p in "${parts[@]}"; do
  [ -n "$p" ] || fail "the name must not contain two dashes in a row or end with one"
  cap="$(tr '[:lower:]' '[:upper:]' <<< "${p:0:1}")${p:1}"
  ns+="$cap"; words+="${words:+ }$cap"
done
[[ "$ns" =~ ^[A-Z] ]] || fail "the name must start with a letter"
[ -n "$title" ] || title="$words"
[[ "$title" != *[\"\\\&\|\<\>]* ]] || fail "--title must not contain quotes, backslash, &, | or angle brackets"
[ "$ns" != "Base" ] || fail "the name 'base' is taken"
use_source "$source_mode" any "$pre"
[ "$(layout_of_source)" -eq 1 ] || fail "$BASE_FROM is a base of 0.x (no src/Base.Ui): new-app.sh makes apps of 1.0; use --head, or a release of 1.0"
start="$BASE_SRC/$START_APP_DIR"
[ -f "$start/$START_APP_NAME.csproj" ] || fail "the start app is not at $START_APP_DIR in $BASE_FROM (START_APP_* in scripts/lib.sh)"
version="$(tr -d '[:space:]' < "$BASE_SRC/VERSION")"

mkdir -p "$target"
target="$(cd "$target" && pwd)"
app="$target/src/$ns"
tests="$target/tests/$ns.Tests"

# 1. the base
copy_base "$target"

# 2. the start project under its new name. The files of its walkthrough and of its page budget go where an app keeps them (scripts/, tests/). Its flow tests (flows/) stay here: they are the start app's own.
mkdir -p "$app"
(cd "$start" && find . -type f -not -path './bin/*' -not -path './obj/*' -not -path './data/*' -not -path './flows/*' -not -name Dockerfile -not -name docker-compose.yml \
    -not -name walkthrough-pages.txt -not -name walkthrough-seed.sql -not -name budget-seed.sql -print0 | xargs -0 cp --parents -t "$app/")
for f in $(cd "$app" && find . -name "*$START_APP_NAME*" -not -path './obj/*' | sort -r); do   # deepest first: a folder is renamed after what is in it
  d="$(dirname "$f")"; b="$(basename "$f")"; mv "$app/$f" "$app/$d/${b//$START_APP_NAME/$ns}"
done
# the display name is the one quoted word; every other occurrence is a name (class, namespace, folder, id)
grep -rlZ -e "$START_APP_NAME" -e "$START_APP_ID" "$app" | xargs -0 -r sed -i \
  -e "s|\"$START_APP_TITLE\"|\"$title\"|g" -e "s/$START_APP_NAME/$ns/g" -e "s/$START_APP_ID/$name/g"
sed -i -e 's#\.\.\\\.\.\\src\\#..\\..\\base\\src\\#' "$app/$ns.csproj"
css="$app/Assets/app.css"
[ -f "$css" ] || css="$app/wwwroot/app.css"
if [ -f "$css" ]; then
  sed -i "s/--accent-hue: [0-9]*;/--accent-hue: $accent;/" "$css"
  [ -z "$color" ] || sed -i "s/--accent-hue: [0-9]*;/--accent-color: $color;/" "$css"
fi
# an app definition that names its accent in code carries the same colour (CONTRACT-02)
host="$(grep -rlE 'AccentHue = [0-9]+' "$app" --include=*.cs | head -1 || true)"
if [ -n "$host" ]; then
  sed -i "s/AccentHue = [0-9]*,/AccentHue = $accent,/" "$host"
  [ -z "$color" ] || sed -i "s|^\(  *\)AccentHue = $accent,.*|\1AccentColor = \"$color\",                        // the same colour as --accent-color in its app.css\n\1AccentHue = $accent,                              // its hue, for what still reads a hue|" "$host"
fi

# 3. the files at the root
render() { sed -e "s|{{NAME}}|$name|g" -e "s|{{NS_UPPER}}|$(tr '[:lower:]-' '[:upper:]_' <<< "$name")|g" -e "s|{{NS}}|$ns|g" -e "s|{{TITLE}}|$title|g" -e "s|{{BASE_VERSION}}|$version|g" -e "s|{{ACCENT}}|$accent|g" "$1" > "$2"; }
render "$BASE_SRC/templates/app/Dockerfile" "$target/Dockerfile"
[ -d "$target/base/ui" ] || sed -i '/^COPY .*\/ui /d' "$target/Dockerfile"       # a base of 1.0 whose modules carry their own look has no ui/ to copy
render "$BASE_SRC/templates/app/docker-compose.yml" "$target/docker-compose.yml"
cp "$BASE_SRC/global.json" "$BASE_SRC/.gitignore" "$BASE_SRC/.dockerignore" "$target/"
# the package versions: a base with build/Packages.props (2.0.1) has them in one file that the copy carries, and the root file only imports it; an older base has them in its root file
if [ -f "$BASE_SRC/build/Packages.props" ] && [ -f "$BASE_SRC/templates/app/Directory.Packages.props" ]; then cp "$BASE_SRC/templates/app/Directory.Packages.props" "$target/"; else cp "$BASE_SRC/Directory.Packages.props" "$target/"; fi
# every text file LF (2.0); a release made before 2.0 has no .gitattributes of its own, so the line is written here
if [ -f "$BASE_SRC/.gitattributes" ]; then cp "$BASE_SRC/.gitattributes" "$target/"; else echo '* text=auto eol=lf' > "$target/.gitattributes"; fi
render "$BASE_SRC/templates/CLAUDE.app.md" "$target/CLAUDE.md"
render "$BASE_SRC/templates/app/AGENTS.md" "$target/AGENTS.md"
render "$BASE_SRC/templates/app/README.md" "$target/README.md"
mkdir -p "$target/docs"
render "$BASE_SRC/templates/app/DEVELOPMENT.md" "$target/docs/DEVELOPMENT.md"
[ ! -f "$BASE_SRC/templates/app/LESSONS.md" ] || render "$BASE_SRC/templates/app/LESSONS.md" "$target/docs/LESSONS.md"
render "$BASE_SRC/templates/app/CHANGELOG.md" "$target/CHANGELOG.md"
# rows and pages for the walkthrough of the example feature (TEST-04); the app replaces them together with the feature
mkdir -p "$target/scripts"
for f in walkthrough-seed.sql walkthrough-pages.txt; do [ ! -f "$start/$f" ] || { render "$start/$f" "$target/scripts/$f"; sed -i "s/$START_APP_ID/$name/g" "$target/scripts/$f"; }; done   # the seed names the app id too (its notifications, decision 399)
render "$BASE_SRC/templates/app/Directory.Build.props" "$target/Directory.Build.props"
# the solution: the app, its tests and every module the copy of the base has (except the optional Base.Ocr)
render "$BASE_SRC/templates/app/app.slnx" "$target/$ns.slnx"
# Base.Ocr (OCR-01) is optional: an app that reads text from pictures adds its project and the reference itself, so no other app restores, builds or ships its packages
for m in "$target"/base/src/*/; do [ "$(basename "$m")" = Base.Ocr ] || printf '    <Project Path="base/src/%s/%s.csproj" />\n' "$(basename "$m")" "$(basename "$m")"; done > "$BASE_TMP/projects"
sed -i -e "/<!--BASE_PROJECTS-->/{r $BASE_TMP/projects" -e 'd}' "$target/$ns.slnx"
mkdir -p "$target/.github/workflows"
render "$BASE_SRC/templates/app/build.yml" "$target/.github/workflows/build.yml"
# the tests: the guard of the database tests (TEST-01) at the root of tests/, linked into the project; the page budgets (PERF-02, PERF-04) ask every page of the app
mkdir -p "$tests" "$target/dev"
[ ! -f "$BASE_SRC/templates/app/tests/TestDbGuard.cs" ] || render "$BASE_SRC/templates/app/tests/TestDbGuard.cs" "$target/tests/TestDbGuard.cs"
render "$BASE_SRC/templates/app/tests/App.Tests.csproj" "$tests/$ns.Tests.csproj"
for f in AppKit.cs PageBudgetTests.cs; do render "$BASE_SRC/templates/app/tests/$f" "$tests/$f"; done
if [ -f "$start/budget-seed.sql" ]; then render "$start/budget-seed.sql" "$tests/budget-seed.sql"; else render "$BASE_SRC/templates/app/tests/budget-seed.sql" "$tests/budget-seed.sql"; fi
cp "$BASE_SRC/templates/app/screenshots.sh" "$target/dev/screenshots.sh" && chmod +x "$target/dev/screenshots.sh"
[ ! -f "$BASE_SRC/templates/app/dependabot.yml" ] || cp "$BASE_SRC/templates/app/dependabot.yml" "$target/.github/dependabot.yml"

warn_text_clashes "$target"
echo "Made $title ($name) in $target from base $version."
echo "  cd $target && docker compose up -d --build"
echo "  docker compose logs app        (the setup code for the first account)"
echo "  open http://localhost:8080"
echo "  base/tools/check.sh            (the one check before every push: build, rules, tests with the page budgets, walkthrough)"
echo "Then write what the app is for in its definition (src/$ns/${ns}Host.cs): /api/about, the sign-in card and the manifest show it."
