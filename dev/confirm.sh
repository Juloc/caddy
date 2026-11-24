#!/usr/bin/env bash
# Proves, on a throw-away Caddy built from caddy/Dockerfile, every "to confirm" of docs/ARCHITECTURE.md.
# Development only. Needs docker and the image built by dev/test-caddy.yml (caddy-caddy-test); uses its own
# container and volumes (prefix caddy-confirm) and removes them at the end.
# Usage, from the repository root:  dev/confirm.sh   (prints PASS/FAIL per claim and the facts it found)
set -u
cd "$(dirname "$0")/.."
IMG=caddy-caddy-test
C=caddy-confirm
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
note() { echo "      $*"; }
W=$(mktemp -d)

cleanup() {
  docker rm -f $C $C-curl >/dev/null 2>&1
  docker volume rm -f caddy-confirm-admin caddy-confirm-config caddy-confirm-data caddy-confirm-secrets >/dev/null 2>&1
}
init_volumes() {
  for v in admin config data secrets; do docker volume create caddy-confirm-$v >/dev/null; done
  docker run --rm -u 0 -v caddy-confirm-admin:/v/a -v caddy-confirm-config:/v/c -v caddy-confirm-data:/v/d -v caddy-confirm-secrets:/v/s alpine:3.22 \
    sh -c 'for d in a c d s; do chown 1900:1900 /v/$d; chmod 2770 /v/$d; done'
}
sock() { docker exec -i $C-curl curl -s -o /tmp/body -w '%{http_code}' --unix-socket /run/caddy-admin/admin.sock "$@" > $W/status; docker exec $C-curl cat /tmp/body; }
api() {   # api METHOD PATH [file] [extra curl args]: body on stdout, HTTP status in $W/status
  local m=$1 p=$2 f=${3:-} ; [ $# -ge 3 ] && shift 3 || shift 2
  if [ -n "$f" ] && [ "$f" != "-" ]; then sock -X "$m" -H 'Content-Type: application/json' "$@" --data-binary @- "http://localhost$p" < "$f"
  else sock -X "$m" "$@" "http://localhost$p" < /dev/null; fi
}
status() { cat $W/status; }
inner() { docker exec $C-curl curl -s -m 3 "$@"; }
canon() { python3 -c 'import json,sys; print(json.dumps(json.load(sys.stdin),sort_keys=True,separators=(",",":")))'; }
start_caddy() {
  docker rm -f $C $C-curl >/dev/null 2>&1
  docker run -d --name $C -e CADDY_ADMIN='unix//run/caddy-admin/admin.sock|0660' --sysctl net.ipv4.ip_unprivileged_port_start=0 \
    -v caddy-confirm-admin:/run/caddy-admin -v caddy-confirm-config:/config -v caddy-confirm-data:/data -v caddy-confirm-secrets:/run/caddy-ui-secrets:ro \
    --add-host fake-dns:127.0.0.1 -e PROBE_VALUE=probe-value-123 $IMG run --resume >/dev/null
  docker run -d --name $C-curl --network container:$C -v caddy-confirm-admin:/run/caddy-admin --user 1000:1900 --entrypoint sleep curlimages/curl 3600 >/dev/null
  for i in $(seq 1 30); do api GET /config/ >/dev/null 2>&1; [ "$(status)" = 200 ] && return 0; sleep 0.5; done
  return 1
}
wait_up() { for i in $(seq 1 30); do api GET /config/ >/dev/null 2>&1; [ "$(status)" = 200 ] && return 0; sleep 0.5; done; return 1; }

trap 'cleanup; rm -rf $W' EXIT
cleanup; init_volumes

echo "== A. start with CADDY_ADMIN, socket and permissions"
if start_caddy; then pass "A1 a Caddy with no config answers on the unix socket given by CADDY_ADMIN"; else fail "A1 socket not reachable"; fi
perm=$(docker run --rm -v caddy-confirm-admin:/a alpine:3.22 stat -c '%a %u:%g' /a/admin.sock)
[ "$perm" = "660 1900:1900" ] && pass "A2 socket is $perm" || fail "A2 socket is $perm (wanted 660 1900:1900)"
docker run --rm -u 1234:1234 -v caddy-confirm-admin:/run/caddy-admin curlimages/curl -s -m 3 --unix-socket /run/caddy-admin/admin.sock http://localhost/config/ >/dev/null 2>&1 \
  && fail "A3 another user can reach the socket" || pass "A3 a user outside the group cannot reach the socket"
docker run --rm -u 1000:1900 -v caddy-confirm-admin:/run/caddy-admin curlimages/curl -s -m 3 --unix-socket /run/caddy-admin/admin.sock http://localhost/config/ >/dev/null 2>&1 \
  && pass "A4 a user in group 1900 reaches the socket (group_add works)" || fail "A4 group member cannot reach the socket"

cat > $W/a.json <<'JSON'
{"admin":{"listen":"unix//run/caddy-admin/admin.sock|0660"},
 "apps":{"http":{"servers":{"canary":{"listen":["127.0.0.1:8081"],"routes":[{"handle":[{"handler":"static_response","body":"A","status_code":200}]}]}}}}}
JSON
cat > $W/b.json <<'JSON'
{"admin":{"listen":"unix//run/caddy-admin/admin.sock|0660"},
 "apps":{"http":{"servers":{"canary":{"listen":["127.0.0.1:8081"],"routes":[{"handle":[{"handler":"static_response","body":"B","status_code":200}]}]}}},
  "tls":{"automation":{"policies":[{"subjects":["x.example.com"],"issuers":[{"module":"acme","challenges":{"dns":{"provider":{"name":"netcup","customer_number":"1","api_key":"{env.MISSING_KEY}","api_password":"{env.MISSING_PASS}","endpoint":"http://fake-dns:8053/"}}}}]}]}}}}
JSON

echo "== B. load semantics"
api POST /load $W/a.json >/dev/null; [ "$(status)" = 200 ] && pass "B0 config A loaded" || fail "B0 load A: $(status)"
[ "$(inner http://127.0.0.1:8081/)" = "A" ] && pass "B0 server answers A" || fail "B0 server does not answer A"
before=$(api GET /config/ | canon)
out=$(api POST /load $W/b.json); st=$(status)
note "refused load: HTTP $st, $out"
after=$(api GET /config/ | canon)
if [ "$st" != 200 ] && [ "$before" = "$after" ] && [ "$(inner http://127.0.0.1:8081/)" = "A" ]; then
  pass "B1 a refused load (missing secret file) leaves the running config and the server untouched   <-- load-bearing"
else
  fail "B1 A REFUSED LOAD CHANGED THE RUNNING CONFIG (status $st)   <-- STOP AND REPORT"
fi
docker run --rm -u 0 -v caddy-confirm-secrets:/s alpine:3.22 sh -c 'echo k > /s/MISSING_KEY; echo p > /s/MISSING_PASS; chown 1900:1900 /s/*; chmod 440 /s/*'
api POST /load $W/b.json >/dev/null; st=$(status)
[ "$st" = 200 ] && [ "$(inner http://127.0.0.1:8081/)" = "B" ] && pass "B2 with the secret files present the same config loads (the DNS module provisions from the files)" || fail "B2 load with secrets: $st"

docker logs $C > $W/log0 2>&1; n0=$(grep -c '"msg":"config is unchanged"' $W/log0)
api POST /load $W/b.json >/dev/null; same=$(status)
docker logs $C > $W/log1 2>&1; n1=$(grep -c '"msg":"config is unchanged"' $W/log1)
docker exec -i $C-curl curl -s -o /dev/null --unix-socket /run/caddy-admin/admin.sock -X POST -H 'Content-Type: application/json' -H 'Cache-Control: must-revalidate' --data-binary @- http://localhost/load < $W/b.json
docker logs $C > $W/log2 2>&1; n2=$(grep -c '"msg":"config is unchanged"' $W/log2)
note "'config is unchanged' lines: before $n0, after an identical load (HTTP $same) $n1, after an identical load with must-revalidate $n2"
[ "$n1" -gt "$n0" ] && pass "B3 an identical load is a no-op (Caddy logs 'config is unchanged', returns 200)" || fail "B3 an identical load was not recognised as unchanged ($n0 -> $n1)"
[ "$n2" = "$n1" ] && pass "B4 'Cache-Control: must-revalidate' forces the load (no 'config is unchanged')" || fail "B4 must-revalidate did not force a load ($n1 -> $n2)"

api GET /config/ | canon > $W/live.json; canon < $W/b.json > $W/cand.json
if [ "$(cat $W/live.json)" = "$(cat $W/cand.json)" ]; then pass "B5 GET /config/ equals the canonical candidate byte for byte"
else fail "B5 GET /config/ differs from the candidate"; diff <(python3 -m json.tool --sort-keys $W/live.json) <(python3 -m json.tool --sort-keys $W/cand.json) | head -20; fi

echo "== C. --resume after a restart"
docker restart $C >/dev/null; wait_up
docker restart $C-curl >/dev/null   # the helper shares the network of the Caddy container, which is new after a restart
[ "$(api GET /config/ | canon)" = "$(cat $W/cand.json)" ] && [ "$(inner http://127.0.0.1:8081/)" = "B" ] && pass "C1 after a container restart Caddy serves the last config (autosave on the config volume)" || fail "C1 config lost after restart"
start_caddy >/dev/null
[ "$(api GET /config/ | canon)" = "$(cat $W/cand.json)" ] && pass "C2 same after the container is re-created (the volumes persist)" || fail "C2 config lost after re-creation"

echo "== D. a config without the admin block"
cat > $W/noadmin.json <<'JSON'
{"apps":{"http":{"servers":{"canary":{"listen":["127.0.0.1:8081"],"routes":[{"handle":[{"handler":"static_response","body":"N","status_code":200}]}]}}}}}
JSON
api POST /load $W/noadmin.json >/dev/null; note "load without admin block: HTTP $(status)"
api GET /config/ >/dev/null 2>&1
if [ "$(status)" = 200 ]; then pass "D1 with CADDY_ADMIN set, a load without admin block keeps the socket (the default comes from the environment); the builder includes the block anyway"
else fail "D1 a load without admin block took the admin socket away (the builder must always add it, and CADDY_ADMIN does not protect)"; fi
note "config of the admin block afterwards: $(api GET /config/admin)"
cleanup; init_volumes; start_caddy >/dev/null

echo "== E. adapter shapes (POST /adapt)"
printf 'https://route.invalid {\n\troute {\n\t}\n}\n' > $W/empty.cf
printf 'https://route.invalid {\n\troute {\n\t\theader X-Test 1\n\t\treverse_proxy upstream-a:9000\n\t}\n}\n' > $W/rp.cf
printf 'https://route.invalid {\n\troute {\n\t\trespond "x"\n\t}\n}\nhttps://other.invalid {\n\trespond "y"\n}\n' > $W/evil.cf
printf 'https://route.invalid {\n\troute {\n\t\trespond {$PROBE_VALUE}\n\t}\n}\n' > $W/env.cf
printf 'https://h.invalid {\n\troute {\n\t\tforward_auth app:8080 {\n\t\t\turi /api/gate/check?route=r1\n\t\t\theader_up X-Gate-Secret s3cret\n\t\t\tcopy_headers Remote-User\n\t\t}\n\t\trespond "ok"\n\t}\n}\n' > $W/fa.cf
printf 'https://route.invalid {\n\troute {\n\t\timport /etc/hostname\n\t}\n}\n' > $W/imp.cf
adapt() { docker exec -i $C-curl curl -s --unix-socket /run/caddy-admin/admin.sock -X POST -H 'Content-Type: text/caddyfile' --data-binary @- http://localhost/adapt < "$1"; }
for n in empty rp evil env fa imp; do adapt $W/$n.cf > $W/$n.json; done
echo "      empty wrap:"; python3 -c 'import json;print("      ",json.dumps(json.load(open("'$W/empty.json'"))["result"],separators=(",",":")))'
echo "      real wrap (header + reverse_proxy):"; python3 -c 'import json;print("      ",json.dumps(json.load(open("'$W/rp.json'"))["result"],separators=(",",":")))'
cat > $W/cmp.py <<'PY'
import json,sys
w=sys.argv[1]; name=sys.argv[2]
def load(n): return json.load(open(f"{w}/{n}.json"))["result"]
def blank(c):
    for srv in c["apps"]["http"]["servers"].values():
        for rt in srv["routes"]:
            for h in rt.get("handle",[]):
                if h.get("handler")=="subroute": h["routes"]="X"
    return c
same=json.dumps(blank(load("empty")),sort_keys=True)==json.dumps(blank(load(name)),sort_keys=True)
sys.exit(0 if same else 1)
PY
python3 $W/cmp.py $W rp && pass "E1 a real text differs from the empty wrap only inside the inner handler list" || fail "E1 envelope of a normal text differs outside the handler list"
python3 $W/cmp.py $W evil && fail "E2 an escaping text (second site) is not detected by the comparison" || pass "E2 an escaping text (second site) differs from the empty wrap outside the handler list: rejected by comparison"
if grep -q 'probe-value-123' $W/env.json; then pass "E3 {\$NAME} in a text is replaced by the proxy's environment while adapting (so the text must be refused before /adapt)"; else fail "E3 {\$NAME} was not replaced: $(head -c 200 $W/env.json)"; fi
if grep -q 'wide' $W/imp.json && false; then :; fi
grep -q '"error"' $W/imp.json && note "import of a file inside the container is attempted by the adapter (error text: $(head -c 160 $W/imp.json))"

echo "      import of a file adapts to:"; head -c 300 $W/imp.json | sed 's/^/      /'; echo
echo "      forward_auth adapts to (routes):"; python3 -c 'import json;d=json.load(open("'$W/fa.json'"));print("      ",json.dumps(list(d["result"]["apps"]["http"]["servers"].values())[0]["routes"],separators=(",",":")))'

echo "== F. names under a wildcard and skip_certificates (internal issuer)"
mk() { cat > $1 <<JSON
{"admin":{"listen":"unix//run/caddy-admin/admin.sock|0660"},
 "apps":{"http":{"servers":{"main":{"listen":[":443"],$2
   "routes":[{"match":[{"host":["app.example.com"]}],"handle":[{"handler":"static_response","body":"app"}],"terminal":true}]}}},
  "tls":{"certificates":{"automate":["*.example.com","example.com"]},"automation":{"policies":[{"issuers":[{"module":"internal"}]}]}}}}
JSON
}
mk $W/f1.json ""; mk $W/f2.json '"automatic_https":{"skip_certificates":["app.example.com"]},'
api POST /load $W/f1.json >/dev/null; note "load without skip: HTTP $(status)"; sleep 5
docker logs $C 2>&1 | grep -o '"identifier":"[^"]*"' | sort | uniq -c | sed 's/^/      without skip_certificates: /'
docker logs $C 2>&1 | grep -q '"identifier":"app.example.com"' && withskip_needed=1 || withskip_needed=0
cleanup; init_volumes; start_caddy >/dev/null
api POST /load $W/f2.json >/dev/null; note "load with skip_certificates: HTTP $(status)"; sleep 5
docker logs $C 2>&1 | grep -o '"identifier":"[^"]*"' | sort | uniq -c | sed 's/^/      with skip_certificates: /'
if docker logs $C 2>&1 | grep -q '"identifier":"app.example.com"'; then fail "F2 skip_certificates did not stop a certificate for app.example.com"; else pass "F2 with skip_certificates a covered name gets no certificate of its own"; fi
[ $withskip_needed = 1 ] && note "without it Caddy DID order one: skip_certificates is needed" || note "without it Caddy did NOT order one: skip_certificates is not needed on this version"

echo "== G. placeholders in a fixed answer"
cat > $W/g.json <<'JSON'
{"admin":{"listen":"unix//run/caddy-admin/admin.sock|0660"},
 "apps":{"http":{"servers":{"canary":{"listen":["127.0.0.1:8081"],"routes":[
  {"match":[{"path":["/raw"]}],"handle":[{"handler":"static_response","body":"{env.PROBE_VALUE}"}]},
  {"match":[{"path":["/esc"]}],"handle":[{"handler":"static_response","body":"\\{env.PROBE_VALUE}"}]},
  {"match":[{"path":["/loc"]}],"handle":[{"handler":"static_response","status_code":302,"headers":{"Location":["https://example.net\\{env.PROBE_VALUE}{http.request.uri}"]}}]}]}}}}}
JSON
api POST /load $W/g.json >/dev/null; note "load: HTTP $(status)"
raw=$(inner http://127.0.0.1:8081/raw); esc=$(inner http://127.0.0.1:8081/esc); loc=$(inner -D - -o /dev/null "http://127.0.0.1:8081/loc?a=1" | grep -i '^location' | tr -d '\r')
note "unescaped body gives: $raw   escaped body gives: $esc   Location gives: $loc"
[ "$raw" = "probe-value-123" ] && pass "G1 an unescaped placeholder in a body is replaced (so stored text must be escaped)" || fail "G1 unescaped body gave '$raw'"
[ "$esc" = '{env.PROBE_VALUE}' ] && pass "G2 a backslash before the brace keeps it literal (the builder escapes every brace)" || fail "G2 escaped body gave '$esc'"
echo "$loc" | grep -q 'probe-value' && fail "G3 Location replaced an escaped placeholder" || pass "G3 an escaped brace in a Location header stays literal; {http.request.uri} still works"

echo "== H. the gate's building blocks (milestone 2)"
docker run --rm -u 0 -v caddy-confirm-secrets:/s alpine:3.22 sh -c 'printf "file-secret-value" > /s/GATE_PROBE; chown 1900:1900 /s/GATE_PROBE; chmod 440 /s/GATE_PROBE'
cat > $W/h.json <<'JSON'
{"admin":{"listen":"unix//run/caddy-admin/admin.sock|0660"},
 "apps":{"http":{"servers":{"canary":{"listen":["127.0.0.1:8081"],"routes":[
  {"match":[{"path":["/secret"]}],"handle":[{"handler":"static_response","headers":{"X-From-File":["{file./run/caddy-ui-secrets/GATE_PROBE}"]},"body":"x"}]},
  {"match":[{"path":["/cookie"]}],"handle":[
     {"handler":"headers","request":{"replace":{"Cookie":[{"search_regexp":"(?:^|;\\s*)__Host-gate(?:-nonce)?=[^;]*","replace":""}]}}},
     {"handler":"static_response","body":"[{http.request.header.Cookie}]"}]},
  {"match":[{"path":["/strip"]}],"handle":[
     {"handler":"headers","request":{"delete":["Remote-User","X-Gate-Secret"]}},
     {"handler":"static_response","body":"[{http.request.header.Remote-User}|{http.request.header.X-Gate-Secret}]"}]}]}}}}}
JSON
api POST /load $W/h.json >/dev/null; note "load: HTTP $(status)"
v=$(inner -sD - -o /dev/null http://127.0.0.1:8081/secret | tr -d '\r' | grep -i '^x-from-file' | cut -d' ' -f2-)
[ "$v" = "file-secret-value" ] && pass "H1 {file./path} reads a file of the secret volume into a header at request time" || fail "H1 file placeholder gave '$v'"
c=$(inner -H 'Cookie: a=1; __Host-gate=SECRETTOKEN; b=2; __Host-gate-nonce=NNN' http://127.0.0.1:8081/cookie)
echo "$c" | grep -q "SECRETTOKEN\|NNN" && fail "H2 the gate cookies were not removed: $c" || pass "H2 a search/replace on Cookie removes the gate's cookies and keeps the others: $c"
s=$(inner -H 'Remote-User: forged' -H 'X-Gate-Secret: forged' http://127.0.0.1:8081/strip)
[ "$s" = "[|]" ] && pass "H3 a client-sent Remote-User and X-Gate-Secret can be deleted before any handler" || fail "H3 headers not stripped: $s"

echo
if [ $fails = 0 ]; then echo "ALL CONFIRMED"; else echo "$fails CLAIM(S) NOT CONFIRMED"; fi
exit $fails
