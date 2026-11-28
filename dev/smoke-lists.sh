#!/usr/bin/env bash
# Development only: milestone 8 (block lists and country rules) against the test Caddy (TEST-02). Needs the test stack up:
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build caddy-app
# Offline: the lists and the country data are the small files of dev/fixtures/shield (CADDY_SHIELD_FIXTURES in dev/test-caddy.yml); nothing is downloaded.
# Clients are made up: documentation addresses sent as X-Forwarded-For by the one address the test Caddy sees (the bridge gateway), which is made a trusted proxy.
# What the fixtures say:  198.51.100.0/24 and 2001:db8:bad::/48 are on DROP; 203.0.113.0/25 is on FireHOL (with the private networks, as the real list has them);
#   countries: 192.0.2.0/25 CN, 192.0.2.128/25 RU, 198.51.100.0/24 FR, 203.0.113.0/25 FR, 203.0.113.128/25 DE, 2001:db8::/32 DE; anything else has no country.
# The script edits the fixture files to prove the daily refresh and puts them back at the end. Prints PASS/FAIL per claim.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh)
FX=dev/fixtures/shield
SAVE=$(mktemp -d); cp "$FX"/* "$SAVE"/
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
# one request as client $1 through the proxy; prints the status code
as() { curl -sk -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 -H "X-Forwarded-For: $1" "https://app.example.com:18443/x"; }
body() { curl -sk --resolve app.example.com:18443:127.0.0.1 -H "X-Forwarded-For: $1" "https://app.example.com:18443/x"; }
apply() { local d; d=$(api POST /api/proxy/preview | field 'd["digest"]'); api POST /api/proxy/apply "{\"expect\":\"$d\",\"acceptDrift\":true}" | field 'd["state"]'; }
set_s() { api PUT "/api/instance-settings/$1" "{\"value\":$2}" >/dev/null; }
del_s() { api DELETE "/api/instance-settings/$1" >/dev/null; }
restore() { cp "$SAVE"/* "$FX"/; rm -rf "$SAVE"; }
trap restore EXIT
want() { local got; got=$(as "$1"); [ "$got" = "$2" ] && pass "$3 ($1 -> $got)" || fail "$3 ($1 -> $got, expected $2)"; }

echo "== set-up: a route to ask for, the proxy's own address as a trusted front proxy, the owner's address on the allow-list"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
if [ "$(api GET /api/routes | grep -c '"label":"app"')" = "0" ]; then
  P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
  D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"wildcard\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
  api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
fi
apply >/dev/null   # a fresh stack has no route on the proxy yet: apply first, so the request below is logged
for i in 1 2 3 4 5 6 7 8; do curl -sk -o /dev/null --resolve app.example.com:18443:127.0.0.1 "https://app.example.com:18443/seen"; sleep 2; docker compose exec -T caddy-test sh -c "test -s /run/caddy/logs/access.json" && break; done
GW=$(docker compose exec -T caddy-test sh -c 'tail -n 5 /run/caddy/logs/access.json' | python3 -c "
import sys,json
for l in reversed(sys.stdin.read().splitlines()):
    try: print(json.loads(l)['request']['remote_ip']); break
    except Exception: pass")
echo "      the proxy sees: $GW"
set_s guard.trustedProxy "[\"$GW\"]"; set_s protection.allowlist '["198.51.100.77"]'
for k in shield.drop.enabled shield.firehol.enabled shield.country.mode shield.country.codes shield.country.continents; do del_s $k; done
sh=$(api POST /api/shield/refresh)
[ "$(echo "$sh" | field '[l["state"] for l in d["lists"]]')" = "['ok', 'ok']" ] && pass "both lists were taken from the fixtures (no internet)" || fail "lists: $sh"
[ "$(echo "$sh" | field 'd["country"]["dataReady"]')" = "True" ] && pass "the country data is loaded" || fail "country data: $sh"
[ "$(echo "$sh" | field 'd["devFixtures"]')" = "True" ] && pass "the stack says it uses fixtures" || fail "devFixtures"
[ "$(api GET '/api/shield/country?address=192.0.2.9' | field 'd["country"]')" = "CN" ] && pass "192.0.2.9 is in CN" || fail "lookup CN"
[ "$(api GET '/api/shield/country?address=2001:db8::5' | field 'd["country"]')" = "DE" ] && pass "an IPv6 address is looked up too (DE)" || fail "lookup v6"
[ "$(api GET '/api/shield/country?address=8.8.8.8' | field 'd.get("country")')" = "None" ] && pass "an address with no row has no country" || fail "lookup none"
[ "$(apply)" = "applied" ] && pass "applied with both lists on (the defaults)" || fail "apply with lists"

echo "== the block lists"
want 198.51.100.7 403 "an address on DROP is refused"
[ "$(body 198.51.100.7)" = "Blocked by a block list." ] && pass "with a short plain text" || fail "body: $(body 198.51.100.7)"
want 203.0.113.9 403 "an address on FireHOL is refused"
want 2001:db8:bad::1 403 "an IPv6 address on DROP is refused"
want 198.51.101.7 200 "an address on no list passes"
want 203.0.113.200 200 "the address next to a listed network passes"
want 198.51.100.77 200 "the owner's own address passes although its network is listed"
c=$(curl -sk -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 "https://app.example.com:18443/x"); [ "$c" = "200" ] && pass "the proxy's own address (private, in FireHOL's bogons) passes: no X-Forwarded-For -> $c" || fail "direct: $c"
c=$(curl -sk -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 -H "X-Forwarded-For: 10.1.2.3" "https://app.example.com:18443/x"); [ "$c" = "200" ] && pass "a private client address (10.1.2.3, FireHOL lists 10.0.0.0/8) passes" || fail "private: $c"
[ "$(as 198.51.100.7)" = "403" ] && [ "$(api GET /api/proxy/status | field 'd["reachable"]')" = "True" ] && pass "the app and the verify step are not locked out" || fail "app"

echo "== a list can be switched off (an owner's change: it goes live with the apply)"
set_s shield.drop.enabled false
[ "$(as 198.51.100.7)" = "403" ] && pass "before the apply nothing changed on the proxy" || fail "changed before apply"
[ "$(api GET /api/shield | field '[l["live"] for l in d["lists"] if l["id"]=="drop"][0]')" = "False" ] && pass "the page says the drop switch waits for an apply" || fail "live flag"
[ "$(apply)" = "applied" ] && pass "applied" || fail "apply off"
want 198.51.100.7 200 "DROP off: its address passes"
want 203.0.113.9 403 "FireHOL still on: its address is refused"
del_s shield.drop.enabled; [ "$(apply)" = "applied" ] && pass "back on" || fail "apply on"
want 198.51.100.7 403 "DROP on again"

echo "== the daily refresh: a changed list goes live by itself, from the live snapshot only"
api POST /api/routes "{\"domainId\":\"$(api GET /api/domains | field 'd["items"][0]["id"]')\",\"label\":\"draft\",\"kind\":\"answer\",\"answerStatus\":200,\"answerBody\":\"d\"}" >/dev/null
pend=$(api GET /api/proxy/status | field 'd["pendingChanges"]')
[ "$pend" -ge 1 ] && pass "the owner has unapplied work ($pend change)" || fail "no pending work"
want 198.51.101.7 200 "198.51.101.7 passes before the list changes"
before=$(api GET /api/shield | field '[l["changedAt"] for l in d["lists"] if l["id"]=="drop"][0]')
printf '%s\n' '{"cidr":"198.51.100.0/24","sblid":"SBL000001","rir":"test"}' '{"cidr":"198.51.101.0/24","sblid":"SBL000003","rir":"test"}' '{"type":"metadata","copyright":"(c) 2026 The Spamhaus Project SLU (test fixture)"}' > $FX/drop_v4.json
sh=$(api POST /api/shield/refresh)
[ "$(echo "$sh" | field '[l["changedAt"] for l in d["lists"] if l["id"]=="drop"][0]')" != "$before" ] && pass "the refresh took the changed list (its change time moved)" || fail "refresh did not see a change"
ok=0; for i in $(seq 1 90); do [ "$(as 198.51.101.7)" = "403" ] && { ok=1; break; }; sleep 2; done
[ "$ok" = 1 ] && pass "198.51.101.7 is refused without the owner pressing apply" || fail "the refresh did not reach the proxy"
k=$(api GET /api/revisions | field 'd["items"][0]["kind"]+" / "+d["items"][0]["actorName"]')
[ "$k" = "shield / Block lists (automatic)" ] && pass "it is one entry of the history: $k" || fail "history: $k"
pend2=$(api GET /api/proxy/status | field 'd["pendingChanges"]')
[ "$pend2" = "$pend" ] && pass "the owner's unapplied work is still unapplied ($pend2 change)" || fail "pending changed: $pend -> $pend2"
echo "      (the status endpoint counts the draft route: it did not go along)"
rid=$(api GET /api/routes | field '[r["id"] for r in d["items"] if r["label"]=="draft"][0]'); api DELETE "/api/routes/$rid" >/dev/null

echo "== a failed fetch keeps the last good list"
rm "$FX/firehol_level1.netset"; sleep 0.5
sh=$(api POST /api/shield/refresh)
[ "$(echo "$sh" | field '[(l["state"], l["error"], l["count"]) for l in d["lists"] if l["id"]=="firehol"][0]')" = "('ok', 'not_found', 5)" ] && pass "the page says why the fetch failed and still has the old 5 networks" || fail "failed fetch: $sh"
want 203.0.113.9 403 "the address of the kept list is still refused"
cp "$SAVE/firehol_level1.netset" "$FX/"

echo "== countries: block mode"
set_s shield.country.mode '"block"'; set_s shield.country.codes '["CN"]'
sh=$(api GET /api/shield)
[ "$(echo "$sh" | field 'd["country"]["ranges"]')" = "1" ] && pass "the page knows the selection is 1 network (before any apply)" || fail "ranges: $(echo "$sh" | field 'd["country"]')"
[ "$(apply)" = "applied" ] && pass "applied" || fail "apply block CN"
want 192.0.2.9 403 "CN is refused"
[ "$(body 192.0.2.9)" = "Not available from your country." ] && pass "with its own plain text" || fail "country body"
want 192.0.2.200 200 "RU is not (only CN is chosen)"
want 203.0.113.200 200 "DE passes"
want 8.8.8.8 200 "an address without a country passes in block mode"
set_s protection.allowlist '["198.51.100.77","192.0.2.9"]'; [ "$(apply)" = "applied" ] && pass "the owner's address 192.0.2.9 is put on the allow-list" || fail "apply allow"
want 192.0.2.9 200 "a CN address on the owner's list passes"
want 192.0.2.10 403 "its neighbour in CN does not"
set_s protection.allowlist '["198.51.100.77"]'
echo "== countries: a continent (Europe: RU, DE and FR in the table) and the never-block list"
set_s shield.country.codes '[]'; set_s shield.country.continents '["EU"]'
[ "$(apply)" = "applied" ] && pass "applied" || fail "apply EU"
want 192.0.2.200 403 "RU is in Europe: refused"
want 203.0.113.200 403 "DE is in Europe: refused"
want 192.0.2.9 200 "CN is in Asia: passes"
want 198.51.100.77 200 "the owner's address (FR, listed) passes"
api POST /api/protection/trusted '{"address":"203.0.113.250","note":"smoke"}' >/dev/null
ok=0; for i in $(seq 1 90); do [ "$(as 203.0.113.250)" = "200" ] && { ok=1; break; }; sleep 2; done
[ "$ok" = 1 ] && pass "an address added to the never-block list passes soon, without the owner's apply (the applier looks again)" || fail "never-block entry did not reach the proxy"
api DELETE /api/protection/trusted/203.0.113.250 >/dev/null

echo "== countries: allow mode"
set_s shield.country.mode '"allow"'; set_s shield.country.continents '[]'; set_s shield.country.codes '["DE"]'
[ "$(apply)" = "applied" ] && pass "applied" || fail "apply allow DE"
want 203.0.113.200 200 "DE passes"
want 192.0.2.9 403 "CN is refused"
want 192.0.2.200 403 "RU is refused"
want 8.8.8.8 403 "an address with no country is refused (only the list may pass)"
want 2001:db8::7 200 "an IPv6 address in DE passes"
want 2a00::1 403 "an IPv6 address elsewhere is refused"
want 198.51.100.77 200 "the owner's address passes although it is not in DE"
c=$(curl -sk -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 "https://app.example.com:18443/x"); [ "$c" = "200" ] && pass "the proxy's own address passes" || fail "allow direct: $c"
[ "$(api GET /api/proxy/status | field 'd["reachable"]')" = "True" ] && pass "the app still reaches the proxy and the proxy the app" || fail "app locked out"

echo "== the country shows next to an address"
b=$(api POST /api/blocks '{"address":"192.0.2.55","reason":"smoke","minutes":5}')
[ "$(echo "$b" | field 'd["country"]')" = "CN" ] && pass "a block answers with country CN" || fail "block: $b"
[ "$(api GET /api/blocks | field '[x["country"] for x in d["active"] if x["address"]=="192.0.2.55"][0]')" = "CN" ] && pass "and so does the list of blocks" || fail "blocks list"
api DELETE "/api/blocks/$(echo "$b" | field 'd["id"]')" >/dev/null

echo "== clean up"
for k in shield.drop.enabled shield.firehol.enabled shield.country.mode shield.country.codes shield.country.continents guard.trustedProxy protection.allowlist; do del_s $k; done
[ "$(apply)" = "applied" ] && pass "settings back to the defaults and applied" || fail "final apply"
echo; [ "$fails" = 0 ] && echo "ALL PASSED" || { echo "$fails FAILED"; exit 1; }
