#!/usr/bin/env bash
# Proves what scripts/migrate-1.0.sh promises, on a small app of 0.x made up here (a git repository in a temporary folder; nothing of a real app is used or touched):
# it refuses a dirty tree and a folder that is no repository, it works on a branch of its own and never commits, it renews base/ to 1.0 and rewrites the references,
# it turns the i18n scripts into Texts files, keeps the migrations as they are, and writes the report (a stub per endpoint and per page, the own colours, what is red).
# sync-base.sh must refuse the same app and point at the script.
#
#   scripts/test-migrate.sh
#
# The 1.0 base is this working tree (--head). No build, no Docker: a few seconds. Last line: "migration: green" or "migration: red (what failed)".
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
has() { grep -qF -- "$1" "$2"; }
M="$src/scripts/migrate-1.0.sh"
app="$tmp/old-app"; mkdir -p "$app"
g() { git -C "$app" -c user.name=test -c user.email=test@example.com -c commit.gpgsign=false "$@"; }

# ---- the app of 0.x: a copy of a base of 0.x (marker files and a manifest), a project with endpoints, a router, i18n scripts and migrations ----
for m in Core Data Accounts Web; do mkdir -p "$app/base/src/Base.$m"; echo "// $m" > "$app/base/src/Base.$m/Marker.cs"; done
mkdir -p "$app/base/ui" "$app/src/OldApp/Migrations" "$app/src/OldApp/Items" "$app/src/OldApp/wwwroot/i18n" "$app/tests/OldApp.Tests"
echo "/* ui */" > "$app/base/ui/base.css"; echo 0.4.12 > "$app/base/VERSION"; echo "# rules" > "$app/base/RULES.md"; echo "# readme" > "$app/base/README.md"
(source "$src/scripts/lib.sh"; write_manifest "$app/base")
echo "base version: **0.4.12**" > "$app/CLAUDE.md"
printf '# Old App\n\nOld App is a test.\n' > "$app/README.md"
cat > "$app/src/OldApp/OldApp.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <ItemGroup>
    <EmbeddedResource Include="Migrations\*.sql" LogicalName="migrations/app/%(Filename)%(Extension)" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\base\src\Base.Web\Base.Web.csproj" />
  </ItemGroup>
</Project>
XML
cat > "$app/tests/OldApp.Tests/OldApp.Tests.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\src\OldApp\OldApp.csproj" />
  </ItemGroup>
</Project>
XML
cat > "$app/OldApp.slnx" <<'XML'
<Solution>
  <Folder Name="/src/">
    <Project Path="src/OldApp/OldApp.csproj" />
  </Folder>
  <Folder Name="/base/">
    <Project Path="base/src/Base.Core/Base.Core.csproj" />
    <Project Path="base/src/Base.Web/Base.Web.csproj" />
  </Folder>
</Solution>
XML
cat > "$app/Dockerfile" <<'EOF2'
COPY base/VERSION base/VERSION
COPY base/src base/src
COPY base/ui base/ui
EOF2
cat > "$app/Directory.Packages.props" <<'XML'
<Project>
  <ItemGroup>
    <PackageVersion Include="Npgsql" Version="9.0.0" />
    <!-- the column store of the statistics -->
    <PackageVersion Include="DuckDB.NET.Data.Full" Version="1.5.6" />
  </ItemGroup>
