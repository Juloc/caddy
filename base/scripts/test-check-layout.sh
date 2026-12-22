#!/usr/bin/env bash
# Proves the layout warnings of check-app.sh (SVC-01, decision 330 D): a made-up app with each layout fault gets a warning that names the file and the rule,
# the app is NOT failed (exit code 0), and a fresh app (the start app's layout) gets none. No build, no Docker: a few seconds.
#
#   scripts/test-check-layout.sh
#
# Last line: "layout check: green" or "layout check: red (what failed)". With base 1.2 the warnings become findings and this test changes with them.
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failed=()
check() { local name="$1"; shift; if "$@"; then printf '  ok   %s\n' "$name"; else printf '  FAIL %s\n' "$name"; failed+=("$name"); fi; }
app="$tmp/lay-app"
"$src/scripts/new-app.sh" lay-app "$app" --head >/dev/null 2>&1 || { echo "layout check: red (new-app.sh failed)"; exit 1; }
run() { "$src/scripts/check-app.sh" "$app" --head > "$tmp/out" 2>&1; echo $? > "$tmp/code"; }
has() { grep -qE -- "$1" "$tmp/out"; }

echo "a fresh app"
run
check "has no layout warning" bash -c '! grep -q "WARN" "$1"' _ "$tmp/out"
check "exit code 0" grep -qx 0 "$tmp/code"

echo "the Compose file: one marked sidecar (OPS-01, OPS-02)"
orig="$tmp/compose.orig"; cp "$app/docker-compose.yml" "$orig"
sidecar='  tool:                             # sidecar: an outside program the app cannot carry
    build: ./tool
    read_only: true
    tmpfs:
      - /tmp
    cap_drop:
      - ALL
    security_opt:
      - no-new-privileges:true
    group_add: ["10002"]
    volumes:
      - tool_home:/var/tool
'
compose_with() { { sed '/^volumes:/,$d' "$orig"; printf '%s\n\nvolumes:\n  data:\n  db:\n%s' "$1" "$2"; } > "$app/docker-compose.yml"; }     # $1 the sidecar service text, $2 the extra top-level volumes
compose_with "$sidecar" "  tool_home:
"
run
check "a good sidecar passes" bash -c '! grep -E "OPS-0[12]" "$1" && grep -qx 0 "$2"' _ "$tmp/out" "$tmp/code"
compose_with "${sidecar}    ports:
      - \"127.0.0.1:9000:9000\"
" "  tool_home:
"
run
check "a sidecar with a published port fails" has "OPS-01 .*sidecar tool publishes a port"
compose_with "${sidecar}
  tool2:                            # sidecar: a second one
    build: ./tool2
