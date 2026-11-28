#!/usr/bin/env bash
# Development only: the first real run against the test Caddy (TEST-02, step by step; see docs/ARCHITECTURE.md, "How it is verified by running").
# Needs the test stack up:  docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build
# Everything is made up (example.com, a fake DNS provider, a stub upstream). Prints PASS/FAIL per claim.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh)
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
via_proxy() { curl -sk --resolve "$1:18443:127.0.0.1" "https://$1:18443$2" "${@:3}"; }

echo "== settings, provider, domain, routes"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"wildcard\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
[ -n "$P" ] && [ -n "$D" ] && pass "provider and domain created" || fail "provider/domain"
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"old\",\"kind\":\"redirect\",\"redirectTarget\":\"https://example.net{uri}\",\"redirectPermanent\":true}" >/dev/null
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"hello\",\"kind\":\"answer\",\"answerStatus\":200,\"answerBody\":\"hello {env.HOME}\"}" >/dev/null
bad=$(api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"BAD x\",\"kind\":\"proxy\",\"upstreamHost\":\"unix//run/x.sock\",\"upstreamPort\":0}")
echo "$bad" | grep -q '"label":"invalid"' && echo "$bad" | grep -q '"upstreamHost":"invalid"' && pass "a wrong route is refused with every wrong field at once" || fail "validation: $bad"

echo "== preview and apply"
pv=$(api POST /api/proxy/preview)
echo "      changes: $(echo "$pv" | field '[c["code"]+" "+c["subject"] for c in d["changes"]]')"
echo "      warnings: $(echo "$pv" | field '[w["code"]+" "+w["subject"] for w in d["warnings"]]')"
digest=$(echo "$pv" | field 'd["digest"]')
r=$(api POST /api/proxy/apply "{\"expect\":\"$digest\"}")
echo "      outcome: $(echo "$r" | field 'd["state"]') steps: $(echo "$r" | field '[s["name"]+":"+s["state"] for s in d["steps"]]')"
[ "$(echo "$r" | field 'd["state"]')" = "applied" ] && pass "applied" || { fail "apply: $r"; docker compose logs caddy-test --tail 5 | cut -c1-300; }
via_proxy app.example.com /x | grep -q '^stub host=app.example.com' && pass "app.example.com is answered by the stub upstream through the proxy" || fail "proxy route: $(via_proxy app.example.com /x)"
loc=$(via_proxy old.example.com /a/b -o /dev/null -D - | grep -i '^location' | tr -d '\r')
[ "$loc" = "location: https://example.net/a/b" ] || [ "$loc" = "Location: https://example.net/a/b" ] && pass "old.example.com redirects with its Location" || fail "redirect: $loc"
[ "$(via_proxy hello.example.com /)" = 'hello {env.HOME}' ] && pass "the fixed answer is literal (a brace in the stored text cannot ask for a placeholder)" || fail "answer: $(via_proxy hello.example.com /)"
[ "$(via_proxy nobody.example.com / -o /dev/null -w '%{http_code}')" = "404" ] && pass "a host nobody owns answers 404" || fail "404 route"
st=$(api GET /api/proxy/status); echo "      status: $st"
[ "$(echo "$st" | field 'd["pendingChanges"]')" = "0" ] && pass "no pending changes after the apply" || fail "pending after apply"

echo "== the secret files, the access log"
docker compose exec -T caddy-test sh -c 'ls -ln /run/caddy/secrets' | sed 's/^/      /'
sleep 1; via_proxy app.example.com / -H 'Cookie: session=SHOULD-NOT-BE-LOGGED' >/dev/null; sleep 1
docker compose exec -T caddy-test sh -c 'tail -n 2 /run/caddy/logs/access.json' | sed 's/^/      log: /' | cut -c1-260
docker compose exec -T caddy-test sh -c 'grep -c SHOULD-NOT-BE-LOGGED /run/caddy/logs/access.json' | grep -q '^0' && pass "the cookie never reaches the access log" || fail "cookie in log"

