#!/usr/bin/env bash
# Shared by new-app.sh, sync-base.sh and check-app.sh: what "the base inside an app" is.
#
# An app carries a COPY of the base in its folder base/ (CODE-07):
#   base/src/Base.*   the C# modules, referenced by the app's project
#   base/ui/          the look (only while a module still embeds files of it; the 1.0 modules carry their own: Base.Ui/Theme)
#   base/RULES.md     the rulebook of this version
#   base/RULES-INDEX.md   one line per rule: find the number there, then read only that rule in RULES.md
#   base/LESSONS.md   what went wrong before, so it happens once (DOC-06)
#   base/GUIDE.md     how to build a page, a service, a component, the texts (the guide of the base)
#   base/GUIDE-CONTENTS.md   the headings of GUIDE.md with line ranges
#   base/tools/       what an app runs on itself: check.sh before a push (TEST-03), the walkthrough (TEST-04)
#   base/VERSION      the version of the base the copy was taken from
#   base/COMMIT       the commit of the base repository the copy was taken from ("+changes" when the working tree had changes), so two copies of one version can be told apart
#   base/MANIFEST     SHA-256 of every file of the copy, so drift can be shown
# Nothing in base/ is edited in the app. A change goes into the base repository and comes back with sync-base.sh.

BASE_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# The modules of the two layouts: 0.x (a JSON door, one page with a script) and 1.0 (server pages from C# components). Which one a copy has is told by
# its folder src/Base.Ui (layout_of_source, layout_of_app); the version number is not used for it, so a tree that is still on its way to 1.0 is told right too.
BASE_MODULES_0X="Base.Core Base.Data Base.Accounts Base.Web"
# Base.Ocr (OCR-01) is copied into every app's base/ but stays out of its solution: an app that reads text adds the project reference itself (GUIDE "Reading text
# from pictures and PDFs"), so the copy must hold it; before this, sync-base.sh left it out and the guide's reference pointed at nothing.
BASE_MODULES_10="Base.Core Base.Data Base.Service Base.Accounts Base.Ui Base.Web Base.Ocr"
BASE_MODULES="$BASE_MODULES_10"

# ---- the start app and the four calls: THE one place that names them (the chief changes these lines when the start app is renamed) ----
# START_APP_DIR     the 1.0 start project inside the base repository; new-app.sh copies it
# START_APP_NAME    its namespace, project and assembly name; also the stem of its host class (<name>Host, <name>Program) and of its test names
# START_APP_ID      its app id (lower case, in strings: the migration set, the cookie)
# START_APP_TITLE   the name people see, as written in its BaseAppOptions
# BASE_CALL_*       the four calls an app makes (check-app.sh looks for them; migrate-1.0.sh writes them into its report)
START_APP_DIR="samples/StartApp"
START_APP_NAME="StartApp"
START_APP_ID="startapp"
START_APP_TITLE="Start App"
BASE_CALL_ADD="AddBase"; BASE_CALL_START="StartBaseAsync"; BASE_CALL_USE="UseBase"; BASE_CALL_MAP="MapBase"

fail() { echo "error: $*" >&2; exit 1; }

