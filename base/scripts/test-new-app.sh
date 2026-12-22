#!/usr/bin/env bash
# Proves that a fresh app made by new-app.sh is what the base promises (1.0 step 8): it has its files with its own names, it builds, check-app.sh finds nothing,
# a sync of its copy changes nothing, and its page budget test passes against a throwaway PostgreSQL (when Docker or BASE_TEST_DB is there; else that part is
# skipped and said). The app is made from this working tree (--head) in a temporary folder and removed again, with its container.
#
#   scripts/test-new-app.sh
#
# Heavy (a build, a database): on a shared machine run it through devq. Last line: "new app: green" or "new app: red (what failed)"; the exit code says the same.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; pg=""
cleanup() { [ -z "$pg" ] || docker rm -f -v "$pg" >/dev/null 2>&1; rm -rf "$tmp"; }
trap cleanup EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
N="$src/scripts/new-app.sh"

echo "what new-app.sh refuses"
check "a name with a capital or an underscore (C-18)" bash -c '! "$1" My_App "$2/a" --head >/dev/null 2>&1 && ! "$1" MyApp "$2/b" --head >/dev/null 2>&1' _ "$N" "$tmp"
check "a target folder that is not kebab-case (C-18)" bash -c '! "$1" my-app "$2/My_Folder" --head >/dev/null 2>&1' _ "$N" "$tmp"
mkdir -p "$tmp/full" && echo x > "$tmp/full/file"
check "a target folder that is not empty" bash -c '! "$1" my-app "$2/full" --head >/dev/null 2>&1' _ "$N" "$tmp"
check "a title with a quote" bash -c '! "$1" my-app "$2/c" --title "My \"App\"" --head >/dev/null 2>&1' _ "$N" "$tmp"

echo "a fresh app"
app="$tmp/test-app"
check "is made (name test-app, title Test App, hue 152)" "$N" test-app "$app" --accent 152 --title "Test App" --head
ns=TestApp
files="Dockerfile docker-compose.yml TestApp.slnx CLAUDE.md README.md CHANGELOG.md global.json Directory.Build.props Directory.Packages.props .github/workflows/build.yml .github/dependabot.yml
  docs/DEVELOPMENT.md scripts/walkthrough-seed.sql scripts/walkthrough-pages.txt dev/screenshots.sh base/MANIFEST base/build/App.props base/build/Packages.props base/GUIDE.md base/GUIDE-CONTENTS.md base/RULES-INDEX.md base/tools/check.sh
  src/$ns/$ns.csproj src/$ns/${ns}Host.cs src/$ns/Texts/de.txt src/$ns/Texts/en.txt src/$ns/Assets/app.css
  tests/TestDbGuard.cs tests/$ns.Tests/$ns.Tests.csproj tests/$ns.Tests/AppKit.cs tests/$ns.Tests/PageBudgetTests.cs tests/$ns.Tests/budget-seed.sql"
has_files() { local f; for f in $files; do [ -e "$app/$f" ] || { echo "missing: $f"; return 1; }; done; }
check "has every file an app needs" has_files
check "has the modules of 1.0 in base/ (Service and Ui)" test -d "$app/base/src/Base.Service" -a -d "$app/base/src/Base.Ui"
names_left() { ( source "$src/scripts/lib.sh"; cd "$app" && grep -rIl -e "$START_APP_NAME" -e "$START_APP_ID" src tests scripts dev Dockerfile docker-compose.yml ./*.slnx --exclude-dir=bin --exclude-dir=obj ); }
check "carries no name of the start app in its code, tests, scripts and Docker files (the names are replaced everywhere)" test -z "$(names_left)"
check "has no template placeholder left ({{NAME}}, {{NS}}, ...)" bash -c '! grep -rIlE "\{\{[A-Z_]+\}\}" --exclude-dir=base --exclude-dir=bin --exclude-dir=obj "$1"' _ "$app"
check "the root files import the base's build files, nothing is held twice (2.0.1)" bash -c 'grep -q "base/build/App.props" "$1/Directory.Build.props" && grep -q "base/build/Packages.props" "$1/Directory.Packages.props" && ! grep -q "<TargetFramework>" "$1/Directory.Build.props" && ! grep -q "Include=\"Npgsql\"" "$1/Directory.Packages.props" && grep -q "  build/App.props$" "$1/base/MANIFEST"' _ "$app"
check "the Compose project is named like the app" grep -q '^name: test-app$' "$app/docker-compose.yml"
check "the colour of the app is the one asked for" grep -q -e '--accent-hue: 152;' "$app/src/$ns/Assets/app.css"
check "the Dockerfile copies base/ui exactly when base/ui exists" bash -c 'if [ -d "$1/base/ui" ]; then grep -q "^COPY .*/ui " "$1/Dockerfile"; else ! grep -q "^COPY .*/ui " "$1/Dockerfile"; fi' _ "$app"
check "the solution lists the app, its tests and every module" bash -c 'for p in "src/TestApp/TestApp.csproj" "tests/TestApp.Tests/TestApp.Tests.csproj" "base/src/Base.Service/Base.Service.csproj" "base/src/Base.Ui/Base.Ui.csproj" "base/src/Base.Web/Base.Web.csproj"; do grep -q "$p" "$1/TestApp.slnx" || exit 1; done' _ "$app"

check "the optional OCR module is in base/ but not in the solution (OCR-01): an app that does not read text builds none of it" bash -c '[ ! -d "$1/base/src/Base.Ocr" ] || ! grep -q "Base.Ocr" "$1/TestApp.slnx"' _ "$app"

echo "it builds and is clean"
check "builds (app, tests, modules)" nice -n 10 dotnet build "$app/TestApp.slnx" -clp:ErrorsOnly
check "check-app.sh finds nothing" "$src/scripts/check-app.sh" "$app" --head
check "a sync of the copy changes nothing" bash -c '"$1/scripts/sync-base.sh" "$2" --head >/dev/null && "$1/scripts/check-app.sh" "$2" --head >/dev/null' _ "$src" "$app"

echo "its page budget test"
db="${BASE_TEST_DB:-}"
if [ -z "$db" ] && command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; then
  pg="new-app-test-pg-$$"
  . "$src/tools/probe-db.sh"; probe_sweep; probe="$(probe_args postgres:18 test)"
  # shellcheck disable=SC2086 # the probe arguments are words on purpose
  docker run -d --rm --name "$pg" $probe -e POSTGRES_DB=base -e POSTGRES_USER=base -e POSTGRES_PASSWORD=test-throwaway -p 127.0.0.1::5432 postgres:18 >/dev/null
  port="$(docker port "$pg" 5432/tcp | head -n1 | sed 's/.*://')"
  for _ in $(seq 1 120); do docker exec "$pg" pg_isready -U base -d base >/dev/null 2>&1 && break; sleep 0.5; done
  db="Host=127.0.0.1;Port=$port;Database=base;Username=base;Password=test-throwaway"
fi
if [ -n "$db" ]; then
  check "passes with 10 000 rows behind the list" env BASE_TEST_DB="$db" nice -n 10 dotnet test --project "$app/tests/$ns.Tests/$ns.Tests.csproj"
else echo "  skip the tests of the app: no BASE_TEST_DB and no Docker"; fi

if [ "${#failed[@]}" -eq 0 ]; then echo "new app: green"; exit 0; fi
echo "new app: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
