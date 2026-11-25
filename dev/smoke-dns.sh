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

echo "== test connection and test writing"
tc=$(api POST /api/dns-providers/$P/test); echo "      $(echo "$tc" | field '[d["ok"], d["domains"]]')"
[ "$(echo "$tc" | field 'd["ok"]')" = "True" ] && [ "$(echo "$tc" | field 'd["domains"][0]["domain"]')" = "example.com" ] && pass "test connection: the login works and the domain is a readable zone of the account" || fail "test connection: $tc"
nc=$(api POST /api/dns-providers/$P/test-write "{\"domainId\":\"$D\"}"); echo "$nc" | grep -q 'dns.confirm_required' && pass "test writing without confirm is refused by the server" || fail "test write without confirm: $nc"
BEFORE=$(zone); tw=$(api POST /api/dns-providers/$P/test-write "{\"domainId\":\"$D\",\"confirm\":true}")
[ "$(echo "$tw" | field 'd["ok"]')" = "True" ] && [ "$(zone)" = "$BEFORE" ] && pass "test writing made a record, read it back, deleted it, and the zone is as it was ($(echo "$tw" | field 'd["steps"]'))" || fail "test write: $tw"
fake "zone/example.com" "$(fake zone/example.com | python3 -c 'import sys,json; r=json.load(sys.stdin); r.append({"hostname":"_caddy-write-test","type":"TXT","destination":"somebody-elses"}); print(json.dumps(r))')" POST >/dev/null
tw=$(api POST /api/dns-providers/$P/test-write "{\"domainId\":\"$D\",\"confirm\":true}"); echo "$tw" | grep -q 'dns.write_test_exists' && has somebody-elses && pass "test writing refuses when a record of that name exists, and leaves it alone" || fail "write test exists: $tw"
fake reset '' POST >/dev/null
fake mode '{"mode":"partial"}' POST >/dev/null; fake mode '{"mode":"none"}' POST >/dev/null