" "  tool_home:
"
run
check "a second sidecar fails" has "OPS-02 .*2 sidecars"
compose_with "$(printf '%s' "$sidecar" | sed 's/ *# sidecar:.*//')" "  tool_home:
"
run
check "hardening keys without the mark fail" has "OPS-02 .*read_only on tool"
check "a volume of an unmarked service fails" has "OPS-01 .*volume tool_home"
cp "$orig" "$app/docker-compose.yml"
sed -i 's|^      - data:/data|      - data:/data\n    read_only: true|' "$app/docker-compose.yml"
run
check "hardening keys on the app itself fail" has "OPS-02 .*read_only on app"
cp "$orig" "$app/docker-compose.yml"
# the app joins the sidecar's socket group (OPS-01, OPS-02: one group_add on the app, named in the sidecar's mark)
app_group() { sed "s|^      - data:/data|      - data:/data\n    group_add: $1|" "$orig"; }       # $1 the group_add value
app_compose() { { app_group "$1" | sed '/^volumes:/,$d'; printf '%s\n\nvolumes:\n  data:\n  db:\n%s' "$2" "  tool_home:
"; } > "$app/docker-compose.yml"; }                                                           # $2 the sidecar service text
named="$(printf '%s' "$sidecar" | sed 's|# sidecar: .*$|&; app joins group 10002|')"
app_compose '["10002"]' "$named"
run
check "the app's group_add named by the mark passes" bash -c '! grep -E "OPS-0[12]" "$1" && grep -qx 0 "$2"' _ "$tmp/out" "$tmp/code"
app_compose '["10002"]' "$sidecar"
run
check "the app's group_add not named by the mark fails" has "OPS-02 .*group_add on app"
app_compose '["10003"]' "$named"
run
check "the app's group_add with another group than the mark names fails" has "OPS-02 .*group_add on app"
app_compose '["10002", "10003"]' "$named"
run
check "the app's group_add with two groups fails" has "OPS-02 .*group_add on app"
app_compose '["10002"]' "$named"
sed -i 's|^    group_add: \["10002"\]|&\n    read_only: true|' "$app/docker-compose.yml"
run
check "a second hardening key on the app still fails" has "OPS-02 .*read_only on app"
cp "$orig" "$app/docker-compose.yml"
# the app holds the machine's Docker socket (OPS-02, "# docker: <reason>" inside its service): one group_add with the machine's docker gid, a number
docker_app() { sed "s|^    build: \.|&\n$1|; s|^      - data:/data|&\n$2|" "$orig"; }      # $1 the mark line(s), $2 the group_add lines
mark='    # docker: the app starts and stops containers through the socket'
dock() { docker_app "$1" "$2" > "$app/docker-compose.yml"; run; }
dock "$mark" '    group_add: ["998"]'
check "a marked app with one numeric group_add passes" bash -c '! grep -E "OPS-0[12]" "$1" && grep -qx 0 "$2"' _ "$tmp/out" "$tmp/code"
dock "$mark" '    group_add:\n      - 998'
check "the list form of one numeric group passes" bash -c '! grep -E "OPS-0[12]" "$1" && grep -qx 0 "$2"' _ "$tmp/out" "$tmp/code"
dock "" '    group_add: ["998"]'
check "an unmarked app with a group_add fails" has "OPS-02 .*group_add on app"
dock "$mark" '    group_add: ["998", "999"]'
check "a marked app with two groups fails" has "OPS-02 .*group_add on app"
dock "$mark" '    group_add: ["docker"]'
check "a marked app with a group name (not a number) fails" has "OPS-02 .*group_add on app.*number"
dock "$mark\n    # docker: and again" '    group_add: ["998"]'
check "two marks fail" has "OPS-02 .*more than one # docker:"
dock '    # docker:' '    group_add: ["998"]'
check "a mark without a reason fails" has "OPS-02 .*# docker: .*reason"
dock "$mark" '    group_add: ["998"]\n    read_only: true'
check "a marked app still may not carry another hardening key" has "OPS-02 .*read_only on app"
cp "$orig" "$app/docker-compose.yml"

echo "an app with each fault"
p="$app/src/LayApp"
mkdir -p "$p/Stuff" "$p/Workers" "$p/Integrations"
echo "// x" > "$p/Stuff/A.cs"
for i in 1 2 3 4 5 6 7 8 9; do echo "namespace LayApp; public sealed class P$i {}" > "$p/Pages/P$i.cs"; done
rm -rf "$p/Pages/Items"
echo "namespace LayApp; public sealed class Caller { System.Net.Http.HttpClient C = new(); }" > "$p/Service/Caller.cs"
echo "namespace LayApp; public sealed class Job : Microsoft.Extensions.Hosting.BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken t) => System.Threading.Tasks.Task.CompletedTask; }" > "$p/Service/Job.cs"
# the right places are not warned about
echo "namespace LayApp; public sealed class Ok { System.Net.Http.HttpClient C = new(); }" > "$p/Integrations/Ok.cs"
echo "namespace LayApp; public sealed class OkJob : Microsoft.Extensions.Hosting.BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken t) => System.Threading.Tasks.Task.CompletedTask; }" > "$p/Workers/OkJob.cs"
# a vendored library (decision 420) is a layer folder of its own and its script is not the app's: no SEC-05 for it (decision 435)
mkdir -p "$p/Vendor/lib"; echo 'document.body.innerHTML = "<b>x</b>";' > "$p/Vendor/lib/lib.min.js"
run
check "an unknown top folder is named" has 'WARN SVC-01 .*LayApp/Stuff/ is not a layer folder'
check "a layer with too many files and no topic folder is named" has 'WARN SVC-01 .*LayApp/Pages/ holds 9 files'
check "an HTTP client outside Integrations/ is named with its file" has 'WARN SVC-01 .*Service/Caller\.cs uses an HTTP client'
check "a background job outside Workers/ is named with its file" has 'WARN SVC-01 .*Service/Job\.cs is a background job'
check "Integrations/ and Workers/ are not warned about" bash -c '! grep -E "Integrations/Ok|Workers/OkJob" "$1" | grep -q WARN' _ "$tmp/out"
check "Vendor/ is neither warned about nor a SEC-05 finding" bash -c '! grep -qE "Vendor/( is|lib)" "$1"' _ "$tmp/out"
check "the warnings say they become findings with base 1.2" has 'base 1\.2'
check "the app is not failed (exit code 0)" grep -qx 0 "$tmp/code"

echo "the marks of the services (TOOL-01)"
cat > "$p/Service/Marks.cs" <<'EOS'
namespace LayApp;
public sealed class Unmarked : Service<None, bool> { public override ServiceInfo Info => new(Op.Read, "a.read"); }
[Tool, NoTool("x")]
public sealed class TwoMarks : Service<None, bool> { public override ServiceInfo Info => new(Op.Read, "a.read"); }
[Tool(Main = true)]
public sealed class GoodTool : Service<None, bool> { public override ServiceInfo Info => new(Op.Read, "a.read"); }
[NoTool("a page form")]
public sealed class GoodNoTool : Service<None, bool> { public override ServiceInfo Info => new(Op.Read, "a.read"); }
public sealed class OpenDoor : Service<None, bool> { public override ServiceInfo Info => ServiceInfo.Public(Op.Read); }
EOS
run
check "a service with no mark is named with its file" has 'WARN TOOL-01 .*Service/Marks\.cs: Unmarked has neither'
check "a service with both marks is named" has 'WARN TOOL-01 .*TwoMarks has both'
check "a marked service and a public one are not named" bash -c '! grep -E "GoodTool|GoodNoTool|OpenDoor" "$1" | grep -q WARN' _ "$tmp/out"
check "the app is not failed (exit code 0)" grep -qx 0 "$tmp/code"
for i in $(seq 1 16); do printf 'namespace LayApp;\n[Tool(Main = true)]\npublic sealed class Main%s : Service<None, bool> { public override ServiceInfo Info => new(Op.Read, "a.read"); }\n' "$i" > "$p/Service/Main$i.cs"; done
run
check "more than 15 main tools are warned about" has 'WARN TOOL-01 .*marks [0-9]+ services'
rm -f "$p"/Service/Main*.cs "$p/Service/Marks.cs"

echo "a hard rule still fails"
printf 'namespace LayApp; public sealed class Bad { string S = "select 1"; }\n' > "$p/Pages/Bad.cs"
run
check "SQL in Pages/ is a finding and exits 1" bash -c 'grep -q "PAGE-02" "$1" && grep -qx 1 "$2"' _ "$tmp/out" "$tmp/code"

echo "a text the base has too (I18N-01)"
printf '\nerr.failed = own\n' | tee -a "$p/Texts/de.txt" >> "$p/Texts/en.txt"
w="$(bash -c 'source "$1/scripts/lib.sh"; warn_text_clashes "$2"' _ "$src" "$app" 2>&1)"
check "the warning names the key and both files" bash -c 'grep -q "warning: I18N-01.*err.failed.*Texts/de.txt.*base/src/Base.Ui/Texts/de.txt" <<< "$1"' _ "$w"
run
check "check-app.sh names it as a finding" has "I18N-01 .*err\.failed"
printf '\n' >> "$p/Texts/de.txt"
sed -i 's/^err\.failed = own$/#! override\nerr.failed = own/' "$p/Texts/de.txt" "$p/Texts/en.txt"
check "'#! override' silences the warning" bash -c '[ -z "$(source "$1/scripts/lib.sh"; text_clashes "$2")" ]' _ "$src" "$app"

echo
if [ ${#failed[@]} -eq 0 ]; then echo "layout check: green"; else echo "layout check: red (${failed[*]})"; exit 1; fi
