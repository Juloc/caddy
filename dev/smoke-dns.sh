#!/usr/bin/env bash
# Development only: the proof by running of milestone 3 (DNS records, then DDNS), against the FAKE provider and the fake address services.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && ... up -d --build     then   dev/smoke-dns.sh
# What it proves is OUR side of the contract. Nothing here says that the real provider behaves like the fake (docs/ARCHITECTURE.md, section 9).
set -u
cd "$(dirname "$0")/.."
BASE=http://localhost:8080; FAKE=http://127.0.0.1:18053
JAR=$(dev/login.sh)
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
fake() { curl -s -X "${3:-GET}" "$FAKE/_ctl/$1" ${2:+-d "$2"}; }
zone() { fake "zone/example.com" | python3 -c 'import sys,json; print(sorted(f"{r[\"hostname\"]} {r[\"type\"]} {r[\"destination\"]}" for r in json.load(sys.stdin)))'; }
has() { fake "zone/example.com" | grep -q "$1"; }

fake reset '' POST >/dev/null
echo "== set up: a provider (the fake), a domain with a route on app.example.com"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"single\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"answer\",\"answerStatus\":200,\"answerBody\":\"x\"}" >/dev/null
rec=$(api GET /api/dns/$D/records)
echo "      records: $(echo "$rec" | field '[r["fullName"]+" "+r["type"] for r in d["records"]]')"
echo "$rec" | field 'len(d["records"])' | grep -q '^5$' && pass "the live zone is listed (the module's challenge record is hidden)" || fail "records: $rec"
echo "$rec" | python3 -c 'import sys,json; d=json.load(sys.stdin); r={x["fullName"]+x["type"]:x for x in d["records"]}; assert not r["example.comMX"]["editable"] and r["example.comA"]["editable"] and r["app.example.comA"]["carriesRoute"]; assert d["ttl"]==3600' && pass "MX is read only, a route's name is marked, the zone's TTL is shown" || fail "record flags"

echo "== preview, apply, read-back, history, undo"
CR='{"ops":[{"kind":"create","after":{"name":"blog","type":"A","destination":"192.0.2.30"}}]}'
pv=$(api POST /api/dns/$D/preview "$CR"); dg=$(echo "$pv" | field 'd["digest"]')
echo "$pv" | field 'd["changes"][0]["code"]' | grep -q dns.created && pass "preview in plain words, nothing sent yet" || fail "preview: $pv"
has blog && fail "preview changed the zone" || pass "the preview sent nothing"
ap=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$CR" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\"}")
[ "$(echo "$ap" | field 'd["result"]')" = "applied" ] && has blog && pass "applied and read back: the provider holds the record" || fail "apply: $ap"
CH=$(echo "$ap" | field 'd["changeId"]')
echo "      history: $(api GET "/api/dns/changes?domain=$D" | field '[c["kind"]+"/"+c["result"] for c in d["items"]]')"
up=$(api POST /api/dns/changes/$CH/undo-preview); [ "$(echo "$up" | field 'd["changes"][0]["code"]')" = "dns.deleted" ] && pass "undo is the reverse change set, previewed" || fail "undo preview: $up"
uu=$(api POST /api/dns/changes/$CH/undo "{\"expect\":\"$(echo "$up" | field 'd["digest"]')\"}")
[ "$(echo "$uu" | field 'd["result"]')" = "applied" ] && ! has blog && pass "undone: the record is gone again" || fail "undo: $uu"
api POST /api/dns/changes/$CH/undo-preview | grep -q not_undoable && pass "a change that was undone cannot be undone twice" || fail "double undo"

echo "== what the rules and the digest refuse"
pv=$(api POST /api/dns/$D/preview "$CR"); dg=$(echo "$pv" | field 'd["digest"]')
fake "zone/example.com" "$(fake zone/example.com | python3 -c 'import sys,json; r=json.load(sys.stdin); r.append({"hostname":"other","type":"A","destination":"192.0.2.99"}); print(json.dumps(r))')" PUT >/dev/null    # someone changes the zone elsewhere
st=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$CR" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\"}")
echo "$st" | grep -q 'dns.changed_since_preview' && pass "a zone that changed since the preview is not written to" || fail "stale digest: $st"
! has blog && pass "(and nothing was written)" || fail "wrote despite the stale digest"
bad=$(api POST /api/dns/$D/preview '{"ops":[{"kind":"create","after":{"name":"@","type":"CNAME","destination":"x.example.net"}}]}'); echo "$bad" | grep -q 'dns.cname_at_apex' && pass "a CNAME at the apex is refused" || fail "cname apex: $bad"
bad=$(api POST /api/dns/$D/preview '{"ops":[{"kind":"create","after":{"name":"web","type":"A","destination":"not-an-ip"}}]}'); echo "$bad" | grep -q 'dns.not_ipv4' && pass "a wrong address is refused" || fail "bad ip: $bad"
mx=$(echo "$rec" | field '[r for r in d["records"] if r["type"]=="MX"][0]'); 
bad=$(api POST /api/dns/$D/preview "{\"ops\":[{\"kind\":\"delete\",\"before\":{\"id\":\"5\",\"name\":\"@\",\"type\":\"MX\",\"priority\":10,\"destination\":\"mail.example.com\"}}]}"); echo "$bad" | grep -q 'dns.type_readonly' && pass "a record of a kind that is not edited cannot be changed" || fail "mx: $bad"
bad=$(api POST /api/dns/$D/preview '{"ops":[{"kind":"delete","before":{"id":"6","name":"_acme-challenge","type":"TXT","destination":"challenge-token"}}]}'); echo "$bad" | grep -q 'dns.reserved' && pass "the module's challenge record cannot be touched" || fail "acme: $bad"

