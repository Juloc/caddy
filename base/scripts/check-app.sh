#!/usr/bin/env bash
# Shows how far an app is from the base: its copy of the base against the version it was taken from and against this repository,
# and a few rules that can be checked from the files alone.
#
#   scripts/check-app.sh <app folder> [--head] [--major] [--pre]
#
# The copy is compared with the newest stable release (tag vX.Y.Z) of its own major version (the first number of base/VERSION); when a
# newer major exists one line says so. --major compares with the highest major, --pre also takes pre-release tags, --head takes this
# working tree as it is.
# An app of 1.0 (its base/ has src/Base.Ui) is checked with the rules of 1.0: texts files, layers, the four calls, no SQL in a page.
# The layout of the app's project (SVC-01, decision 330 D) is checked as WARNINGS: they are printed, counted and never fail (exit code 0). With base 1.2 they become findings.
# Exit code 0: clean (the base may still be newer; that is said, not failed). 1: files of the base were edited in the app, or a rule is broken.
set -uo pipefail
source "$(dirname "$0")/lib.sh"

app="${1:-}"; [ $# -eq 0 ] || shift
source_mode=release; cross=0; pre=""
for a in "$@"; do
  case "$a" in --head) source_mode=head ;; --major) cross=1 ;; --pre) pre=pre ;; *) fail "unknown argument: $a" ;; esac
done
[ -n "$app" ] && [ -d "$app" ] || fail "usage: check-app.sh <app folder> [--head] [--major] [--pre]"
app="$(cd "$app" && pwd)"
[ -f "$app/base/MANIFEST" ] || fail "$app has no base/MANIFEST: it was not made with new-app.sh"

problems=0; warnings=0
LAYOUT_MAX_FILES=8   # a layer folder with more .cs files than this directly in it needs topic folders (docs/GUIDE.md)
note() { printf '  %s\n' "$*"; }
# a warning is a finding that does not fail yet (the layout rules, until base 1.2: then change warn to bad)
warn() { printf '  %-8s %s\n' "WARN $1" "$2"; warnings=$((warnings + 1)); }
bad() { printf '  %-8s %s\n' "$1" "$2"; problems=$((problems + 1)); }

app_version="$(tr -d '[:space:]' < "$app/base/VERSION")"
# an app whose copy is itself a pre-release (1.0.0-dev.2) is compared with the pre-release line of its major: with no stable tag yet it could never pass otherwise (tools/check.sh calls this without arguments)
case "$app_version" in *-*) pre=pre ;; esac
# a pre-release copy of a major that has no tag at all yet (2.0.0-dev.N while 2.0 is built on dev): compare with this working tree instead of stopping. Only a check: sync-base.sh still
# takes an untagged tree only with --head, and no tag is ever set here (a release is the owner's step)
untagged=""
if [ "$source_mode" = release ] && [ "$cross" -eq 0 ] && [ "$pre" = pre ] && ! has_source_tag "$(base_major "$app_version")" pre; then source_mode=head; untagged="$(base_major "$app_version")"; fi
use_source "$source_mode" "$([ "$cross" -eq 1 ] && echo any || base_major "$app_version")" "$pre"
repo_version="$(tr -d '[:space:]' < "$BASE_SRC/VERSION")"
echo "App:  $app"
echo "Base: copy is $app_version (commit $(cat "$app/base/COMMIT" 2>/dev/null || echo "not named: synced before base 2.0.0-dev.3")), the base is $repo_version ($BASE_FROM, commit $BASE_COMMIT)"
major_hint
[ -z "$untagged" ] || echo "note: no tag of major $untagged yet (its versions are pre-releases on dev), so the copy is compared with this working tree; check out dev for a fair comparison."
# how many releases the copy is behind: said loudly from three on, not failed (an app syncs when its owner says so)
missed="$(git -C "$BASE_ROOT" tag -l 'v[0-9]*' --sort=v:refname 2>/dev/null | grep -E "$BASE_STABLE_RE" | sed 's/^v//' | awk -v a="$app_version" -v b="$repo_version" '
  function cmp(x, y,   i, p, q) { split(x, p, "."); split(y, q, "."); for (i = 1; i <= 3; i++) { if (p[i] + 0 != q[i] + 0) return (p[i] + 0 < q[i] + 0) ? -1 : 1 } return 0 }
  cmp($0, a) > 0 && cmp($0, b) <= 0 { n++ } END { print n + 0 }')"
[ "$missed" -lt 3 ] || echo "BEHIND: the copy misses $missed releases of the base. Read CHANGELOG.md and run scripts/sync-base.sh soon."