echo "== the stored secret goes with its address"
sc=$(api PUT "/api/dns-providers/$P" '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/other","apiKey":"","apiPassword":""}')
echo "$sc" | grep -q 'provider.secret_again' && pass "a changed endpoint without both secrets is refused" || fail "endpoint change kept the secret: $sc"
cn=$(api PUT "/api/dns-providers/$P" '{"label":"fake","customerNumber":"{env.HOME}","endpoint":"http://fake-dns:8053/","apiKey":"","apiPassword":""}')
echo "$cn" | grep -q '"customerNumber":"invalid"' && pass "a customer number that is not digits is refused" || fail "customer number: $cn"
echo "== a change, apply, back to the first revision"
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"two\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-b\",\"upstreamPort\":9000}" >/dev/null
r2=$(api POST /api/proxy/apply '{}')
[ "$(echo "$r2" | field 'd["state"]')" = "applied" ] && pass "second apply" || fail "second apply: $r2"
via_proxy two.example.com / | grep -q '^stub' && pass "two.example.com answers" || fail "two.example.com"
first=$(api GET /api/revisions | field 'd["items"][-1]["id"]')
bpv=$(api POST "/api/revisions/$first/preview" '{}')
bdigest=$(echo "$bpv" | field 'd["digest"]')
[ -n "$bdigest" ] && pass "back to a revision shows the preview first ($(echo "$bpv" | field 'len(d["changes"])') changes)" || fail "back-to preview: $bpv"
rb=$(api POST "/api/revisions/$first/back-to" "{\"expect\":\"$bdigest\"}")
[ "$(echo "$rb" | field 'd["state"]')" = "applied" ] && pass "back to the first revision applied as a new revision" || fail "back-to: $rb"
[ "$(via_proxy two.example.com / -o /dev/null -w '%{http_code}')" = "404" ] && pass "the proxy follows: two.example.com is gone again" || fail "back-to did not change the proxy"
[ "$(api GET '/api/routes' | field 'len(d["items"])')" = "3" ] && pass "the data follows too (3 routes)" || fail "data after back-to"
echo "      history: $(api GET /api/revisions | field '[r["kind"]+"/"+r["state"] for r in d["items"]]')"

echo "== break it: a verify that fails rolls back by itself"
before=$(via_proxy app.example.com / | head -c 40)
live_before=$(api GET /api/proxy/status | field 'd["liveRevisionId"]')
H=$(api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"health\",\"kind\":\"answer\",\"answerStatus\":503,\"answerBody\":\"down\"}" | field 'd["id"]')
api PUT /api/instance-settings/proxy.canaryHost '{"value":"health.example.com"}' >/dev/null    # the app's own host is the canary, and it answers 503 in the new configuration
r4=$(api POST /api/proxy/apply '{}')
echo "      outcome: $(echo "$r4" | field 'd["state"]') / $(echo "$r4" | field 'd["errorCode"]') / $(echo "$r4" | field 'd.get("detail")')"
[ "$(echo "$r4" | field 'd["state"]')" = "rolledBack" ] && pass "rolled back by itself, the message names the reason" || fail "rollback: $r4"
[ "$(via_proxy app.example.com / | head -c 40)" = "$before" ] && [ "$(via_proxy health.example.com / -o /dev/null -w '%{http_code}')" = "404" ] && pass "the proxy runs exactly what it ran before" || fail "proxy after rollback"
api DELETE "/api/routes/$H" >/dev/null; api DELETE /api/instance-settings/proxy.canaryHost >/dev/null

echo "== break it: Caddy refuses the load (a module cannot read its secret file)"
api PUT /api/instance-settings/acme.directory '{"value":"http://fake-dns:8053/directory"}' >/dev/null    # a harmless local address instead of an authority
api PUT /api/instance-settings/acme.issuer '{"value":"acme"}' >/dev/null
r5=$(api POST /api/proxy/apply '{}')
echo "      outcome: $(echo "$r5" | field 'd["state"]'), pending certificates: $(echo "$r5" | field 'd["pendingHosts"]')"
[ "$(echo "$r5" | field 'd["state"]')" = "applied" ] && [ "$(echo "$r5" | field 'len(d["pendingHosts"])')" -gt 0 ] && pass "the DNS module provisioned from the secret files; routes whose certificate cannot be issued yet are 'pending', not an error" || fail "acme mode: $r5"
live_after5=$(api GET /api/proxy/status | field 'd["liveRevisionId"]')
api PUT /api/instance-settings/proxy.secretDirectory '{"value":"/tmp/elsewhere"}' >/dev/null
docker compose exec -T -u 0 caddy-test sh -c 'rm -f /run/caddy/secrets/DNSP_*' 2>/dev/null || docker run --rm -u 0 -v caddy_shared:/s alpine sh -c 'rm -f /s/secrets/DNSP_*'
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"three\",\"kind\":\"answer\",\"answerStatus\":200,\"answerBody\":\"three\"}" >/dev/null
r6=$(api POST /api/proxy/apply '{}')
echo "      outcome: $(echo "$r6" | field 'd["state"]'): $(echo "$r6" | field 'd.get("detail")' | cut -c1-200)"
[ "$(echo "$r6" | field 'd["state"]')" = "rejected" ] && pass "not applied: Caddy said what was wrong, nothing changed" || fail "refused load: $r6"
st6=$(api GET /api/proxy/status)
[ "$(echo "$st6" | field 'd["liveRevisionId"]')" = "$live_after5" ] && [ "$(echo "$st6" | field 'd["drift"]')" = "False" ] && pass "Caddy still runs exactly the recorded configuration (no drift)" || fail "proxy changed after a refused load: $st6"
api DELETE /api/instance-settings/proxy.secretDirectory >/dev/null
r7=$(api POST /api/proxy/apply '{}')
[ "$(echo "$r7" | field 'd["state"]')" = "applied" ] && pass "with the files back, the same change applies" || fail "after fixing: $r7"
docker compose exec -T caddy-test sh -c 'ls -ln /run/caddy/secrets' | sed 's/^/      /'
api PUT "/api/dns-providers/$P" '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key2","apiPassword":"smoke-pass2"}' >/dev/null
r8=$(api POST /api/proxy/apply '{}')
docker compose exec -T caddy-test sh -c 'cat /run/caddy/secrets/DNSP_*_KEY' | grep -q smoke-key2 && pass "a changed secret reaches the file ($(echo "$r8" | field 'd["state"]'): the load is forced, the document is the same)" || fail "secret file not updated"
echo "      history: $(api GET /api/revisions | field '[r["kind"]+"/"+r["state"] for r in d["items"]]')"

