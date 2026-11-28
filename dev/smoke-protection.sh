#!/usr/bin/env bash
# Development only: milestone 4 against the test Caddy (TEST-02). Needs the test stack up (docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build).
# Clients are made up: documentation addresses (203.0.113.x) sent as X-Forwarded-For by the one address the test Caddy sees (the bridge gateway), which is made a trusted proxy of the guard.
# Needs a domain with a proxy route at app.<domain> (dev/smoke.sh makes example.com / app); this script makes it itself when it is missing. Prints PASS/FAIL per claim.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh)
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
# one request as client $1 through the proxy; prints the status code
as() { curl -sk -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 -H "X-Forwarded-For: $1" "https://app.example.com:18443/x"; }
apply() { local d; d=$(api POST /api/proxy/preview | field 'd["digest"]'); api POST /api/proxy/apply "{\"expect\":\"$d\",\"acceptDrift\":true}" | field 'd["state"]'; }
set_s() { api PUT "/api/instance-settings/$1" "{\"value\":$2}" >/dev/null; }
del_s() { api DELETE "/api/instance-settings/$1" >/dev/null; }
guardfile() { docker compose exec -T caddy-test cat /run/caddy/guard/blocklist.txt 2>/dev/null; }

echo "== set-up: a route to ask for, the guard as the first route"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
if [ "$(api GET /api/routes | grep -c '"label":"app"')" = "0" ]; then
  P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
  D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"wildcard\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
  api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
fi
case "$(apply)" in applied|noChanges) pass "applied with the guard in the configuration";; *) fail "apply";; esac
st=$(api GET /api/protection)
[ "$(echo "$st" | field '"activeBlocks" in d')" = "True" ] && pass "protection status answers" || fail "status: $st"
ls=$(docker compose exec -T caddy-test ls -ln /run/caddy/guard | tail -n +2)
echo "$ls" | grep -q 'rw-rw----.* 1900 .*events.json' && pass "the event file is the app's, group may write (the module appends as the proxy's user)" || fail "event file mode: $ls"