echo "== a name that carries a route, the apex and the wildcard need the name typed"
DEL='{"ops":[{"kind":"delete","before":{"id":"2","name":"app","type":"A","destination":"192.0.2.20"}}]}'
pv=$(api POST /api/dns/$D/preview "$DEL"); dg=$(echo "$pv" | field 'd["digest"]')
echo "$pv" | python3 -c 'import sys,json; d=json.load(sys.stdin); assert d["confirmNames"]==["app.example.com"] and any(w["code"]=="dns.route_name" for w in d["warnings"]), d' && pass "the preview warns that a route is served there and asks for the name" || fail "route warning: $pv"
no=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$DEL" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\"}"); echo "$no" | grep -q 'dns.confirm_required' && has '"app"' && pass "without the typed name nothing is deleted" || fail "no confirm: $no"
no=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$DEL" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\",\"confirm\":[\"wrong.example.com\"]}"); echo "$no" | grep -q 'dns.confirm_required' && pass "a wrong name does not confirm" || fail "wrong confirm"
ok=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$DEL" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\",\"confirm\":[\"APP.example.com\"]}"); [ "$(echo "$ok" | field 'd["result"]')" = "applied" ] && ! has '"app"' && pass "with the name typed it is deleted and read back" || fail "confirmed delete: $ok"
APEX='{"ops":[{"kind":"update","before":{"id":"1","name":"@","type":"A","destination":"192.0.2.10"},"after":{"name":"@","type":"A","destination":"192.0.2.11"}}]}'
api POST /api/dns/$D/preview "$APEX" | grep -q '"confirmNames":\["example.com"\]' && pass "the apex needs its name typed too" || fail "apex confirm"

echo "== the provider misbehaves"
fake mode '{"mode":"partial"}' POST >/dev/null
TWO='{"ops":[{"kind":"create","after":{"name":"p1","type":"A","destination":"192.0.2.41"}},{"kind":"create","after":{"name":"p2","type":"A","destination":"192.0.2.42"}}]}'
pv=$(api POST /api/dns/$D/preview "$TWO"); dg=$(echo "$pv" | field 'd["digest"]')
pr=$(api POST /api/dns/$D/apply "{\"ops\":$(echo "$TWO" | field 'json.dumps(d["ops"])'),\"expect\":\"$dg\"}")
echo "      partial: $(echo "$pr" | field '[d["result"], d["differing"]]')"
[ "$(echo "$pr" | field 'd["result"]')" = "partial" ] && has p1 && ! has p2 && pass "a call that applied half is reported as partly applied, with what differs (never as success)" || fail "partial: $pr"
fake mode '{"mode":"ratelimit"}' POST >/dev/null
api GET /api/dns/$D/records | grep -q 'dns.rate_limited' && pass "a rate-limit answer is an error with a code, not a hang" || fail "ratelimit"
fake mode '{"mode":"expire"}' POST >/dev/null
api GET /api/dns/$D/records | grep -q 'dns.provider_error' && pass "an expired session is an error" || fail "expire"
fake mode '{"mode":"none"}' POST >/dev/null
bad=$(api PUT "/api/dns-providers/$P" '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"wrong","apiPassword":"x"}' ); api GET /api/dns/$D/records | grep -q 'dns.login_failed' && pass "a refused login is its own error" || fail "wrong key"
api PUT "/api/dns-providers/$P" '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' >/dev/null
api GET /api/dns/$D/records | grep -q '"records"' && pass "and works again with the right details" || fail "restore"

echo
if [ $fails = 0 ]; then echo "ALL OK"; else echo "$fails FAILED"; fi
exit $fails