# ---- 1. the copy against its own manifest: was anything in base/ edited in the app? ----
echo
echo "Copy of the base against the version it was taken from"
edited=0
# one sha256sum for all files (a process per file took over 40 minutes under Git Bash on Windows); a CR at a line's end (a CRLF checkout) is not part of a name
while IFS= read -r line; do
  case "$line" in
    *": FAILED open or read") bad MISSING "base/${line%: FAILED open or read}" ;;
    *": FAILED") bad CHANGED "base/${line%: FAILED}" ;;
    *) continue ;;
  esac
  edited=$((edited + 1))
done < <(cd "$app/base" && tr -d '\r' < MANIFEST | sha256sum -c --quiet 2>/dev/null)
while IFS= read -r rel; do
  bad ADDED "base/$rel"; edited=$((edited + 1))
done < <(comm -13 <(tr -d '\r' < "$app/base/MANIFEST" | sed -E 's/^[0-9a-f]+ [ *](\.\/)?//' | LC_ALL=C sort) \
                  <(cd "$app/base" && find . -type f ! -path './MANIFEST' ! -path './src/*/bin/*' ! -path './src/*/obj/*' | sed 's|^\./||' | LC_ALL=C sort))
[ "$edited" -gt 0 ] || note "unchanged ($(wc -l < "$app/base/MANIFEST") files)"

# ---- 2. the copy against this repository: what would sync-base.sh bring? ----
echo
echo "Copy of the base against $BASE_FROM"
if [ "$(layout_of_app "$app")" -ne "$(layout_of_source)" ]; then
  note "not compared: the copy is a base of $([ "$(layout_of_app "$app")" -eq 1 ] && echo 1.0 || echo 0.x) and $BASE_FROM is a base of $([ "$(layout_of_source)" -eq 1 ] && echo 1.0 || echo 0.x) (an app of 0.x moves with scripts/migrate-1.0.sh)"
else
tmp="$BASE_TMP/check"; mkdir -p "$tmp"
copy_base "$tmp" "$app"
behind="$(diff <(tr -d '\r' < "$app/base/MANIFEST" | sort -k2) <(tr -d '\r' < "$tmp/base/MANIFEST" | sort -k2) | grep '^[<>]' | awk '{print $3}' | grep -vx COMMIT | sort -u)"      # the commit alone is no difference of the files
if [ -z "$behind" ]; then note "up to date"
else
  note "$(wc -l <<< "$behind") file(s) differ from base $repo_version (scripts/sync-base.sh$([ -z "$untagged" ] || echo " --head") brings them):"
  sed 's/^/    base\//' <<< "$behind" | head -40
  [ "$(wc -l <<< "$behind")" -le 40 ] || note "  ..."
fi
fi