# Where the copied files come from (BASE_SRC). By default the newest STABLE release (a tag vX.Y.Z, no suffix) inside the major version
# of the app, so an app of 0.x is never pulled into 1.0 by a sync (a deliberate step: --major). Unpacked from git:
# an app never gets what is still being built on main. use_source head takes this working tree as it is (to try out what is not released).
#
#   use_source <release|head> [<major>|any] [pre]
#
# major: the first number of the app's base/VERSION, or "any" (new-app.sh has no app yet: the highest major). pre: pre-release tags
# (vX.Y.Z-something) are candidates too. Order: v0.10.0 above v0.9.0, and v1.0.0 above v1.0.0-dev.2 (versionsort.suffix=-).
# Sets BASE_NEWER_MAJOR to the newest stable tag of a higher major than the one used (empty when there is none).
BASE_TMP="$(mktemp -d)"; trap 'rm -rf "$BASE_TMP"' EXIT
BASE_SRC="$BASE_ROOT"; BASE_FROM="this working tree"; BASE_NEWER_MAJOR=""
# the commit the source is (written to base/COMMIT): HEAD of the working tree, with "+changes" when it has changes that are not committed
BASE_COMMIT="$(git -C "$BASE_ROOT" rev-parse HEAD 2>/dev/null || echo unknown)$([ -z "$(git -C "$BASE_ROOT" status --porcelain 2>/dev/null)" ] || echo +changes)"
BASE_STABLE_RE='^v[0-9]+\.[0-9]+\.[0-9]+$'
base_tags() { git -C "$BASE_ROOT" -c versionsort.suffix=- tag -l 'v[0-9]*' --sort=-v:refname; }
use_source() {
  local mode="${1:-release}" major="${2:-any}" pre="${3:-}" tag re="$BASE_STABLE_RE" tags
  [ "$mode" != head ] || return 0
  [ "$pre" != pre ] || re='^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'
  tags="$(base_tags | grep -E "$re" || true)"
  [ "$major" = any ] || tags="$(grep -E "^v$major\." <<< "$tags" || true)"
  tag="$(head -1 <<< "$tags")"
  if [ -z "$tag" ]; then
    [ "$major" = any ] && fail "no release tag (vX.Y.Z) in $BASE_ROOT; --head takes the working tree instead"
    fail "no stable release tag of major $major (v$major.Y.Z) in $BASE_ROOT; --pre also takes pre-releases, --head the working tree"
  fi
  if [ "$major" != any ]; then
    local top; top="$(base_tags | grep -E "$BASE_STABLE_RE" | head -1)"
    [ -z "$top" ] || [ "$(base_major "$top")" -le "$major" ] || BASE_NEWER_MAJOR="$top"
  fi
  mkdir -p "$BASE_TMP/release"
  git -C "$BASE_ROOT" archive "$tag" | tar -x -C "$BASE_TMP/release"
  BASE_SRC="$BASE_TMP/release"; BASE_FROM="release $tag"; BASE_COMMIT="$(git -C "$BASE_ROOT" rev-list -n 1 "$tag")"
}
# use_tag <tag> <major>: takes exactly this tag (vX.Y.Z or vX.Y.Z-pre) as the source (sync-base.sh --tag). Refuses a tag that does not exist or is of another major.
use_tag() {
  local tag="$1" major="$2"
  [[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || fail "not a tag like v2.0.1 or v2.0.1-dev.43: $tag"
  git -C "$BASE_ROOT" rev-parse -q --verify "refs/tags/$tag" >/dev/null || fail "the tag $tag does not exist in $BASE_ROOT"
  [ "$(base_major "$tag")" = "$major" ] || fail "the tag $tag is of major $(base_major "$tag"), the app is of major $major: --tag stays inside the app's major (--major is the deliberate move)"
  mkdir -p "$BASE_TMP/release"
  git -C "$BASE_ROOT" archive "$tag" | tar -x -C "$BASE_TMP/release"
  BASE_SRC="$BASE_TMP/release"; BASE_FROM="release $tag"; BASE_COMMIT="$(git -C "$BASE_ROOT" rev-list -n 1 "$tag")"
}
# has_source_tag <major>|any [pre]: whether use_source release would find a tag (the same choice of tags), without failing
has_source_tag() {
  local major="${1:-any}" re="$BASE_STABLE_RE" tags
  [ "${2:-}" != pre ] || re='^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'
  tags="$(base_tags | grep -E "$re" || true)"
  [ "$major" = any ] || tags="$(grep -E "^v$major\." <<< "$tags" || true)"
  [ -n "$tags" ]
}
# base_major <version or tag>: the first number (v1.2.3 and 1.2.3 give 1)
base_major() { local v="${1#v}"; echo "${v%%.*}"; }
# major_hint: one line when a newer major exists than the one used
major_hint() { [ -z "$BASE_NEWER_MAJOR" ] || echo "note: a newer major exists ($BASE_NEWER_MAJOR). This stays inside the app's major. An app of 0.x moves with scripts/migrate-1.0.sh (it rewrites the app); sync-base.sh <app> --major renews the copy of an app that is already on the layout of the newer major."; }

# layout_of_source: 1 when BASE_SRC is a base of 1.0 (server pages: it has src/Base.Ui), else 0. layout_of_app <app>: the same for the copy in <app>/base.
layout_of_source() { if [ -d "$BASE_SRC/src/Base.Ui" ]; then echo 1; else echo 0; fi; }
layout_of_app() { if [ -d "$1/base/src/Base.Ui" ]; then echo 1; else echo 0; fi; }

# copy_base <app folder>: writes <app>/base fresh from BASE_SRC. The modules and the files follow the layout of the source: a 1.0 source brings
# Base.Service and Base.Ui and no top-level ui/ (the look lives in Base.Ui/Theme); ui/ is copied only while a module of the source still embeds files from it.
# Of the designed icon sets (src/Base.Web/AppIcons/<id>/, decision 778) only the ids named by <BaseAppIcon> in the app's Directory.Build.props are copied
# (";" separates ids; the props file is read from <app folder>, or from the optional second argument); an app without the property gets no AppIcons folder.
copy_base() {
  local dest="$1/base" m modules="$BASE_MODULES_0X" props="${2:-$1}/Directory.Build.props" id icons=""
  [ ! -f "$props" ] || icons="$(sed -n 's#.*<BaseAppIcon>\([^<]*\)</BaseAppIcon>.*#\1#p' "$props" | head -1 | tr ';' ' ')"
  [ "$(layout_of_source)" -eq 0 ] || modules="$BASE_MODULES_10"
  rm -rf "$dest"
  mkdir -p "$dest/src"
  for m in $modules; do
    [ "$m" != Base.Ocr ] || [ -d "$BASE_SRC/src/$m" ] || continue   # optional: a base from before OCR-01 has no Base.Ocr
    mkdir -p "$dest/src/$m"
    (cd "$BASE_SRC/src/$m" && find . -type f -not -path './bin/*' -not -path './obj/*' -not -path './AppIcons/*' -print0 | xargs -0 cp --parents -t "$dest/src/$m/")   # one cp for many files (one per file took minutes on Windows)
  done
  for id in $icons; do   # a set that the source lacks is no error here: the app's start names it
    [ ! -d "$BASE_SRC/src/Base.Web/AppIcons/$id" ] || { mkdir -p "$dest/src/Base.Web/AppIcons"; cp -r "$BASE_SRC/src/Base.Web/AppIcons/$id" "$dest/src/Base.Web/AppIcons/$id"; }
  done
  if [ -d "$BASE_SRC/ui" ] && { [ "$(layout_of_source)" -eq 0 ] || grep -qsE '\.\.[\\/]\.\.[\\/]ui[\\/]' "$dest"/src/*/*.csproj; }; then cp -r "$BASE_SRC/ui" "$dest/ui"; fi
  [ ! -d "$BASE_SRC/tools" ] || cp -r "$BASE_SRC/tools" "$dest/tools"
  [ ! -d "$BASE_SRC/build" ] || cp -r "$BASE_SRC/build" "$dest/build"   # App.props (build settings) and Packages.props (package versions): imported by an app's root files (2.0.1)
  cp "$BASE_SRC/VERSION" "$dest/VERSION"
  echo "$BASE_COMMIT" > "$dest/COMMIT"
  cp "$BASE_SRC/docs/RULES.md" "$dest/RULES.md"
  [ ! -f "$BASE_SRC/docs/RULES-INDEX.md" ] || cp "$BASE_SRC/docs/RULES-INDEX.md" "$dest/RULES-INDEX.md"   # the short lookup: threads read this, then one rule of RULES.md
  [ ! -f "$BASE_SRC/docs/LESSONS.md" ] || cp "$BASE_SRC/docs/LESSONS.md" "$dest/LESSONS.md"
  [ ! -f "$BASE_SRC/docs/GUIDE.md" ] || cp "$BASE_SRC/docs/GUIDE.md" "$dest/GUIDE.md"
  [ ! -f "$BASE_SRC/docs/GUIDE-CONTENTS.md" ] || cp "$BASE_SRC/docs/GUIDE-CONTENTS.md" "$dest/GUIDE-CONTENTS.md"
  cp "$BASE_SRC/templates/app/base-README.md" "$dest/README.md"
  write_manifest "$dest"
}

# write_manifest <base folder>: one line per file, "hash  path", sorted by path (-t: Git Bash on Windows would write "hash *./path")
write_manifest() {
  (cd "$1" && find . -type f -not -name MANIFEST -print0 | LC_ALL=C sort -z | xargs -0 sha256sum -t | sed 's#  \./#  #') > "$1/MANIFEST"
}

# I18N-01 (a key is in one module only): the text keys of an app's Texts/<lang>.txt that the app's copy of the base (<app>/base/src/*/Texts) has too, without
# '#! override' on the line above the key. Prints one line per clash: key, the app's file, the base's file (relative to the app, tab separated). The start of an
# app stops on such a key (Texts.Load); this tells earlier: after new-app.sh and sync-base.sh (a new base may add a key an app already has) and in check-app.sh.
text_clashes() {
  local app="$1" lang f key marked bf
  for lang in de en; do
    while IFS= read -r -d '' f; do
      while IFS=$'\t' read -r key marked; do
        [ "$marked" = override ] && continue
        bf="$(grep -lE "^${key//./\\.}[[:space:]]*=" "$app"/base/src/*/Texts/$lang.txt 2>/dev/null | head -1 || true)"
        [ -z "$bf" ] || printf '%s\t%s\t%s\n' "$key" "${f#"$app/"}" "${bf#"$app/"}"
      done < <(awk '/^[[:space:]]*#! override/ { m = 1; next } /^[[:space:]]*$/ { m = 0; next } /^[[:space:]]*#/ { next } /^[A-Za-z0-9_.-]+[[:space:]]*=/ { k = $0; sub(/[[:space:]]*=.*/, "", k); print k "\t" (m ? "override" : ""); m = 0 }' "$f")
    done < <(find "$app/src" -path "*/Texts/$lang.txt" -not -path '*/bin/*' -not -path '*/obj/*' -print0 2>/dev/null)
  done
}

# the warning of text_clashes for a script that goes on (new-app.sh, sync-base.sh)
warn_text_clashes() {
  local key f bf n=0
  while IFS=$'\t' read -r key f bf; do
    echo "warning: I18N-01: the text '$key' is in $f and also in $bf. The start of the app stops on it: give the app's text a new name (for example app.$key), or put '#! override' on the line above it in both languages to replace the base's text on purpose." >&2
    n=$((n + 1))
  done < <(text_clashes "$1")
  return 0
}
