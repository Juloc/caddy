#!/usr/bin/env bash
# Moves an app of 0.x to 1.0 (docs/DESIGN-1.0.md, section 7): the mechanical part, and a report of what is left for the hand.
#
#   scripts/migrate-1.0.sh <app folder> [--head] [--pre] [--force]
#
# What it does, in the app (a git repository on a clean tree; it works on the branch migrate-1.0, which it makes):
#   - renews base/ to 1.0 and rewrites the project references (Base.Ui, Base.Accounts, Base.Web), the solution, global.json and Directory.Packages.props
#   - makes the layer folders Data, Logic, Service, Pages, Components, Texts and Assets in the app's project and keeps Migrations (moved into the project's Migrations/ when it lay elsewhere)
#   - turns wwwroot/i18n/de.js and en.js into Texts/de.txt and en.txt (keys in lower case), writes Assets/app.css with the app's colour
#   - writes docs/migration-1.0.md: a service stub for every mapped endpoint, a page stub for every page of the router, every own colour, inline size and script trick that
#     needs a decision, the keys that changed, and the result of check-app.sh (what is red)
# What it never does: commit, push, touch the database, or write the app's code for it. The endpoint bodies, the pages, the styles and the tests are hand work (the report says in which order).
# The migrations are not changed: the database stays as it is, so the old version can be started again from the old branch.
#
# --head takes this working tree as the 1.0 base (an unreleased base, to try it); by default the newest stable release of major 1 (--pre: pre-releases count).
# --force replaces a copy of the base even when files in it were edited in the app.
set -euo pipefail
source "$(dirname "$0")/lib.sh"

app="${1:-}"; [ $# -eq 0 ] || shift
source_mode=release; pre=""; force=0
for a in "$@"; do
  case "$a" in --head) source_mode=head ;; --pre) pre=pre ;; --force) force=1 ;; *) fail "unknown argument: $a" ;; esac
done
[ -n "$app" ] && [ -d "$app" ] || fail "usage: migrate-1.0.sh <app folder> [--head] [--pre] [--force]"
app="$(cd "$app" && pwd)"

# ---- 1. everything that can refuse, before anything is changed ----
[ -f "$app/base/MANIFEST" ] || fail "$app has no base/MANIFEST: it was not made with new-app.sh"
[ "$(layout_of_app "$app")" -eq 0 ] || fail "$app is on the layout of 1.0 already (base/src/Base.Ui exists); sync-base.sh renews its copy"
git -C "$app" rev-parse --is-inside-work-tree >/dev/null 2>&1 || fail "$app is not a git repository: the migration works on a branch of the app"
[ -z "$(git -C "$app" status --porcelain)" ] || fail "the working tree of $app is not clean: commit or stash first (the migration changes many files and never commits)"
if [ "$force" -eq 0 ] && ! (cd "$app/base" && tr -d '\r' < MANIFEST | sha256sum --quiet -c >/dev/null 2>&1); then
  fail "files in $app/base were changed in the app (see scripts/check-app.sh); --force replaces them anyway"
fi
use_source "$source_mode" 1 "$pre"
[ "$(layout_of_source)" -eq 1 ] || fail "$BASE_FROM is a base of 0.x (no src/Base.Ui): there is no 1.0 to move to (--head takes this working tree)"

proj=""
for d in "$app"/src/*/; do
  c="$(ls "$d"*.csproj 2>/dev/null | head -1 || true)"
  if [ -n "$c" ] && grep -q 'Base\.Web' "$c"; then
    [ -z "$proj" ] || fail "more than one project in $app/src references Base.Web: $proj and ${d%/}"
    proj="${d%/}"
  fi
done
[ -n "$proj" ] || fail "no project in $app/src references Base.Web"
ns="$(basename "$proj")"; csproj="$proj/$ns.csproj"
[ -f "$csproj" ] || fail "the project file is not $csproj"
branch="$(git -C "$app" branch --show-current)"
case "$branch" in migrate-1.0*) ;; *) git -C "$app" switch -c migrate-1.0 >/dev/null 2>&1 || fail "cannot make the branch migrate-1.0 (does it exist already?)" ;; esac

old="$(tr -d '[:space:]' < "$app/base/VERSION")"
rel() { echo "${1#"$app/"}"; }
report="$BASE_TMP/report"; : > "$report"
say() { printf '%s\n' "$*" >> "$report"; }
did() { echo "  $*"; say "- $*"; }

echo "Moving $(rel "$proj") from base $old to $BASE_FROM, on branch $(git -C "$app" branch --show-current)"

# ---- 2. the copy of the base, the files that follow it ----
copy_base "$app"
new="$(tr -d '[:space:]' < "$app/base/VERSION")"
[ ! -f "$app/CLAUDE.md" ] || sed -i "s/\(base version: \*\*\)[0-9][0-9A-Za-z.+-]*\(\*\*\)/\1$new\2/" "$app/CLAUDE.md"
did "base/ renewed: $old -> $new ($BASE_FROM)"
if [ -f "$BASE_SRC/global.json" ] && ! cmp -s "$BASE_SRC/global.json" "$app/global.json"; then cp "$BASE_SRC/global.json" "$app/global.json"; did "global.json taken from the base (the SDK stands there)"; fi
# the base's global.json runs tests on Microsoft.Testing.Platform, which xunit 2 does not support: an app still on xunit 2 keeps the old runner until it moves to xunit.v3
if grep -rqsE 'Include="xunit"' "$app/Directory.Packages.props" "$app"/tests/*/*.csproj && grep -q '"runner"' "$app/global.json"; then
  sed -i '/"runner"/d' "$app/global.json"; sed -i -E ':a;N;$!ba;s/,([[:space:]]*\n[[:space:]]*})/\1/g' "$app/global.json"
  did "global.json: the test runner line is left out, because the tests use xunit 2 (move them to xunit.v3, then take the line from the base again)"