# The Compose rules (OPS-01, OPS-02) as one line per finding "RULE text". One service may be a sidecar: marked "# sidecar: <reason>" on its own line, it may carry
# hardening keys and named volumes besides data and db, and has no port; every other service stays minimal; a second sidecar is refused. The one exception: the
# service "app" may carry ONE group_add with ONE group to share a socket with the sidecar, when the sidecar's mark names it: "# sidecar: <reason>; app joins group <gid>".
# The other exception: an app that holds the machine's Docker socket itself says so by ONE comment line "# docker: <reason>" inside its service (or on the line above it);
# then it may carry ONE group_add with ONE group, the machine's docker gid as a number (a name would be looked up in the image, where it is another gid).
compose_findings() {
  awk '
    /^[a-z]/ { top = $1; sub(/:.*/, "", top); next }
    top == "services" && /^  [a-z0-9_-]+:/ {
      svc = $1; sub(/:.*/, "", svc); order[++n] = svc
      if (pending) { dsvc = svc; pending = 0 }
      if ($0 ~ /#[ \t]*docker:/) { r = $0; sub(/^[^#]*#[ \t]*docker:/, "", r); gsub(/[ \t]/, "", r); dmarks++; dsvc = svc; if (r == "") noreason = 1 }
      if ($0 ~ /#[ \t]*sidecar:[ \t]*[^ \t]/) { mark[svc] = 1; sidecars++; mtext[svc] = $0 }
      next }
    top == "services" && /^[ \t]*#[ \t]*docker:/ {
      r = $0; sub(/^[^:]*docker:/, "", r); gsub(/[ \t]/, "", r); dmarks++; if (r == "") noreason = 1
      if ($0 ~ /^    /) dsvc = svc; else pending = 1
      next }
    top == "services" && /^    [a-z_]+:/ {
      k = $1; sub(/:.*/, "", k); key[svc, k] = 1; cur = k
      if (k == "group_add") {
        r = $0; sub(/^[^:]*:/, "", r); sub(/#.*/, "", r); gsub(/[\[\]\042\047 \t]/, "", r)
        if (r != "") { ng[svc] = split(r, gp, ","); gid[svc] = gp[1] } }
      next }
    top == "services" && cur == "group_add" && /^      - / { g = $2; gsub(/[\042\047]/, "", g); if (!ng[svc]++) gid[svc] = g; next }
    top == "services" && cur == "volumes" && /^      - / { v = $2; sub(/:.*/, "", v); uses[svc, v] = 1; next }
    top == "volumes" && /^  [a-z0-9_-]+:/ { v = $1; sub(/:.*/, "", v); vols[++nv] = v; next }
    function joins(s,   side, i, t) {
      if (ng[s] != 1 || gid[s] !~ /^[0-9]+$/) return 0
      if (s == "app" && dsvc == "app" && dmarks == 1) return 1
      for (i = 1; i <= n; i++) if (mark[order[i]]) { side = order[i]; t = mtext[side] }
      return side != "" && t ~ ("app joins group " gid[s] "([^0-9]|$)")
    }
    END {
      split("security_opt cap_drop read_only tmpfs group_add", hard, " ")
      split("cap_add healthcheck user entrypoint command", bad, " ")
      if (dmarks > 1) print "OPS-02 docker-compose.yml has more than one # docker: mark: one app, one mark"
      if (noreason) print "OPS-02 docker-compose.yml has a # docker: mark without a reason: say why the app holds the Docker socket"
      if (dmarks && dsvc != "app") print "OPS-02 docker-compose.yml has a # docker: mark that is not on the service app"
      if (dmarks && dsvc == "app" && ng["app"] == 1 && gid["app"] !~ /^[0-9]+$/) print "OPS-02 docker-compose.yml: group_add on app must be the Docker group as a number (a name is looked up inside the image, where it is another gid)"
      if (sidecars > 1) print "OPS-02 docker-compose.yml has " sidecars " sidecars: at most one service may be marked # sidecar:"
      for (i = 1; i <= n; i++) {
        s = order[i]
        for (j in bad) if (key[s, bad[j]]) print "OPS-02 docker-compose.yml is not minimal: " bad[j] " on " s " (user, rights, health check and start command belong in the image)"
        for (j in hard) if (key[s, hard[j]] && !mark[s] && !(hard[j] == "group_add" && s == "app" && joins(s))) print "OPS-02 docker-compose.yml is not minimal: " hard[j] " on " s " (hardening keys are only for a service marked # sidecar: <reason>; the app may carry one group_add when the mark says \"app joins group <gid>\")"
        if (mark[s] && key[s, "ports"]) print "OPS-01 the sidecar " s " publishes a port: a sidecar has none"
      }
      extra = 0
      for (i = 1; i <= nv; i++) {
        v = vols[i]; if (v == "data" || v == "db") continue
        ok = 0; for (i2 = 1; i2 <= n; i2++) if (mark[order[i2]] && uses[order[i2], v]) ok = 1
        if (!ok) print "OPS-01 docker-compose.yml has the volume " v ": only data and db, and the volumes of a marked sidecar"
      }
    }' "$1"
}

# ---- 3. rules that the files alone can show (docs/RULES.md) ----
echo
echo "Rules"
before=$problems
compose="$app/docker-compose.yml"
if [ -f "$compose" ]; then
  ! grep -nE '\$\{|\$[A-Za-z_]|env_file' "$compose" >/dev/null || bad OPS-02 "docker-compose.yml uses variables or an env file"
  # OPS-01, OPS-02: minimal, except for one marked sidecar (a comment "# sidecar: <reason>" on its service line): its hardening keys, no port, its own named volumes
  while IFS= read -r finding; do bad "${finding%% *}" "${finding#* }"; done < <(compose_findings "$compose")
  ! sed -n '/^  db:/,/^[a-z]/p' "$compose" | grep -qE '^\s+ports:' || bad OPS-01 "the database publishes a port: never, not for a test either"
  ! grep -qE '^\s+(BASE_DB|TZ):' "$compose" || note "hint OPS-02: since base 0.4.12 a NEW stack needs no BASE_DB and no TZ (the app finds the service db with the image defaults). An existing database keeps the user it was made with: keep BASE_DB there, TZ can go."
else bad OPS-01 "docker-compose.yml is missing"; fi
# CODE-06 looks at the app's own code (src/), where its pages and their scripts live: a server-side program of the app outside src/ (Dev's runner) may have its package.json (decision 567)
[ -z "$(find "$app/src" -name package.json -not -path '*/node_modules/*' -not -path '*/bin/*' -not -path '*/obj/*' 2>/dev/null | head -1)" ] || bad CODE-06 "there is a package.json under src/: the browser side has no build step"
# (the helpers of the rules; rules_0x and rules_10 below choose by the layout of the app's copy of the base)
app_code() { find "$app/src" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*Tests*' -print0 2>/dev/null; }
rules_0x() {
while IFS= read -r -d '' f; do
  rel="${f#"$app/"}"
  ! grep -nE '<[^>]+ style=' "$f" >/dev/null || bad SEC-02 "$rel has an inline style attribute"
  ! grep -niE '<[^>]+ on[a-z]+=' "$f" >/dev/null || bad SEC-02 "$rel has an inline event handler"
  ! grep -nE '<script(>| [^>]*[^c]>)[^<]' "$f" >/dev/null || bad SEC-02 "$rel has an inline script"
  ! grep -nE '(src|href)="(https?:)?//' "$f" >/dev/null || bad SEC-02 "$rel loads something from another server"
done < <(find "$app/src" -path '*/wwwroot/*' -name '*.html' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
while IFS= read -r -d '' f; do
  rel="${f#"$app/"}"
  ! grep -nE '\.innerHTML|insertAdjacentHTML|document\.write|\beval\(' "$f" >/dev/null || bad SEC-05 "$rel builds markup from text (use h() of base.js)"
done < <(find "$app/src" -path '*/wwwroot/*' -name '*.js' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
while IFS= read -r -d '' de; do
  en="$(dirname "$de")/en.js"
  keys() { grep -oE "^\s*'[^']+':" "$1" | tr -d " ':" | sort; }
  if [ ! -f "$en" ]; then bad I18N-01 "${de#"$app/"} has no en.js next to it"
  elif ! diff <(keys "$de") <(keys "$en") >/dev/null; then bad I18N-01 "${de#"$app/"} and en.js do not have the same keys"; fi
done < <(find "$app/src" -path '*/wwwroot/i18n/de.js' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
# I18N-02: every error code the app's server sends has a text in de and en (the app's i18n files or the base's): err.<code>, or a key of the app's own
# that ends in .<code> (a page that words some codes itself, as caddy's gate.denied.<code>). A code ending in a dot is built at run time and not checked.
codes="$(app_code | xargs -0 -r grep -ohE 'Error\.(Invalid|Conflict|Forbidden|NotFound|Unauthorized)\(\s*"[a-z0-9_.]+"|new( Error)?\(\s*ErrorKind\.[A-Za-z]+,\s*"[a-z0-9_.]+"' | grep -oE '"[a-z0-9_.]+"' | tr -d '"' | grep -v '\.$' | sort -u)"
if [ -n "$codes" ]; then
  for lang in de en; do
    keys="$( { find "$app/src" -path "*/wwwroot/i18n/$lang.js" -not -path '*/bin/*' -not -path '*/obj/*' -print0; printf '%s\0' "$app/base/ui/i18n/$lang.js"; } | xargs -0 -r cat 2>/dev/null | grep -oE "^\s*['\"][A-Za-z0-9_.-]+['\"]\s*:" | sed -E "s/^\s*['\"]//; s/['\"]\s*:$//" | sort -u)"
    missing=""
    for c in $codes; do grep -qxF "err.$c" <<< "$keys" || grep -qE "\.${c//./\\.}\$" <<< "$keys" || missing="$missing $c"; done
    [ -z "$missing" ] || bad I18N-02 "no text err.<code> in $lang.js for:$missing"
  done
fi
while IFS= read -r -d '' prog; do
  css="$(dirname "$prog")/wwwroot/app.css"
  [ -f "$css" ] || continue
  if grep -qE -e '--accent-color:' "$css"; then      # a colour, not a hue: AccentHue is its approximate hue and is not compared (COLOR-01); AccentColor (icon, theme colour) must be the same colour
    col_code="$(grep -oE 'AccentColor = "#[0-9A-Fa-f]{6}"' "$prog" | grep -oE '#[0-9A-Fa-f]{6}' | head -1 | tr 'A-F' 'a-f' || true)"
    col_css="$(grep -oE -e '--accent-color: *#[0-9A-Fa-f]{6}' "$css" | grep -oE '#[0-9A-Fa-f]{6}' | head -1 | tr 'A-F' 'a-f' || true)"
    [ -z "$col_css" ] || [ "$col_code" = "$col_css" ] || bad CONTRACT-02 "${prog#"$app/"}: AccentColor (${col_code:-none}) is not the --accent-color of app.css ($col_css); the icon and the theme colour come from it"
    continue
  fi
  hue_code="$(grep -oE 'AccentHue = [0-9]+' "$prog" | grep -oE '[0-9]+' | head -1 || true)"
  hue_css="$(grep -oE -e '--accent-hue: [0-9]+' "$css" | grep -oE '[0-9]+' | head -1 || true)"
  [ -n "$hue_code" ] && [ "$hue_code" = "$hue_css" ] || bad CONTRACT-02 "${prog#"$app/"}: AccentHue ($hue_code) is not the --accent-hue of app.css ($hue_css)"
done < <(find "$app/src" -maxdepth 2 -name Program.cs -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
}
# ---- the rules of an app of 1.0: server pages (Texts/*.txt, Assets, no wwwroot page), a project with Data/Logic/Service/Pages ----
rules_10() {
  local f rel proj de en lang c keys missing css prog col_code col_css hue_code hue_css d miss
  # CODE-06: no build step for the browser: no package.json (above), no source that needs a compiler or a bundler
  while IFS= read -r -d '' f; do bad CODE-06 "${f#"$app/"} needs a build step (plain CSS and JavaScript only)"
  done < <(find "$app" \( -name '*.ts' -o -name '*.tsx' -o -name '*.scss' -o -name '*.sass' -o -name 'vite.config.*' -o -name 'webpack.config.*' -o -name 'tsconfig.json' \) -not -name '*.d.ts' -not -path '*/node_modules/*' -not -path '*/bin/*' -not -path '*/obj/*' -not -path "$app/base/*" -print0)
  # SEC-02: a static page of the app (wwwroot) has no inline style, handler or script and loads nothing from another server; a page written in C# cannot (the writer refuses them)
  while IFS= read -r -d '' f; do
    rel="${f#"$app/"}"
    ! grep -nE '<[^>]+ style=' "$f" >/dev/null || bad SEC-02 "$rel has an inline style attribute"
    ! grep -niE '<[^>]+ on[a-z]+=' "$f" >/dev/null || bad SEC-02 "$rel has an inline event handler"
    ! grep -nE '<script(>| [^>]*[^c]>)[^<]' "$f" >/dev/null || bad SEC-02 "$rel has an inline script"
    ! grep -nE '(src|href)="(https?:)?//' "$f" >/dev/null || bad SEC-02 "$rel loads something from another server"
  done < <(find "$app/src" -name '*.html' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
  # SEC-05: the scripts beside the pages (and in wwwroot) never build markup from text; a vendored library (Vendor/, decision 420) is not the app's code and is left out (decision 435)
  while IFS= read -r -d '' f; do
    rel="${f#"$app/"}"
    ! grep -nE '\.innerHTML|insertAdjacentHTML|document\.write|\beval\(' "$f" >/dev/null || bad SEC-05 "$rel builds markup from text (the base's one function for a fragment of the own server is the only way)"
  done < <(find "$app/src" -name '*.js' -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*/Vendor/*' -print0 2>/dev/null)
  # I18N-01: every Texts folder has de.txt and en.txt with exactly the same keys (German is the default)
  while IFS= read -r -d '' de; do
    en="$(dirname "$de")/en.txt"
    keys() { grep -oE '^[A-Za-z0-9_.-]+[[:space:]]*=' "$1" | tr -d ' =' | sort; }
    if [ ! -f "$en" ]; then bad I18N-01 "${de#"$app/"} has no en.txt next to it"
    elif ! diff <(keys "$de") <(keys "$en") >/dev/null; then bad I18N-01 "${de#"$app/"} and en.txt do not have the same keys: $(diff <(keys "$de") <(keys "$en") | grep '^[<>]' | head -4 | tr '\n' ' ')"; fi
  done < <(find "$app/src" -path '*/Texts/de.txt' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
  while IFS= read -r -d '' en; do [ -f "$(dirname "$en")/de.txt" ] || bad I18N-01 "${en#"$app/"} has no de.txt next to it"
  done < <(find "$app/src" -path '*/Texts/en.txt' -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
  # I18N-01 (a key is in one module only): a text key of the app that the base has too stops the start (Texts.Load names the key and both files), unless the line above it says '#! override'
  # in both languages (the app replaces a text of the base on purpose). The first name of the file shows where the key is taken twice.
  local tkey tf tbf
  while IFS=$'\t' read -r tkey tf tbf; do
    bad I18N-01 "the text '$tkey' is in $tf and also in $tbf: give the app's text a new name (for example app.$tkey), or put '#! override' on the line above it to replace the base's text on purpose"
  done < <(text_clashes "$app")
  # CODE-07 / the move: what is left of 0.x in an app that already is on 1.0 (a 0.x page script, its texts or the 0.x kit)
  for d in "$app"/src/*/; do
    [ -f "$d/$(basename "$d").csproj" ] || continue
    for f in wwwroot/app.js wwwroot/i18n wwwroot/index.html; do [ ! -e "$d$f" ] || bad CODE-07 "${d#"$app/"}$f is a leftover of 0.x (pages are C# now; remove it when the move is done)"; done
  done
  [ ! -d "$app/base/ui" ] || bad CODE-07 "base/ui is the 0.x copy of the look; a base of 1.0 has none (remove it, and the Dockerfile line that copies it)"
  # I18N-02: every error code the app's server sends has a text in de and en (the app's Texts or the base's): err.<code>, or a key of the app that ends in .<code>
  c="$(app_code | xargs -0 -r grep -ohE 'Error\.(Invalid|Conflict|Forbidden|NotFound|Unauthorized)\(\s*"[a-z0-9_.]+"|new( Error)?\(\s*ErrorKind\.[A-Za-z]+,\s*"[a-z0-9_.]+"' | grep -oE '"[a-z0-9_.]+"' | tr -d '"' | grep -v '\.$' | sort -u)"
  if [ -n "$c" ]; then
    for lang in de en; do
      keys="$( { find "$app/src" "$app/base/src" -path "*/Texts/$lang.txt" -not -path '*/bin/*' -not -path '*/obj/*' -print0; } | xargs -0 -r cat 2>/dev/null | grep -oE '^[A-Za-z0-9_.-]+[[:space:]]*=' | tr -d ' =' | sort -u)"
      missing=""
      for f in $c; do grep -qxF "err.$f" <<< "$keys" || grep -qE "\.${f//./\\.}\$" <<< "$keys" || missing="$missing $f"; done
      [ -z "$missing" ] || bad I18N-02 "no text err.<code> in $lang.txt for:$missing"
    done
  fi
  # CONTRACT-02: where the app's definition names an accent in code, it is the one of its app.css (COLOR-01); an app that names none takes the css alone
  css="$(ls "$app"/src/*/Assets/app.css "$app"/src/*/wwwroot/app.css 2>/dev/null | head -1 || true)"
  if [ -n "$css" ]; then
    while IFS= read -r -d '' prog; do
      if grep -qE -e '--accent-color:' "$css"; then
        col_code="$(grep -oE 'AccentColor = "#[0-9A-Fa-f]{6}"' "$prog" | grep -oE '#[0-9A-Fa-f]{6}' | head -1 | tr 'A-F' 'a-f' || true)"
        col_css="$(grep -oE -e '--accent-color: *#[0-9A-Fa-f]{6}' "$css" | grep -oE '#[0-9A-Fa-f]{6}' | head -1 | tr 'A-F' 'a-f' || true)"
        [ -z "$col_code" ] || [ -z "$col_css" ] || [ "$col_code" = "$col_css" ] || bad CONTRACT-02 "${prog#"$app/"}: AccentColor ($col_code) is not the --accent-color of app.css ($col_css)"
      else
        hue_code="$(grep -oE 'AccentHue = [0-9]+' "$prog" | grep -oE '[0-9]+' | head -1 || true)"
        hue_css="$(grep -oE -e '--accent-hue: [0-9]+' "$css" | grep -oE '[0-9]+' | head -1 || true)"
        [ -z "$hue_code" ] || [ "$hue_code" = "$hue_css" ] || bad CONTRACT-02 "${prog#"$app/"}: AccentHue ($hue_code) is not the --accent-hue of app.css (${hue_css:-none})"
      fi
    done < <(grep -rlZE 'Accent(Hue|Color) = ' "$app/src" --include=*.cs --exclude-dir=bin --exclude-dir=obj 2>/dev/null)
  fi
  # CODE-07: the app is built on the four calls of the base
  for c in "$BASE_CALL_ADD" "$BASE_CALL_START" "$BASE_CALL_USE" "$BASE_CALL_MAP"; do
    app_code | xargs -0 -r grep -lE "\.$c\(" >/dev/null 2>&1 || bad CODE-07 "no call of $c in the app's code (the four calls: $BASE_CALL_ADD, $BASE_CALL_START, $BASE_CALL_USE, $BASE_CALL_MAP)"
  done
  # the layers of an app (SVC-01, PAGE-02): the project has Data, Service and Pages (Logic as soon as a rule needs more than one statement; Components when it has parts of its own),
  # and a page or a part never reaches the database: no Sql, no Tx, no connection in Pages/ and Components/
  for proj in "$app"/src/*/; do
    [ -f "$proj/$(basename "$proj").csproj" ] || continue
    miss=""; for d in Data Service Pages; do [ -d "$proj/$d" ] || miss="$miss $d/"; done
    [ -z "$miss" ] || bad SVC-01 "${proj#"$app/"} has no folder:$miss (the layers are Data, Logic, Service, Pages; Logic as soon as a rule needs more than one statement)"
    while IFS= read -r -d '' f; do
      hits="$(grep -nE '\b(Sql|Tx|NpgsqlDataSource|NpgsqlConnection|NpgsqlCommand|DataSources)\b|"[[:space:]]*(select|insert|update|delete)[[:space:]]' "$f" | grep -v '^\s*[0-9]*:\s*//' | cut -d: -f1 | head -3 | paste -sd, -)"
      [ -z "$hits" ] || bad PAGE-02 "${f#"$app/"}:$hits touches the database (a page calls a service, never SQL)"
    done < <(find "${proj%/}/Pages" "${proj%/}/Components" -name '*.cs' -print0 2>/dev/null)
  done

  # the layout (SVC-01, decision 330 D): WARNINGS until base 1.2, then findings (change warn to bad)
  for proj in "$app"/src/*/; do
    [ -f "$proj/$(basename "$proj").csproj" ] || continue
    proj="${proj%/}"
    for d in "$proj"/*/; do
      d="$(basename "$d")"
      case "$d" in Data|Logic|Service|Pages|Components|Texts|Migrations|Assets|Integrations|Workers|Vendor|Properties|wwwroot|bin|obj) ;;
        *) warn SVC-01 "${proj#"$app/"}/$d/ is not a layer folder (the layers are Data, Logic, Service, Pages, Components, Texts, Migrations, Assets, and wwwroot for static files; Integrations and Workers when needed, Vendor for vendored browser libraries)" ;; esac
    done
    for d in Data Logic Service Pages Components; do
      [ -d "$proj/$d" ] || continue
      n="$(find "$proj/$d" -maxdepth 1 -type f -name '*.cs' | wc -l)"
      [ "$n" -gt "$LAYOUT_MAX_FILES" ] || continue
      [ -z "$(find "$proj/$d" -mindepth 1 -maxdepth 1 -type d | head -1)" ] || continue
      warn SVC-01 "${proj#"$app/"}/$d/ holds $n files and no topic folder (more than $LAYOUT_MAX_FILES: one folder per topic, for example $d/Items/)"
    done
    # the marks of the services (TOOL-01): a service of the areas User and Admin carries exactly one of [Tool] and [NoTool("reason")]; a WARNING until the tool door is built.
    # The start stops for what protects (TOOL-04, the names of tools); this reports what is only forgotten. More than 15 main tools are too many for a model to choose from.
    mains=0
    while IFS= read -r -d '' f; do
      case "$f" in "$proj"/Service/*|"$proj"/Integrations/*) ;; *) grep -q ': Service<' "$f" || continue ;; esac
      miss="$(grep -vE '^[[:space:]]*//' "$f" | awk '
        function flush() {
          if (cls == "" || skip) return
          if (t + n == 0) printf "%s has neither [Tool] nor [NoTool(\"reason\")]\n", cls
          else if (t + n > 1) printf "%s has both [Tool] and [NoTool]\n", cls
        }
        /\[Tool[](,(]/ { ta = 1 }
        /NoTool\(/ { na = 1 }
        /class [A-Za-z0-9_]+.*: *Service</ { flush(); match($0, /class [A-Za-z0-9_]+/); cls = substr($0, RSTART + 6, RLENGTH - 6); t = ta; n = na; ta = 0; na = 0; skip = ($0 ~ /ServiceInfo\.(Public|Door|System)\(/); next }
        /override ServiceInfo Info/ { if ($0 ~ /ServiceInfo\.(Public|Door|System)\(/) skip = 1 }
        END { flush() }
      ')"
      [ -z "$miss" ] || while IFS= read -r m; do warn TOOL-01 "${f#"$app/"}: $m"; done <<< "$miss"
      mains=$((mains + $(grep -cE '^\s*\[Tool\(.*Main *= *true' "$f")))
    done < <(find "$proj" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -print0)
    [ "$mains" -le 15 ] || warn TOOL-01 "${proj#"$app/"} marks $mains services [Tool(Main = true)]: at most 15 (about ten is right; a model handed too many tools chooses badly)"
    while IFS= read -r -d '' f; do
      case "$f" in "$proj"/Integrations/*) continue ;; esac
      grep -vE '^\s*//' "$f" | grep -qE '\b(HttpClient|IHttpClientFactory)\b' && warn SVC-01 "${f#"$app/"} uses an HTTP client: code that talks to another system lives in Integrations/"
    done < <(find "$proj" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -print0)
    while IFS= read -r -d '' f; do
      case "$f" in "$proj"/Workers/*) continue ;; esac
      grep -vE '^\s*//' "$f" | grep -qE '\b(BackgroundService|IHostedService)\b' && warn SVC-01 "${f#"$app/"} is a background job: work without a request lives in Workers/"
    done < <(find "$proj" -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -print0)
  done
}
layout="$(layout_of_app "$app")"
if [ "$layout" -eq 1 ]; then rules_10; else rules_0x; fi
# CODE-05: the app's own code takes the time from a TimeProvider. Tests, bin/obj and the copy of the base (base/) are not looked at; comments are skipped,
# and a line that names CODE-05 is an exception written down on purpose.
while IFS= read -r -d '' f; do
  hits="$(grep -nE '\bDateTime(Offset)?\.(Now|UtcNow|Today)\b' "$f" | grep -v 'CODE-05' | sed -E 's#//.*$##' | grep -E '\bDateTime(Offset)?\.(Now|UtcNow|Today)\b' | cut -d: -f1 | head -5 | paste -sd, -)"
  [ -z "$hits" ] || bad CODE-05 "${f#"$app/"}:$hits reads the system clock (DateTime.Now/UtcNow, DateTimeOffset.Now/UtcNow); take it from the TimeProvider"
done < <(app_code)
# OPS-04: the app's image (the Dockerfile at its root) checks its own health; since 0.4.7 with bash over /dev/tcp, not by starting a runtime every 30 seconds
df="$app/Dockerfile"
if [ -f "$df" ]; then
  if ! grep -qE '^HEALTHCHECK ' "$df"; then bad OPS-04 "Dockerfile has no HEALTHCHECK (the container asks /api/health)"
  elif grep -qE '^HEALTHCHECK .*"dotnet"' "$df"; then note "hint: the Dockerfile starts dotnet for its health check; the start app's asks with bash (0.4.7, much less CPU when idle)"; fi
  # OPS-01: the server runs as an ordinary user (USER in the image); root only when the Dockerfile names its decision ("# root: decision <n>") and narrows itself (no-new-privileges and a bounding set), decision 611
  if ! grep -qE '^USER +[^0r ]' "$df" || grep -qE '^USER +(0|root)\b' "$df"; then
    if ! grep -qE '^# root: decision [0-9]+' "$df"; then bad OPS-01 "the image runs as root: an ordinary USER, or a line '# root: decision <n>' naming why (decision 611)"
    elif ! grep -qE 'no-new-privs|no-new-privileges' "$df" || ! grep -qE 'bounding-set|cap-drop|--inh-caps' "$df"; then bad OPS-01 "the image runs as root with a reason, but without no-new-privileges and a narrowed set of capabilities (decision 611)"; fi
  fi
fi
if [ -f "$app/CLAUDE.md" ]; then
  grep -q "base version: \*\*$app_version\*\*" "$app/CLAUDE.md" || bad CODE-07 "CLAUDE.md does not name the base version $app_version of the copy"
else bad CODE-07 "CLAUDE.md is missing"; fi
# DOC-01 to DOC-04: the README is the product page. It has an Install part, no headings of a work log, and its links point to files that exist;
# a missing picture and a README longer than 150 lines are said as hints.
readme="$app/README.md"
if [ -f "$readme" ]; then
  grep -qiE '^##+ +install' "$readme" || bad DOC-02 "README.md has no Install part (## Install)"
  log_heads="$(grep -iE '^##+ +(state|status|stand|plan|plans|roadmap|phases?|structure|folder structure|struktur|aufbau|map|decisions|entscheidungen|notes|notizen|todo|open questions|offene fragen)\b' "$readme" | head -3 | paste -sd'|' -)"
  [ -z "$log_heads" ] || bad DOC-03 "README.md has headings of a work log ($log_heads): move them to docs/"
  broken=""
  while IFS= read -r link; do
    path="${link%%#*}"
    [ -z "$path" ] || [ -e "$app/$path" ] || broken="$broken $path"
  done < <(grep -oE '\]\([^)[:space:]]+\)' "$readme" | sed -E 's/^\]\(//; s/\)$//' | grep -vE '^(https?:|mailto:|#)')
  [ -z "$broken" ] || bad DOC-02 "README.md links to files that do not exist:$broken"
  grep -qE '!\[[^]]*\]\(|<img ' "$readme" || note "hint DOC-04: README.md has no screenshot yet (docs/screenshots/, made-up data)"
  [ "$(wc -l < "$readme")" -le 150 ] || note "hint DOC-04: README.md has $(wc -l < "$readme") lines; move the long parts into docs/"
else bad DOC-01 "README.md is missing"; fi
[ "$problems" -gt "$before" ] || note "nothing found by the file checks (the tests of the base cover the rest)"

echo
[ "$warnings" -eq 0 ] || echo "$warnings layout warning(s): they do not fail now; with base 1.2 they are findings (docs/GUIDE.md, the layout of an app)."
if [ "$problems" -eq 0 ]; then echo "Clean$([ "$warnings" -eq 0 ] || echo " (nothing fails; the layout warnings above are to be moved)")."; exit 0; fi
echo "$problems finding(s)."
exit 1