echo "== the address the proxy sees, made a trusted proxy"
curl -sk -o /dev/null --resolve app.example.com:18443:127.0.0.1 "https://app.example.com:18443/seen"; sleep 1
GW=$(docker compose exec -T caddy-test sh -c 'tail -n 5 /run/caddy/logs/access.json' | python3 -c "
import sys,json
for l in reversed(sys.stdin.read().splitlines()):
    try: print(json.loads(l)['request']['remote_ip']); break
    except Exception: pass")
echo "      the proxy sees: $GW"
[ -n "$GW" ] && pass "client address read from the access log" || fail "no address in the access log"
set_s shield.drop.enabled false; set_s shield.firehol.enabled false   # the fixtures of the block lists name 203.0.113.0/25, the clients of this script (dev/smoke-lists.sh tests the lists)
set_s guard.trustedProxy "[\"$GW\"]"; set_s guard.requests 120; set_s guard.burst 30; set_s guard.window '"1m"'
[ "$(apply)" = "applied" ] && pass "limits and trusted proxy applied" || fail "apply with limits"

echo "== the limiter: 429 with Retry-After"
codes=""; for i in $(seq 1 170); do codes="$codes $(as 203.0.113.60)"; done
echo "      $(echo $codes | tr " " "\n" | sort | uniq -c | tr "\n" " ")"
echo "$codes" | grep -q 429 && pass "a client over the limit gets 429" || fail "no 429"
ra=$(curl -sk -o /dev/null -D - --resolve app.example.com:18443:127.0.0.1 -H "X-Forwarded-For: 203.0.113.60" "https://app.example.com:18443/x" | tr -d '\r' | grep -i '^retry-after')
[ -n "$ra" ] && pass "Retry-After is sent ($ra)" || fail "no Retry-After"
[ "$(as 203.0.113.61)" = "200" ] && pass "another client is not affected" || fail "other client limited"

echo "== a block by hand: the guard's answer, then the release"
b=$(api POST /api/blocks '{"address":"203.0.113.50","reason":"smoke","minutes":30}')
BID=$(echo "$b" | field 'd["id"]'); [ -n "$BID" ] && pass "block made" || fail "block: $b"
guardfile | grep -q '^203.0.113.50|' && pass "it is in the module's file" || fail "file: $(guardfile)"
sleep 3; c=$(as 203.0.113.50); [ "$c" = "403" ] && pass "the blocked address is answered 403 by the guard" || fail "blocked address got $c"
api DELETE "/api/blocks/$BID" >/dev/null; sleep 3
c=$(as 203.0.113.50); [ "$c" = "200" ] && pass "after the release it passes again, without an apply" || fail "after release: $c"
guardfile | grep -q '203.0.113.50' && fail "released address still in the file" || pass "and it left the file"

echo "== never the owner"
r=$(api POST /api/blocks "{\"address\":\"$GW\",\"reason\":\"oops\",\"minutes\":5}")
echo "$r" | grep -q 'block.yourself' && pass "the address of this session cannot be blocked (clear code)" || fail "block yourself: $r"
set_s protection.allowlist '["203.0.113.70","198.51.100.0/24"]'
[ "$(apply)" = "applied" ] && pass "allow-list applied" || fail "apply allow-list"
r=$(api POST /api/blocks '{"address":"198.51.100.9","reason":"oops","minutes":5}'); echo "$r" | grep -q 'block.allowlisted' && pass "an allow-listed address cannot be blocked by hand" || fail "allowlisted block: $r"
codes=""; for i in $(seq 1 200); do codes="$codes $(as 203.0.113.70)"; done
echo "$codes" | grep -qE '429|403' && fail "allow-listed address was limited: $codes" || pass "an allow-listed address is never limited (200 requests, limit is 120)"

echo "== the app stopped: the last list keeps working"
api POST /api/blocks '{"address":"203.0.113.51","reason":"smoke stop","minutes":30}' >/dev/null
docker compose stop caddy-app >/dev/null 2>&1; sleep 3
c=$(as 203.0.113.51); [ "$c" = "403" ] && pass "with the app stopped the block still holds" || fail "app stopped, block gave $c"
[ "$(as 203.0.113.52)" = "200" ] && pass "and other clients still pass" || fail "app stopped, other client"
docker compose start caddy-app >/dev/null 2>&1
for i in $(seq 1 40); do curl -s "$BASE/api/about" >/dev/null && break; sleep 1; done
guardfile | grep -q '^203.0.113.51|' && pass "after the app is back the list still has it" || fail "list after restart: $(guardfile)"
JAR=$(dev/login.sh)

echo "== a block ends by itself"
api POST /api/blocks '{"address":"203.0.113.53","reason":"one minute","minutes":1}' >/dev/null; sleep 3
[ "$(as 203.0.113.53)" = "403" ] && pass "blocked for a minute" || fail "one minute block not active"
sleep 62; c=$(as 203.0.113.53); [ "$c" = "200" ] && pass "after its minute it passes (the module reads the end from the line)" || fail "after expiry: $c"

echo "== a request with a NUL in its path must not stop the protection loop"
nulc=""; for i in $(seq 1 200); do nulc="$nulc $(curl -sk -o /dev/null -w '%{http_code}' --path-as-is --resolve app.example.com:18443:127.0.0.1 -H 'X-Forwarded-For: 203.0.113.61' 'https://app.example.com:18443/%00x')"; done
echo "$nulc" | grep -q 429 && pass "the client of /%00 was limited (the guard logs the decoded path with a NUL)" || fail "no 429 for the NUL path"
sleep 25
ev=$(api GET /api/protection | field '[e["address"] for e in d["events"]]')
echo "$ev" | grep -q '203.0.113.61' && pass "the event was stored (the NUL is stripped, the line is not lost)" || fail "event not stored: $ev"
bn=$(api POST /api/blocks '{"address":"203.0.113.54","reason":"after the NUL","minutes":30}'); sleep 3
[ "$(as 203.0.113.54)" = "403" ] && pass "and the loop still writes the block list afterwards" || fail "block list after NUL: $(guardfile)"

echo "== the automatic rules, end to end, and the front proxy never rated"
set_s protection.scanner.action "\"block\""   # each rule chooses to suggest or to block (the one global switch is gone)
for i in $(seq 1 8); do curl -sk -o /dev/null --resolve app.example.com:18443:127.0.0.1 -H 'X-Forwarded-For: 203.0.113.99' "https://app.example.com:18443/.env"; done
for i in $(seq 1 90); do [ "$(as 203.0.113.99)" = "403" ] && break; sleep 2; done
[ "$(as 203.0.113.99)" = "403" ] && pass "a client that asks for /.env eight times is blocked by the scanner rule, named in the list" || fail "no automatic block: $(api GET /api/blocks | head -c 300)"
api GET /api/blocks | field '[b["rule"] for b in d["active"] if b["address"]=="203.0.113.99"]' | grep -q scanner && pass "the block names its rule" || fail "rule not named"
api GET /api/blocks | field '[b["address"] for b in d["active"]]' | grep -q "$GW" && fail "the front proxy $GW was blocked" || pass "the front proxy's address ($GW) is never blocked or rated"
del_s protection.scanner.action

echo "== the way out: release-all in the container"
docker compose exec -T caddy-app dotnet Caddy.dll blocks release-all | sed 's/^/      /'
sleep 3
[ "$(as 203.0.113.99)" = "200" ] && [ "$(as 203.0.113.54)" = "200" ] && pass "after release-all every blocked address passes again" || fail "after release-all"
[ -z "$(guardfile | tr -d '\n')" ] && pass "and the file is empty" || fail "file: $(guardfile)"

echo "== clean up"
for id in $(api GET /api/blocks | field '" ".join(b["id"] for b in d["active"])'); do api DELETE "/api/blocks/$id" >/dev/null; done
for k in shield.drop.enabled shield.firehol.enabled guard.trustedProxy guard.requests guard.burst guard.window protection.allowlist; do del_s $k; done
[ "$(apply)" = "applied" ] && pass "settings back to the defaults and applied" || fail "final apply"
echo; [ "$fails" = 0 ] && echo "ALL PASSED" || { echo "$fails FAILED"; exit 1; }