fi
# Directory.Packages.props is merged: the base's versions win for the base's packages, a package that only the app names stays (with the comment right above it)
merge_packages() {   # merge_packages <base file> <app file>: writes the merge to stdout, the names of the kept packages to $BASE_TMP/kept-packages
  local b="$1" a="$2"
  : > "$BASE_TMP/kept-packages"
  if [ ! -f "$a" ]; then cat "$b"; return; fi
  awk -v keptfile="$BASE_TMP/kept-packages" -v basefile="$b" '
    function pname(l) { if (match(l, /PackageVersion[[:space:]]+Include="[^"]+"/) == 0) return ""; l = substr(l, RSTART, RLENGTH); sub(/^.*Include="/, "", l); sub(/"$/, "", l); return l }
    BEGIN { while ((getline l < basefile) > 0) { if ((n = pname(l)) != "") have[n] = 1 } }
    { prev2 = prev; prev = cur; cur = $0
      n = pname($0)
      if (n != "" && !(n in have)) {
        if (prev ~ /^[[:space:]]*<!--.*-->[[:space:]]*$/) extra = extra prev "\n"
        extra = extra $0 "\n"; print n >> keptfile
      } }
    END { printf "%s", extra > "/dev/stderr" }' "$a" 2> "$BASE_TMP/extra-lines"
  if [ -s "$BASE_TMP/extra-lines" ]; then
    awk -v extrafile="$BASE_TMP/extra-lines" '
      { lines[NR] = $0 }
      END { last = 0; for (i = 1; i <= NR; i++) if (lines[i] ~ /<\/ItemGroup>/) last = i
        for (i = 1; i <= NR; i++) { if (i == last) { while ((getline l < extrafile) > 0) print l } print lines[i] } }' "$b"
  else cat "$b"; fi
}
# a base with build/Packages.props (2.0.1) holds the versions there and its root file only imports it; the migrated app keeps a root file of its own, so it gets the items and, with them,
# the two switches of central package management that build/App.props carries (taken from there, not written again here)
packages_src="$BASE_SRC/Directory.Packages.props"
if [ -f "$BASE_SRC/build/Packages.props" ]; then
  packages_src="$BASE_TMP/base-packages.props"
  { echo "<Project>"; echo "  <PropertyGroup>"; grep -E 'ManagePackageVersionsCentrally|CentralPackageTransitivePinningEnabled' "$BASE_SRC/build/App.props"; echo "  </PropertyGroup>"; sed '1d' "$BASE_SRC/build/Packages.props"; } > "$packages_src"
fi
if [ -f "$packages_src" ]; then
  merge_packages "$packages_src" "$app/Directory.Packages.props" > "$BASE_TMP/packages.merged"
  if ! cmp -s "$BASE_TMP/packages.merged" "$app/Directory.Packages.props"; then
    cp "$BASE_TMP/packages.merged" "$app/Directory.Packages.props"
    did "Directory.Packages.props merged: the base's versions for the base's packages$([ -s "$BASE_TMP/kept-packages" ] && echo "; the app's own stay: $(paste -sd, "$BASE_TMP/kept-packages" | sed 's/,/, /g')")"
  fi
fi
if [ ! -d "$app/base/ui" ] && [ -f "$app/Dockerfile" ] && grep -q '^COPY .*/ui ' "$app/Dockerfile"; then
  sed -i '/^COPY .*\/ui /d' "$app/Dockerfile"; did "Dockerfile: the line that copies base/ui is gone (the 1.0 modules carry their own look)"
fi

# project references: Base.Web alone becomes Base.Ui, Base.Accounts and Base.Web (the way the start app has it)
rewrite_refs() {
  # the separator of the reference is kept: a backslash (as dotnet writes it) or a forward slash
  grep -q 'Base\.Ui\.csproj' "$1" || sed -i -E 's#^([[:space:]]*)<ProjectReference Include="(.*)Base\.Web([\\/])Base\.Web\.csproj" />#\1<ProjectReference Include="\2Base.Ui\3Base.Ui.csproj" />\n\1<ProjectReference Include="\2Base.Accounts\3Base.Accounts.csproj" />\n\1<ProjectReference Include="\2Base.Web\3Base.Web.csproj" />#' "$1"
}
rewrite_refs "$csproj"
while IFS= read -r -d '' t; do grep -qE 'Base\.Web[\\/]Base\.Web\.csproj' "$t" && { rewrite_refs "$t"; did "$(rel "$t"): project references rewritten"; }; done < <(find "$app/tests" -name '*.csproj' -not -path '*/obj/*' -print0 2>/dev/null)
grep -q 'Base\.Ui\.csproj' "$csproj" || fail "the project references of $(rel "$csproj") could not be rewritten: it has no line that references base\\src\\Base.Web\\Base.Web.csproj"
did "$(rel "$csproj"): references Base.Ui, Base.Accounts and Base.Web"

# the solution lists every module of the copy
for sln in "$app"/*.slnx; do
  [ -f "$sln" ] || continue
  sed -i '/Path="base\/src\//d' "$sln"
  for m in "$app"/base/src/*/; do [ "$(basename "$m")" = Base.Ocr ] && continue; printf '    <Project Path="base/src/%s/%s.csproj" />\n' "$(basename "$m")" "$(basename "$m")"; done > "$BASE_TMP/projects"
  sed -i -e "/<Folder Name=\"\\/base\\/\">/r $BASE_TMP/projects" "$sln"
  did "$(rel "$sln"): the modules of base/ listed again"
done
ls "$app"/*.sln >/dev/null 2>&1 && say "- note: $(basename "$(ls "$app"/*.sln | head -1)") is a classic solution file: add Base.Service and Base.Ui to it by hand"

# ---- 3. the folders ----
for d in Data Logic Service Pages Components; do
  mkdir -p "$proj/$d"
  [ -n "$(ls -A "$proj/$d")" ] || touch "$proj/$d/.gitkeep"
done
mkdir -p "$proj/Texts" "$proj/Assets"
did "folders in $(rel "$proj"): Data, Logic, Service, Pages, Components, Texts, Assets (the layers; put a topic folder inside a layer that holds more than a few files: Service/Items/, Pages/Items/; Integrations/ and Workers/ only when the app has such code, decision 330 D)"
if [ -d "$proj/Migrations" ]; then
  did "Migrations/ stays where it is (the set name and the numbers are not touched: the database stays as it is, DATA-02, DATA-04)"
else
  other="$(find "$proj" -type d -name Migrations -not -path '*/bin/*' -not -path '*/obj/*' | head -1 || true)"
  if [ -n "$other" ]; then git -C "$app" mv "$other" "$proj/Migrations"; did "$(rel "$other") moved to $(rel "$proj")/Migrations; change its Include in $(basename "$csproj") to Migrations\\*.sql (keep the LogicalName: the set name does not change)"
  else say "- note: the project has no Migrations folder"; fi
fi
# the project embeds what 1.0 reads: the texts, the app's stylesheet, the files beside a page (found by the name of the class and linked when the page is shown)
if ! grep -q 'texts/%(Filename)' "$csproj"; then
  sed -i 's#^</Project>#  <ItemGroup>\n    <EmbeddedResource Include="Texts\\*.txt" LogicalName="texts/%(Filename)%(Extension)" WithCulture="false" />\n    <!-- the app'"'"'s own stylesheet: the base links it after its own files when it exists (COLOR-01) -->\n    <EmbeddedResource Include="Assets\\app.css" LogicalName="assets/app.css" />\n    <!-- the files beside a page of the app (Pages/Items/ItemsPage.css, ItemsPage.js): linked exactly when that page is shown -->\n    <EmbeddedResource Include="Pages\\**\\*.css;Pages\\**\\*.js" LogicalName="assets/p/%(Filename)%(Extension)" />\n  </ItemGroup>\n</Project>#' "$csproj"
  did "$(rel "$csproj"): embeds Texts, Assets/app.css and the files beside the pages"
fi

# ---- 4. the colour of the app, the texts ----
oldcss="$proj/wwwroot/app.css"
{
  echo "/* The app's own styles. The look comes from the base; here stands only what is special to this app."
  echo " * The colour of the app is ONE variable (COLOR-01): --accent-hue (an angle on the colour wheel, 0 to 360) or --accent-color (any colour, e.g. #00e5ff). */"
  accent="$(grep -hoE -e '--accent-(hue|color): *[^;]+;' "$oldcss" 2>/dev/null | head -1 || true)"
  if [ -n "$accent" ]; then echo ":root { $accent }"; else echo "/* no accent found in wwwroot/app.css: the base's colour stays until one is set here */"; fi
} > "$proj/Assets/app.css"
did "Assets/app.css: the app's colour ($( [ -n "$accent" ] && echo "$accent" || echo "none found" )); the other rules of wwwroot/app.css are hand work (page styles)"

# key: camelCase becomes snake_case (a key of a Texts file is lower case: a-z 0-9 . _ -)
snake() { sed -E 's/([a-z0-9])([A-Z])/\1_\2/g' <<< "$1" | tr 'A-Z' 'a-z'; }
: > "$BASE_TMP/renamed"; : > "$BASE_TMP/unconverted"
convert_texts() {
  local in="$1" out="$2" lang="$3" line key value n=0
  { echo "# The texts of the app in $lang. Converted from wwwroot/i18n/$lang.js by migrate-1.0.sh (keys are lower case now; camelCase became snake_case)."
    while IFS= read -r line || [ -n "$line" ]; do
      n=$((n + 1))
      if [[ "$line" =~ ^[[:space:]]*\'([A-Za-z0-9_.-]+)\'[[:space:]]*:[[:space:]]*\'(([^\'\\]|\\.)*)\'[[:space:]]*,?[[:space:]]*(//.*)?$ ]] ||
         [[ "$line" =~ ^[[:space:]]*\"([A-Za-z0-9_.-]+)\"[[:space:]]*:[[:space:]]*\"(([^\"\\]|\\.)*)\"[[:space:]]*,?[[:space:]]*(//.*)?$ ]] ||
         [[ "$line" =~ ^[[:space:]]*\'([A-Za-z0-9_.-]+)\'[[:space:]]*:[[:space:]]*\"(([^\"\\]|\\.)*)\"[[:space:]]*,?[[:space:]]*(//.*)?$ ]]; then
        key="${BASH_REMATCH[1]}"; value="${BASH_REMATCH[2]}"
        value="${value//\\\'/\'}"; value="${value//\\\"/\"}"; value="${value//\\\\/\\}"
        [ "$(snake "$key")" = "$key" ] || echo "$key -> $(snake "$key")" >> "$BASE_TMP/renamed"
        [[ "$value" != *\\* ]] || echo "$lang.js:$n: a backslash is left in the value of '$key': $value" >> "$BASE_TMP/unconverted"
        printf '%s = %s\n' "$(snake "$key")" "$value"
      elif [[ "$line" =~ ^[[:space:]]*//[[:space:]]?(.*)$ ]]; then printf '# %s\n' "${BASH_REMATCH[1]}"
      elif [[ "$line" =~ ^[[:space:]]*/\*+[[:space:]]*(.*[^[:space:]*/])?[[:space:]]*\*+/[[:space:]]*$ ]]; then :
      elif [[ "$line" =~ ^[[:space:]]*(export[[:space:]]+default[[:space:]]*\{|\}\;?|\*.*|/\*.*|)[[:space:]]*$ ]]; then :
      else echo "$lang.js:$n: $line" >> "$BASE_TMP/unconverted"; fi
    done < "$in"
  } > "$out"
}
texts_done=0
for lang in de en; do
  if [ -f "$proj/wwwroot/i18n/$lang.js" ]; then convert_texts "$proj/wwwroot/i18n/$lang.js" "$proj/Texts/$lang.txt" "$lang"; texts_done=$((texts_done + 1)); fi
done
if [ "$texts_done" -eq 2 ]; then did "Texts/de.txt and Texts/en.txt written ($(grep -c ' = ' "$proj/Texts/de.txt") and $(grep -c ' = ' "$proj/Texts/en.txt") texts)"
else
  for lang in de en; do [ -f "$proj/Texts/$lang.txt" ] || printf '# The texts of the app in %s.\n' "$lang" > "$proj/Texts/$lang.txt"; done
  say "- note: wwwroot/i18n/de.js or en.js was not found: empty Texts files were written"
fi

# a key of the app that the base has too stops the start of 1.0 (the base's texts have the names of its own parts: save, cancel, err.*, nav.* ...): the report names each with a new name
: > "$BASE_TMP/collisions"
for lang in de en; do
  [ -f "$proj/Texts/$lang.txt" ] || continue
  while IFS= read -r key; do
    f="$(grep -lE "^${key//./\\.}[[:space:]]*=" "$app"/base/src/*/Texts/$lang.txt 2>/dev/null | head -1 || true)"
    [ -z "$f" ] || printf '%s\t%s\n' "$key" "$(rel "$f")" >> "$BASE_TMP/collisions"
  done < <(grep -oE '^[A-Za-z0-9_.-]+[[:space:]]*=' "$proj/Texts/$lang.txt" | tr -d ' =')
done
sort -u "$BASE_TMP/collisions" -o "$BASE_TMP/collisions"
[ ! -s "$BASE_TMP/collisions" ] || say "- note: $(wc -l < "$BASE_TMP/collisions") text key(s) of the app are also keys of the base: see Texts below (the start stops on them until they are renamed)"

# ---- 5. the report ----
steps="$(cat "$report")"
: > "$report"
{
  echo "# Moving $ns to base 1.0"
  echo
  echo "Written by \`scripts/migrate-1.0.sh\` (base $old to $new). The database does not change: the migrations stand as they are, so the old version can be started again from the old branch. A work note: it goes away when the move is done."
  echo
  echo "## What the script did"
  echo
  echo "$steps"
  echo
  echo "## What is left, in this order"
  echo
  echo "1. **The definition and the four calls.** Replace \`Program.cs\` by the app's definition (id, name, description, icon, roles with their permissions, migrations, settings) and the four calls of the base: \`$BASE_CALL_ADD\`, \`$BASE_CALL_START\`, \`$BASE_CALL_USE\`, \`$BASE_CALL_MAP\`. The start app is the example: \`$START_APP_DIR/${START_APP_NAME}Host.cs\` in the base repository. Keep the migration set's name (see its \`MigrationSet.FromAssembly\` call today): the checksums of the applied scripts belong to it."
  echo "2. **Every endpoint becomes a service** (stubs below): the SQL moves as it is, into \`Logic/\` when it is a rule of more than one statement, else into the service; the input check becomes the service's \`Validate\`. Put each service, record and page in the topic folder of its subject (\`Service/Items/\`, \`Data/Items/\`, \`Pages/Items/\`) once a layer holds more than a few files; code that calls another system goes to \`Integrations/\`, a background or timed job to \`Workers/\` (the layout, decision 330 D; \`check-app.sh\` warns, from base 1.2 it fails). A JSON door stays only for a caller that is not a page."
  echo "3. **Every JavaScript page becomes a C# page** from the components (stubs below; look at \`/base/catalog\` of the running app). This is the real work. A page loads its data with one service call, then renders; it never writes SQL."
  echo "4. **\`wwwroot/app.css\` becomes page styles**: \`Pages/<Name>/<Name>Page.css\`, with the base's tokens and classes. Then remove \`wwwroot/app.js\`, the page scripts, \`index.html\` and \`i18n/\`."
  echo "5. **The texts**: look at the keys that changed (below), write the texts the new pages need into both files."
  echo "6. **The tests** are pointed at services and pages; add the rows of every list to \`tests/$ns.Tests/budget-seed.sql\` and keep \`PageBudgetTests\` (from \`new-app.sh\`: copy \`AppKit.cs\`, \`PageBudgetTests.cs\` and \`budget-seed.sql\` from a fresh app)."
  echo "7. **The walkthrough**: \`scripts/walkthrough-seed.sql\` and \`scripts/walkthrough-pages.txt\` for the new pages; \`dev/screenshots.sh\` \`PAGES\` with their addresses."
  echo "8. \`base/tools/check.sh\` until it says \`check: green\`; the CI workflow and the Dockerfile as \`new-app.sh\` writes them today (a database service for the tests)."
  echo
  echo "## Roles today"
  echo
  roles="$(grep -rhoE 'new AppRole\("[^"]+"' "$proj" --include=*.cs --exclude-dir=bin --exclude-dir=obj 2>/dev/null | sed -E 's/^new AppRole\("//; s/"$//' || true)"
  if [ -n "$roles" ]; then echo "Roles of the app (each gets its permissions in the new definition; \`admin\` holds all):"; echo; sed 's/^/- `/; s/$/`/' <<< "$roles"; else echo "No \`AppRole\` found in the app's code."; fi
  echo
  echo "## Endpoints to services"
  echo
  : > "$BASE_TMP/names"
  eps=0
  while IFS= read -r -d '' f; do
    awk -v file="$(rel "$f")" '
      function strarg(t,   m) {   # the first string literal of t when it is the first argument; a constant of the file; else unknown
        if (match(t, /^[[:space:]]*"[^"]*"/)) { m = substr(t, RSTART, RLENGTH); gsub(/^[[:space:]]*"|"$/, "", m); return m }
        if (match(t, /^[[:space:]]*[A-Za-z_][A-Za-z0-9_.]*[[:space:]]*[,)]/)) { m = substr(t, RSTART, RLENGTH); gsub(/^[[:space:]]+|[[:space:]]*[,)]$/, "", m); sub(/^.*\./, "", m); if (m in const) return const[m] }
        return "\001"
      }
      { line[NR] = $0
        if (match($0, /const[[:space:]]+string[[:space:]]+[A-Za-z_][A-Za-z0-9_]*[[:space:]]*=[[:space:]]*"[^"]*"/)) {
          c = substr($0, RSTART, RLENGTH); name = c; sub(/^const[[:space:]]+string[[:space:]]+/, "", name); sub(/[[:space:]]*=.*$/, "", name)
          val = c; sub(/^[^"]*"/, "", val); sub(/"$/, "", val); const[name] = val } }
      END {
        # groups: var g = <x>.MapGroup(arg) with what is chained to it (until the end of the statement); a group of a group adds its prefix
        for (i = 1; i <= NR; i++) {
          if (!match(line[i], /(var|[A-Za-z_]+)[[:space:]]+[A-Za-z_][A-Za-z0-9_]*[[:space:]]*=[[:space:]]*[A-Za-z_][A-Za-z0-9_]*\.MapGroup\(/)) continue
          decl = substr(line[i], RSTART, RLENGTH); gv = decl; sub(/[[:space:]]*=.*$/, "", gv); sub(/^.*[[:space:]]/, "", gv)
          parent = decl; sub(/\.MapGroup\($/, "", parent); sub(/^.*=[[:space:]]*/, "", parent)
          arg = substr(line[i], RSTART + RLENGTH); p = strarg(arg)
          pre = (p == "\001") ? "\001" : ((parent in gpre && gpre[parent] != "\001") ? gpre[parent] p : (parent in gpre ? "\001" : p))
          gpre[gv] = pre; grole[gv] = (parent in grole) ? grole[parent] : ""
          for (j = i; j <= NR && j < i + 15; j++) {
            if (match(line[j], /RequireRole\("[^"]+"\)/)) grole[gv] = substr(line[j], RSTART + 13, RLENGTH - 15)
            if (line[j] ~ /AllowAnonymous/) grole[gv] = "nobody (public)"
            if (line[j] ~ /RequireStepUp/) gstep[gv] = " (step-up)"
            if (j > i && line[j] ~ /;[[:space:]]*(\/\/.*)?$/) break
            if (j == i && line[j] ~ /;[[:space:]]*(\/\/.*)?$/) break
          }
        }
        for (g in gpre) for (k = 1; k <= NR; k++) {   # anything else done to a group: a filter or a policy the stub cannot read
          if (match(line[k], "(^|[^A-Za-z0-9_])" g "\\.(AddEndpointFilter|RequireAuthorization|WithMetadata|AddEndpointFilterFactory)")) gother[g] = "unknown (the group " g " has a filter or policy: " file ":" k ")"
        }
        for (i = 1; i <= NR; i++) {
          if (!match(line[i], /[A-Za-z_][A-Za-z0-9_]*\.Map(Get|Post|Put|Delete|Patch)\(/)) continue
          recv = substr(line[i], RSTART, RLENGTH); sub(/\..*$/, "", recv)
          verb = line[i]; sub(/^.*\.Map/, "", verb); sub(/\(.*$/, "", verb)
          rest = line[i]; sub(/^.*\.Map(Get|Post|Put|Delete|Patch)\(/, "", rest)
          route = strarg(rest)
          if (route == "\001") continue
          prefix = ""; role = "any signed-in person"; step = ""
          if (recv in gpre) {
            prefix = gpre[recv]
            if (prefix == "\001") prefix = "<unknown prefix of the group " recv ">"
            if (recv in gother) role = gother[recv]
            else if (grole[recv] != "") role = grole[recv]
            step = gstep[recv]
          }
          handler = rest; sub(/^[[:space:]]*"[^"]*"[[:space:]]*,[[:space:]]*/, "", handler)
          hname = ""; if (match(handler, /^[A-Za-z_][A-Za-z0-9_.]*[[:space:]]*[,)]/)) { hname = substr(handler, RSTART, RLENGTH); gsub(/[[:space:]]*[,)]$/, "", hname); sub(/^.*\./, "", hname) }
          for (j = i; j <= NR && j < i + 60; j++) {
            if (j > i && match(line[j], /\.Map(Get|Post|Put|Delete|Patch)\(/)) break
            if (match(line[j], /RequireRole\("[^"]+"\)/)) { role = substr(line[j], RSTART + 13, RLENGTH - 15) }
            if (line[j] ~ /RequireStepUp/) step = " (step-up)"
            if (line[j] ~ /AllowAnonymous/) role = "nobody (public)"
          }
          print toupper(verb) "\t" prefix route "\t" role step "\t" file ":" i "\t" hname
        }
      }' "$f"
  done < <(find "$proj" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -print0) | sort -t$'\t' -k4,4V > "$BASE_TMP/endpoints"
  if [ ! -s "$BASE_TMP/endpoints" ]; then echo "No mapped endpoint found (\`MapGet\`, \`MapPost\`, \`MapPut\`, \`MapDelete\`) in the project."; echo; fi
  while IFS=$'\t' read -r verb route role at hname; do
    op=Write; [ "$verb" != GET ] || op=Read
    case "$verb" in GET) vn=Read ;; POST) vn=Write ;; PUT) vn=Update ;; DELETE) vn=Delete ;; *) vn=Write ;; esac
    segs=""; last=""; prev=""
    IFS='/' read -ra parts <<< "$route"
    for p in "${parts[@]}"; do
      [ -n "$p" ] || continue; last="$p"
      case "$p" in api|v1|\{*) continue ;; esac
      prev="$p"
    done
    for p in "${parts[@]}"; do
      [ -n "$p" ] || continue
      case "$p" in api|v1|\{*|\<*) continue ;; esac
      w0="$p"
      # the last word of the path before a route value is the one thing: routes/{id} is one Route (the stub is named for one, not for a list)
      if [[ "$last" == \{* && "$p" == "$prev" ]]; then case "$w0" in *ies) w0="${w0%ies}y" ;; *ss|*us) ;; *s) w0="${w0%s}" ;; esac; fi
      p="${w0//[^A-Za-z0-9]/ }"; for w in $p; do segs+="$(tr '[:lower:]' '[:upper:]' <<< "${w:0:1}")${w:1}"; done
    done
    cls="$vn$segs"
    # a handler that has a name (a method group, MapGet("/x", ListRoutes)) is the better name
    if [ -n "$hname" ] && [[ "$hname" =~ ^[A-Za-z][A-Za-z0-9_]*$ ]]; then cls="$(tr '[:lower:]' '[:upper:]' <<< "${hname:0:1}")${hname:1}"; fi
    n=1; base_cls="$cls"
    while grep -qxF "$cls" "$BASE_TMP/names"; do n=$((n + 1)); cls="$base_cls$n"; done
    echo "$cls" >> "$BASE_TMP/names"
    eps=$((eps + 1))
    echo "\`\`\`csharp"
    echo "// $verb $route   (role today: $role)   $at"
    echo "// a JSON door for a caller that is not a page: only when one exists (design 2); a page calls the service directly"
    echo "public sealed class $cls : Service<TODO, TODO>"
    echo "{"
    echo "    public override ServiceInfo Info => new(Op.$op, \"TODO.permission\");     // the permission the role above maps to"
    echo "    protected override async ValueTask<Result<TODO>> Run(Call<TODO> c) { /* the endpoint's body: the SQL moves as it is */ }"
    echo "}"
    echo "\`\`\`"
    echo
  done < "$BASE_TMP/endpoints"
  echo "## Pages to page classes"
  echo
  : > "$BASE_TMP/pagenames"
  # a file with a call router( is read: every line that is a path key of an object, '/path': <function or name> (the table of the page, however it is wrapped; a hash router too)
  find "$proj/wwwroot" -name '*.js' -not -path '*/i18n/*' -print0 2>/dev/null | sort -z | xargs -0 -r -n1 awk -v root="$app/" '
    { line[FNR] = $0; if ($0 ~ /(^|[^A-Za-z0-9_])router\(/) has = 1 }
    END {
      if (!has) exit
      f = FILENAME; if (index(f, root) == 1) f = substr(f, length(root) + 1)
      for (i = 1; i <= FNR; i++) if (match(line[i], /^[[:space:]]*[\x27"`]\/[^\x27"`]*[\x27"`][[:space:]]*:[[:space:]]*(\(|async|[A-Za-z_])/)) {
        r = line[i]; sub(/^[[:space:]]*[\x27"`]/, "", r); sub(/[\x27"`][[:space:]]*:.*$/, "", r); print r "\t" f ":" i
      }
    }' > "$BASE_TMP/pages" || true
  if [ ! -s "$BASE_TMP/pages" ]; then
    echo "No \`router({ '/path': page })\` table found in the scripts of wwwroot. Pages of the app by file:"
    echo
    find "$proj/wwwroot" -name '*.js' -not -path '*/i18n/*' | sort | while read -r f; do echo "- \`$(rel "$f")\`: one page class for each page this file builds"; done
    echo
  fi
  while IFS=$'\t' read -r route at; do
    new_route="$(sed -E 's#:([A-Za-z0-9_]+)#{\1}#g' <<< "$route")"
    cls=""; IFS='/' read -ra parts <<< "$route"
    for p in "${parts[@]}"; do p="${p//[^A-Za-z0-9]/ }"; for w in $p; do cls+="$(tr '[:lower:]' '[:upper:]' <<< "${w:0:1}")${w:1}"; done; done
    [ -n "$cls" ] || cls=Home
    cls="${cls}Page"; n=1; base_cls="$cls"
    while grep -qxF "$cls" "$BASE_TMP/pagenames"; do n=$((n + 1)); cls="${base_cls%Page}$n"Page; done
    echo "$cls" >> "$BASE_TMP/pagenames"
    echo "\`\`\`csharp"
    echo "// 0.x: '$route'   $at"
    echo "[Page(\"$new_route\", \"TODO.permission\")]"
    echo "public sealed class $cls : Page"
    echo "{"
    echo "    public override async ValueTask Load(PageContext c) { /* ONE service call; put the result into fields (a page never writes SQL) */ }"
    echo "    public override void Define(PageBody page) { /* page.Title(\"TODO.title\"); compose the page from components; nothing is awaited here */ }"
    echo "}"
    echo "\`\`\`"
    echo
  done < "$BASE_TMP/pages"
  echo "The base has pages of its own for the door, the account, devices, people, settings and connections: the cards of the 0.x settings page (\`appearanceCard\`, \`securityCard\`, \`devicesCard\`, \`peopleCard\`, \`hubCard\`) are not rewritten."
  echo
  echo "## Texts"
  echo
  if [ -s "$BASE_TMP/renamed" ]; then
    echo "Keys that changed (a key of a Texts file is lower case; search the new pages and the old scripts for the old names):"
    echo
    sort -u "$BASE_TMP/renamed" | sed 's/^/- `/; s/ -> /` -> `/; s/$/`/'
  else echo "No key had to change."; fi
  if [ -s "$BASE_TMP/collisions" ]; then
    echo
    echo "**Keys the base has too** (the start stops with the key and both files named; rename the key in both Texts files and in every use, or write \`#! override\` on the line above the key in both files to replace the base's text on purpose). Proposed new name in the second column:"
    echo
    while IFS=$'\t' read -r key at; do echo "- \`$key\` -> \`app.$key\`   (the base's: \`$at\`)"; done < "$BASE_TMP/collisions"
  fi
  if [ -s "$BASE_TMP/unconverted" ]; then
    echo
    echo "Lines that could not be converted (write them into both files by hand):"
    echo
    sed 's/^/- `/; s/$/`/' "$BASE_TMP/unconverted" | cut -c1-200
  fi
  echo
  echo "## Own colours, inline sizes and script tricks"
  echo
  echo "A page of 1.0 takes its colours from the tokens, its sizes from classes, and has no inline style (SEC-02). Each hit needs a decision: a token, a class, or gone."
  echo
  scan() {   # scan <title> <pattern> <files...>
    local title="$1" pat="$2"; shift 2
    local hits; hits="$(grep -nE "$pat" "$@" 2>/dev/null | grep -vE -e '--accent-(hue|color)' | sed -E "s#^$app/##" | cut -c1-170 || true)"
    echo "### $title"
    echo
    if [ -z "$hits" ]; then echo "None."; else echo "$(wc -l <<< "$hits") hit(s)$([ "$(wc -l <<< "$hits")" -le 40 ] || echo ", the first 40"):"; echo; head -40 <<< "$hits" | sed 's/^/- `/; s/$/`/'; fi
    echo
  }
  mapfile -t web < <(find "$proj/wwwroot" \( -name '*.css' -o -name '*.js' -o -name '*.html' \) -not -path '*/i18n/*' 2>/dev/null | sort)
  mapfile -t scripts_html < <(find "$proj/wwwroot" \( -name '*.js' -o -name '*.html' \) -not -path '*/i18n/*' 2>/dev/null | sort)
  if [ "${#web[@]}" -gt 0 ]; then
    scan "Own colours (hex, rgb, hsl)" '#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(' "${web[@]}"
    [ "${#scripts_html[@]}" -eq 0 ] || scan "Inline sizes and styles (in scripts and pages; the sizes in app.css become page styles, step 4)" 'style=|\.style\.|setProperty\(|\.cssText|[^-a-zA-Z][0-9]+(px|rem|vh|vw)\b' "${scripts_html[@]}"
    [ "${#scripts_html[@]}" -eq 0 ] || scan "Script tricks (markup from text, timers, storage, eval)" 'innerHTML|insertAdjacentHTML|document\.write|eval\(|setTimeout|setInterval|requestAnimationFrame|localStorage|sessionStorage|addEventListener\(.(resize|scroll)' "${scripts_html[@]}"
  else echo "The project has no wwwroot files."; echo; fi
  echo "## Tests"
  echo
  tests_hits="$(grep -rnE '"/api/[^"]*"' "$app/tests" --include=*.cs 2>/dev/null | sed -E "s#^$app/##" | cut -c1-150 | head -30 || true)"
  if [ -n "$tests_hits" ]; then echo "Tests that ask a 0.x address (they ask the new services and pages instead):"; echo; sed 's/^/- `/; s/$/`/' <<< "$tests_hits"; else echo "No test asks a \`/api/\` address."; fi
  echo
} > "$BASE_TMP/body"

# ---- 6. what is red ----
mkdir -p "$app/docs"
checkflags=(); [ "$source_mode" = head ] && checkflags+=(--head); [ -z "$pre" ] || checkflags+=(--pre)
checks="$("$(dirname "$0")/check-app.sh" "$app" "${checkflags[@]}" 2>&1 || true)"
{
  cat "$BASE_TMP/body"
  echo "## What check-app.sh says now"
  echo
  echo "Findings are what is left of the old layout; the file rules of 1.0 apply (the new rules are hints until the owner decides them)."
  echo
  echo '```'
  sed -n '/^Rules/,$p' <<< "$checks"
  echo '```'
} > "$BASE_TMP/migration-1.0.md"
# SEC-06: the report holds paths relative to the app, never a folder of the machine (the app's own folder, the base's, a home folder)
sed -e "s#$app/#./#g" -e "s#$app#.#g" -e "s#$BASE_ROOT/#<base repository>/#g" -e "s#$BASE_ROOT#<base repository>#g" -e "s#$HOME/#~/#g" -e "s#$HOME#~#g" "$BASE_TMP/migration-1.0.md" > "$app/docs/migration-1.0.md"

echo
echo "Report: docs/migration-1.0.md ($eps endpoint(s) with a service stub, $(grep -c . "$BASE_TMP/pages" || true) router page(s) with a page stub)"
echo "check-app.sh says:"
sed -n '/^Rules/,$p' <<< "$checks" | sed 's/^/  /'
echo "Nothing is committed. Look at 'git status' on the branch $(git -C "$app" branch --show-current), then do the hand work in the order of the report."