api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null; api DELETE /api/instance-settings/acme.directory >/dev/null
api POST /api/proxy/apply '{}' >/dev/null
echo "== custom routes: free Caddy text that cannot reach outside its route"
D=$(api GET /api/domains | field 'd["items"][0]["id"]')
custom() { api POST /api/routes "$(python3 -c 'import json,sys; print(json.dumps({"domainId":sys.argv[1],"label":sys.argv[2],"kind":"custom","customText":sys.argv[3]}))' "$D" "$1" "$2")"; }
good=$(custom cust $'header X-Custom yes\nrespond "custom ok" 200')
echo "$good" | field 'd["kind"]' | grep -q custom && pass "a plain text is accepted and stored as what Caddy made of it" || fail "good custom text: $good"
for case in "second site|respond ok\n}\n}\nhttps://other.invalid {\nroute {\nrespond bad|custom.outside" \
            "import|import /etc/hostname|custom.import" \
            "quoted import|\"import\" /etc/hostname|custom.import" \
            "backtick import|\`import\` /etc/hostname|custom.import" \
            "continued import|import\\\n/etc/hostname|custom.import" \
            "import in a block|route {\n\"import\" /etc/hostname\n}|custom.import" \
            "retry match|reverse_proxy upstream-a:9000 {\nlb_retry_match {\nexpression {http.request.host} == \"x\"\n}\n}|custom\\.(key|syntax|matcher)" \
            "health checks|reverse_proxy upstream-a:9000 {\nhealth_uri /up\n}|custom\\.key" \
            "load balancing|reverse_proxy upstream-a:9000 upstream-b:9000 {\nlb_policy random\n}|custom\\.key" \
            "env placeholder|respond {env.HOME}|custom.placeholder" \
            "dollar placeholder|respond {\$HOME}|custom.placeholder" \
            "file_server|file_server|custom.handler" \
            "unix upstream|reverse_proxy unix//run/caddy/admin/admin.sock|custom.upstream" \
            "file matcher|@f file /etc/passwd\nhandle @f {\nrespond x\n}|custom.matcher" \
            "syntax error|bogus_directive foo|custom.syntax" \
            "global option|respond ok\n}\n}\n{\nadmin off\n}\nhttps://x.invalid {\nroute {|custom.syntax"; do
  IFS='|' read -r name text want <<<"$case"
  out=$(custom "bad-${name// /-}" "$(printf '%b' "$text")")
  echo "$out" | grep -qE "\"fields\":\{\"customText\":\"$want\"\}" && pass "refused ($name): $want" || fail "custom '$name' not refused as $want: $(echo "$out" | head -c 200)"
done
rc=$(api POST /api/proxy/apply '{}')
echo "      apply: $(echo "$rc" | field 'd["state"]')"
[ "$(echo "$rc" | field 'd["state"]')" = "applied" ] && pass "applied with the custom route in the document" || fail "apply with custom: $rc"
curl -sk --resolve cust.example.com:18443:127.0.0.1 https://cust.example.com:18443/ -D - | tr -d '\r' | grep -iE "^x-custom|custom ok" | tr '\n' ' ' | grep -q "custom ok" && pass "the custom route answers through the proxy" || fail "custom route answer"
pv=$(api POST /api/proxy/preview); echo "      warnings: $(echo "$pv" | field '[w["code"] for w in d["warnings"]]')"

echo "== the app is down: Caddy keeps serving"
docker compose stop caddy-app >/dev/null 2>&1
via_proxy app.example.com / | grep -q '^stub' && via_proxy hello.example.com / | grep -q hello && pass "with the app stopped, the proxy still answers" || fail "proxy needs the app"
docker compose start caddy-app >/dev/null 2>&1; sleep 6

echo
if [ $fails = 0 ]; then echo "ALL OK"; else echo "$fails FAILED"; fi
exit $fails