echo "== DDNS: two fake address services, the job, its states (this part waits for the minute intervals)"
fake reset '' POST >/dev/null
api PUT /api/instance-settings/ddns.servicesV4 '{"value":["http://fake-dns:8053/ipa","http://fake-dns-b:8053/ipb"]}' >/dev/null
fake ip '{"A":"198.51.100.7","B":"198.51.100.7"}' POST >/dev/null
waitfor() { local i; for i in $(seq 1 "$2"); do eval "$1" && return 0; sleep 1; done; return 1; }
job() { api GET /api/ddns-jobs | python3 -c "import sys,json; j=[x for x in json.load(sys.stdin)['items'] if x['name']=='$1'][0]; print(j['$2'])"; }
bad=$(api POST /api/ddns-jobs '{"domainId":"'$D'","name":"home","recordType":"A","intervalSeconds":60}'); echo "$bad" | grep -q 'ddns.confirm_required' && pass "a job is not made without confirming its first run" || fail "no confirm: $bad"
for n in '*' '_acme-challenge' 'a b'; do api POST /api/ddns-jobs/preview "{\"domainId\":\"$D\",\"name\":\"$n\",\"recordType\":\"A\"}" | grep -q '"error"' || fail "job name '$n' accepted"; done; pass "a wildcard, the module's name and a bad name are refused"
pvj=$(api POST /api/ddns-jobs/preview '{"domainId":"'$D'","name":"home","recordType":"A"}'); [ "$(echo "$pvj" | field 'd["action"]')" = "create" ] && pass "the first run is previewed: it would create the record with the address both services give" || fail "job preview: $pvj"
has home && fail "the preview wrote" || pass "(the preview wrote nothing)"
api POST /api/ddns-jobs '{"domainId":"'$D'","name":"home","recordType":"A","intervalSeconds":60,"confirm":true}' >/dev/null
waitfor "has home" 30 && pass "the job ran at once and created the record (read back)" || fail "job did not run"
[ "$(job home state)" = "ok" ] && [ "$(job home lastValue)" = "198.51.100.7" ] && pass "state ok, last value kept" || fail "job state"
api GET "/api/dns/changes?domain=$D" | grep -q '"kind":"ddns"' && pass "the write is in the history, by ddns" || fail "history"
HID=$(fake zone/example.com | field '[r["id"] for r in d if r["hostname"]=="home"][0]')
api POST /api/dns/$D/preview "{\"ops\":[{\"kind\":\"delete\",\"before\":{\"id\":\"$HID\",\"name\":\"home\",\"type\":\"A\",\"destination\":\"198.51.100.7\"}}]}" | grep -q 'dns.owned_by_job' && pass "a record a job keeps cannot be changed by hand" || fail "owned by job"
api POST /api/ddns-jobs '{"domainId":"'$D'","name":"app","recordType":"A","intervalSeconds":60,"confirm":true}' >/dev/null
waitfor "[ \"\$(job app state)\" = changed_elsewhere ]" 30 && pass "a record with somebody else's value is not overwritten: the job stops with changed_elsewhere" || fail "foreign value: $(job app state)"
fake zone/example.com | grep -q '192.0.2.20' && pass "(the foreign value is still there)" || fail "foreign value overwritten"
APPJ=$(api GET /api/ddns-jobs | field '[x["id"] for x in d["items"] if x["name"]=="app"][0]')
api PUT /api/ddns-jobs/$APPJ '{"intervalSeconds":60,"enabled":true,"keepOnMyAddress":true,"confirm":true}' >/dev/null; api POST /api/ddns-jobs/$APPJ/resume >/dev/null
waitfor "fake zone/example.com | grep -q 198.51.100.7.*app\|app.*198.51.100.7" 30; waitfor "[ \"\$(job app lastValue)\" = 198.51.100.7 ]" 30 && pass "with 'keep this name on my address' and a resume the job takes the record over" || fail "keep: $(job app state) $(job app lastValue)"
echo "      the next minute: two services that disagree, then a steady address (the provider must not be asked)"
fake ip '{"A":"198.51.100.7","B":"198.51.100.8"}' POST >/dev/null
waitfor "[ \"\$(job home state)\" = uncertain ]" 90 && pass "services that disagree: the job is uncertain and changes nothing" || fail "uncertain: $(job home state)"
fake zone/example.com | grep -q '198.51.100.8' && fail "wrote an uncertain address" || pass "(nothing was written)"
fake ip '{"A":"198.51.100.7","B":"198.51.100.7"}' POST >/dev/null
waitfor "[ \"\$(job home state)\" = ok ]" 90 && pass "and it recovers by itself when they agree" || fail "recover"
L1=$(fake stats | field 'd.get("infoDnsRecords",0)'); sleep 70; L2=$(fake stats | field 'd.get("infoDnsRecords",0)')
[ "$L1" = "$L2" ] && pass "a steady address costs no call to the provider ($L2 reads before and after a full interval)" || fail "provider asked while steady ($L1 -> $L2)"
echo "      a new address: seen once, then twice a minute later, then written"
fake ip '{"A":"198.51.100.9","B":"198.51.100.9"}' POST >/dev/null
waitfor "[ \"\$(api GET /api/ddns-jobs | field '[x[\"stateDetail\"] for x in d[\"items\"] if x[\"name\"]==\"home\"][0]')\" = 'seen 198.51.100.9' ]" 90 && fake zone/example.com | grep -q '198.51.100.9' && fail "written at the first sight" || pass "the first sight is not written"
waitfor "fake zone/example.com | grep -q '\"198.51.100.9\"'" 150 && pass "the second sight, a minute later, is written and read back" || fail "never written: $(job home state)"

echo
if [ $fails = 0 ]; then echo "ALL OK"; else echo "$fails FAILED"; fi
exit $fails