</Project>
XML
echo "create table items (id uuid primary key);" > "$app/src/OldApp/Migrations/001_items.sql"
cat > "$app/src/OldApp/Program.cs" <<'CS'
builder.AddBase(new BaseAppOptions("old", "Old", typeof(Program).Assembly)
{
    Roles = [new AppRole("admin", new Localized("Administrator", "Administration")), new AppRole("member", new Localized("Member", "Mitglied"))],
});
CS
cat > "$app/src/OldApp/Items/ItemEndpoints.cs" <<'CS'
internal static class ItemEndpoints
{
    public static void MapItems(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/items", async (HttpContext ctx) => Results.Ok());
        app.MapGet("/api/items/{id:guid}", async (Guid id, HttpContext ctx) => Results.Ok());
        app.MapPost("/api/items", async (ItemRequest body, HttpContext ctx) =>
        {
            return Results.Ok();
        }).RequireRole("admin");
        app.MapDelete("/api/items/{id:guid}", async (Guid id) => Results.NoContent());
    }
}
CS
cat > "$app/src/OldApp/Items/RouteEndpoints.cs" <<'CS'
internal static class RouteEndpoints
{
    private const string Prefix = "/api/routes";
    public static void MapRoutes(this IEndpointRouteBuilder app)
    {
        var door = app.MapGroup(Prefix)
            .RequireRole("editor");
        door.MapGet("/", ListRoutes);
        door.MapPut("/{id}", async (Guid id, HttpContext ctx) => Results.Ok());
        var open = app.MapGroup("/api/open");
        open.AddEndpointFilter(async (inv, next) => await next(inv));
        open.MapPost("/ping", async (HttpContext ctx) => Results.Ok());
        var odd = app.MapGroup(Compute());
        odd.MapGet("/x", async () => Results.Ok());
    }
}
CS
cat > "$app/src/OldApp/wwwroot/app.js" <<'JS'
import { router } from '/base/base.js';
const pages = router({
  '/': listPage,
  '/items/:id': itemPage,
}, frame);
Object.assign(pages, router(Object.fromEntries(Object.entries({
  '/routes': () => routesPage(pages),
  '/routes/:id/edit': (p) => routePage(pages, { id: p.id }),
}).map(([k, fn]) => [k, own(fn)])), frame));
el.innerHTML = '<b>x</b>';
JS
cat > "$app/src/OldApp/wwwroot/app.css" <<'CSS'
:root { --accent-hue: 152; }
.card { background: #ff8800; width: 120px; }
CSS
cat > "$app/src/OldApp/wwwroot/i18n/de.js" <<'JS'
/* Deutsche Texte. */
export default {
  // the list
  'nav.items': 'Liste',
  'shell.nav': 'Meine Bereiche',
  'items.allItems': 'Alle Einträge',
  'items.it\'s': 'nie',
  'items.quote': 'Er sagte \'ja\'',
  'items.double': "Sie sagte 'nein'",
  'items.tricky': 'a' + 'b',
};
JS
sed -e "s/Liste/List/; s/Alle Einträge/All items/" -e "s/'items.it\\\\'s': 'nie',//" -e "s/Er sagte/He said/; s/'ja'/'yes'/; s/Sie sagte 'nein'/She said 'no'/" "$app/src/OldApp/wwwroot/i18n/de.js" > "$app/src/OldApp/wwwroot/i18n/en.js"
g init -q -b main && g add -A && g commit -q -m "the app of 0.x"
head_before="$(g rev-parse HEAD)"

echo "what it refuses"
echo x > "$app/untracked"
out="$("$M" "$app" --head 2>&1)"; rc=$?
check "a dirty tree (exit 1, says why)" bash -c '[ "$1" -eq 1 ] && grep -q "not clean" <<< "$2"' _ "$rc" "$out"
check "...and has changed nothing (still on main, base/ as it was)" bash -c '[ "$(git -C "$1" branch --show-current)" = main ] && [ ! -d "$1/base/src/Base.Ui" ]' _ "$app"
rm "$app/untracked"
mkdir -p "$tmp/plain/base"; echo 0.4.12 > "$tmp/plain/base/VERSION"; echo > "$tmp/plain/base/MANIFEST"
check "a folder that is no git repository" bash -c '! "$1" "$2" --head >/dev/null 2>&1' _ "$M" "$tmp/plain"
check "sync-base.sh refuses the app of 0.x and points at migrate-1.0.sh" bash -c 'out="$("$1/scripts/sync-base.sh" "$2" --head 2>&1)"; [ $? -ne 0 ] && grep -q "migrate-1.0.sh" <<< "$out"' _ "$src" "$app"

echo "the move"
out="$("$M" "$app" --head 2>&1)"; rc=$?
check "runs (exit 0)" test "$rc" -eq 0
check "works on the branch migrate-1.0" test "$(g branch --show-current)" = migrate-1.0
check "never commits" test "$(g rev-parse HEAD)" = "$head_before"
check "main still points where it did" test "$(g rev-parse main)" = "$head_before"
check "base/ is the base of 1.0 (Service and Ui, a manifest that holds)" bash -c 'cd "$1/base" && [ -d src/Base.Service ] && [ -d src/Base.Ui ] && sha256sum --quiet -c MANIFEST' _ "$app"
check "the project references Base.Ui, Base.Accounts and Base.Web" bash -c 'for m in Base.Ui Base.Accounts Base.Web; do grep -q "base\\\\src\\\\$m\\\\$m.csproj" "$1/src/OldApp/OldApp.csproj" || exit 1; done' _ "$app"
check "the project embeds the texts and the stylesheet, and keeps its migrations" bash -c 'grep -q "texts/%(Filename)" "$1" && grep -q "assets/app.css" "$1" && grep -q "migrations/app/" "$1"' _ "$app/src/OldApp/OldApp.csproj"
check "the solution lists the modules of 1.0" bash -c 'grep -q "Base.Ui.csproj" "$1/OldApp.slnx" && grep -q "Base.Service.csproj" "$1/OldApp.slnx" && [ "$(grep -c "Base.Web.csproj" "$1/OldApp.slnx")" -eq 1 ]' _ "$app"
check "the Dockerfile follows base/ui" bash -c 'if [ -d "$1/base/ui" ]; then grep -q "base/ui" "$1/Dockerfile"; else ! grep -q "base/ui" "$1/Dockerfile"; fi' _ "$app"
check "the version in CLAUDE.md follows" bash -c '! grep -q "0.4.12" "$1/CLAUDE.md"' _ "$app"
check "the layers and Texts exist" bash -c 'for d in Data Logic Service Pages Components Texts Assets; do [ -d "$1/src/OldApp/$d" ] || exit 1; done' _ "$app"
check "the migrations are untouched" bash -c '[ -z "$(git -C "$1" status --porcelain -- src/OldApp/Migrations)" ]' _ "$app"
check "Directory.Packages.props is merged: the base's version wins, the app's own package stays with its comment" bash -c 'f="$1/Directory.Packages.props"; grep -q "DuckDB.NET.Data.Full" "$f" && grep -q "the column store of the statistics" "$f" && grep -q "Npgsql\" Version=\"$(grep -o "Npgsql\" Version=\"[^\"]*" "$2/Directory.Packages.props" | sed "s/.*\"//")" "$f" && ! grep -q "9.0.0" "$f" && [ "$(grep -c "Include=\"Npgsql\"" "$f")" -eq 1 ] && [ "$(grep -c "</Project>" "$f")" -eq 1 ]' _ "$app" "$src"
check "the old files stay for the hand work (wwwroot, Program.cs)" test -f "$app/src/OldApp/wwwroot/app.js" -a -f "$app/src/OldApp/Program.cs"
d="$app/src/OldApp/Texts"
check "Texts: de and en have the same keys, all lower case" bash -c 'diff <(grep -oE "^[A-Za-z0-9._-]+ =" "$1/de.txt" | sort) <(grep -oE "^[A-Za-z0-9._-]+ =" "$1/en.txt" | sort) >/dev/null && ! grep -qE "^[a-z0-9._-]*[A-Z]" "$1/de.txt"' _ "$d"
check "Texts: camelCase became snake_case, the value stands" has "items.all_items = Alle Einträge" "$d/de.txt"
check "Texts: escaped and double quotes are unescaped" bash -c 'grep -qF "items.quote = Er sagte '"'"'ja'"'"'" "$1/de.txt" && grep -qF "items.double = Sie sagte '"'"'nein'"'"'" "$1/de.txt"' _ "$d"
check "Texts: a comment of the script stays a comment" has "# the list" "$d/de.txt"
check "Assets/app.css holds the colour of the app and nothing else of the old css" bash -c 'grep -q -e "--accent-hue: 152;" "$1" && ! grep -q "ff8800" "$1"' _ "$app/src/OldApp/Assets/app.css"
r="$app/docs/migration-1.0.md"
check "the report exists and names the base versions" bash -c 'grep -q "0.4.12 to" "$1"' _ "$r"
check "report: a service stub for every endpoint (4), the role of a protected one" bash -c '[ "$(grep -c "^public sealed class .* : Service<TODO, TODO>" "$1")" -eq 8 ] && grep -q "POST /api/items   (role today: admin)" "$1" && grep -q "class ReadItem " "$1"' _ "$r"
check "report: a page stub for every route of the router, with {id}" bash -c '[ "$(grep -c "^public sealed class .* : Page" "$1")" -eq 4 ] && grep -q "\[Page(\"/items/{id}\"" "$1"' _ "$r"
check "report: a MapGroup keeps its prefix and its role, a method group gives the name, a route value is one" bash -c 'grep -q "// GET /api/routes/   (role today: editor)" "$1" && grep -q "class ListRoutes " "$1" && grep -q "// PUT /api/routes/{id}   (role today: editor)" "$1" && grep -q "class UpdateRoute " "$1"' _ "$r"
check "report: a group with a filter says unknown, a prefix it cannot read says unknown" bash -c 'grep -q "POST /api/open/ping   (role today: unknown (the group open has a filter" "$1" && grep -q "GET <unknown prefix of the group odd>/x" "$1"' _ "$r"
check "report: the pages of a router that is wrapped (a hash router) are found" bash -c 'grep -q "\[Page(\"/routes/{id}/edit\"" "$1"' _ "$r"
check "report: no absolute path of the machine in it (SEC-06)" bash -c '! grep -qE "$2|/home/|/tmp/" "$1"' _ "$r" "$tmp"
check "report: the roles, the renamed keys, the line that could not be converted" bash -c 'grep -q "^- \`member\`" "$1" && grep -q "items.allItems\` -> \`items.all_items" "$1" && grep -q "items.tricky" "$1"' _ "$r"
check "report: the own colour, the inline size and the markup trick are named" bash -c 'grep -q "ff8800" "$1" && grep -q "innerHTML" "$1"' _ "$r"
check "report: a key the base has too is named with a new name, and check-app.sh finds it" bash -c 'grep -q "\`shell.nav\` -> \`app.shell.nav\`" "$1" && grep -q "I18N-01.*the text .shell.nav. is in" "$1"' _ "$r"
check "check-app.sh names the 0.x leftovers (wwwroot/app.js, wwwroot/i18n) of an app on 1.0" bash -c 'grep -q "wwwroot/app.js is a leftover of 0.x" "$1" && grep -q "wwwroot/i18n is a leftover of 0.x" "$1"' _ "$r"
check "report: what check-app.sh says (the four calls are missing)" bash -c 'grep -q "What check-app.sh says now" "$1" && grep -q "CODE-07" "$1"' _ "$r"
check "the screen says where the report is and that nothing is committed" bash -c 'grep -q "docs/migration-1.0.md" <<< "$1" && grep -q "Nothing is committed" <<< "$1"' _ "$out"
out="$("$M" "$app" --head 2>&1)"; rc=$?
check "a second run is refused: the app is on 1.0" bash -c '[ "$1" -eq 1 ] && grep -q "layout of 1.0" <<< "$2"' _ "$rc" "$out"

if [ "${#failed[@]}" -eq 0 ]; then echo "migration: green"; exit 0; fi
echo "migration: red ($(IFS=';'; echo "${failed[*]}"))"; exit 1
