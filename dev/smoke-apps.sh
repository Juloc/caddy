#!/usr/bin/env bash
# Development only: the proof by running of milestone 7 (routes asked for by an app), against the test stack with curl.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build        then   dev/smoke-apps.sh
# The owner (a throw-away account from dev/login.sh) makes a grant; "the app" is curl with the key. The door is http://localhost:8080/api/apps/v1 (the internal address in production).
# An apply of an app waits three seconds and runs at most once a minute, so this takes about two minutes.
set -u
cd "$(dirname "$0")/.."
BASE=http://localhost:8080
DOOR=$BASE/api/apps/v1
JAR=$(dev/login.sh)
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
# the app's calls: app METHOD PATH [BODY] with $KEY; prints "<status> <body>"
app() { local m=$1 p=$2; shift 2; curl -s -m 15 -X "$m" -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' ${1:+-d "$1"} -w ' %{http_code}' "$DOOR$p" | python3 -c 'import sys; s=sys.stdin.read(); b,_,c=s.rpartition(" "); print(c, b)'; }
code() { echo "${1%% *}"; }
body() { echo "${1#* }"; }
proxy() { local host=$1 path=$2; shift 2; curl -sk -m 10 --resolve "$host:18443:127.0.0.1" "$@" "https://$host:18443$path"; }
HOST=site-x.example.com

echo "== set up: acme internal, the domain, a route of the owner's, an apply that keeps a settings snapshot"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
api PUT /api/instance-settings/gate.publicPort '{"value":18443}' >/dev/null
D=$(api GET /api/domains | field 'next((x["id"] for x in d["items"] if x["name"]=="example.com"), "")')
[ -z "$D" ] && D=$(api POST /api/domains '{"name":"example.com","certPlan":"single","challenge":"http"}' | field 'd["id"]')
# whatever an earlier run left behind
for g in $(api GET /api/app-grants | field '" ".join(x["id"] for x in d["items"] if x["name"]=="smoke-pages")'); do
  for r in $(api GET /api/routes | field '" ".join(x["id"] for x in d["items"] if x.get("madeBy")=="'$g'")'); do api DELETE /api/routes/$r >/dev/null; done
  api DELETE /api/app-grants/$g >/dev/null
done
for r in $(api GET /api/routes | field '" ".join(x["id"] for x in d["items"] if x["label"] in ("owner",))'); do api DELETE /api/routes/$r >/dev/null; done
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"owner\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
# a host that leads to this app itself (gate.appUpstream, caddy-app:8080): there the door of the apps is closed from outside
for r in $(api GET /api/routes | field '" ".join(x["id"] for x in d["items"] if x["label"]=="self")'); do api DELETE /api/routes/$r >/dev/null; done
api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"self\",\"kind\":\"proxy\",\"upstreamHost\":\"caddy-app\",\"upstreamPort\":8080}" >/dev/null
ap=$(api POST /api/proxy/apply '{"acceptDrift":true}')
case "$(echo "$ap" | field 'd["state"]')" in applied) pass "the owner applied (this revision keeps the settings it was built with)";; noChanges) pass "the owner's state was live already";; *) fail "owner apply: $ap";; esac
PEND0=$(api GET /api/proxy/status | field 'd["pendingChanges"]')

echo "== the owner makes a grant: upstream-a:9000 on example.com, any free name, public"
mk=$(api POST /api/app-grants "{\"name\":\"smoke-pages\",\"label\":\"Smoke pages\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000,\"mode\":\"public\",\"domainIds\":[\"$D\"],\"anyName\":true,\"maxRoutes\":5,\"newNamesPerDay\":20}")
KEY=$(echo "$mk" | field 'd["key"]'); G=$(echo "$mk" | field 'd["grant"]["id"]')
case "$KEY" in cdy_*_*) pass "a grant and its key (shown once): ${KEY:0:15}…";; *) fail "grant: $mk"; exit 1;; esac
[ "$(api GET /api/app-grants | grep -c "$KEY")" = "0" ] && pass "the key is not in the list of grants" || fail "the key was listed"

echo "== the door: grant, wrong key, no key"
r=$(app GET /grant); [ "$(code "$r")" = 200 ] && echo "$(body "$r")" | grep -q '"max":5' && pass "GET /grant: $(body "$r" | cut -c1-110)" || fail "GET /grant: $r"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer ${KEY}x" "$DOOR/grant")" = 401 ] && pass "a wrong key answers 401" || fail "wrong key"
[ "$(curl -s -o /dev/null -w '%{http_code}' "$DOOR/grant")" = 401 ] && pass "no key answers 401" || fail "no key"
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" "$DOOR/grant")" = 401 ] && pass "the owner's session does not open the door" || fail "session opened the door"

echo "== ask for $HOST and wait for it"
r=$(app PUT /routes/$HOST '{"protected":false}'); [ "$(code "$r")" = 201 ] && echo "$(body "$r")" | grep -q '"state":"asked"' && pass "PUT: 201 asked" || fail "PUT: $r"
r=$(app PUT /routes/$HOST '{"protected":false}'); [ "$(code "$r")" = 200 ] && pass "the same ask again: 200 (idempotent)" || fail "second PUT: $r"
state=""; for i in $(seq 1 40); do state=$(body "$(app GET /routes/$HOST)" | field 'd["state"]'); case "$state" in active|cert_pending) break;; esac; sleep 3; done
case "$state" in active|cert_pending) pass "the host is live: $state";; *) fail "never live: $state"; esac
out=$(proxy $HOST /hello)
echo "$out" | grep -q "^stub host=$HOST " && pass "through the test Caddy the upstream answers and sees the original Host" || fail "proxy answer: $out"
rev=$(api GET '/api/revisions?limit=1' | field 'd["items"][0]["kind"] + "|" + d["items"][0]["actorName"] + "|" + d["items"][0]["reason"]')
[ "$rev" = "app|Smoke pages (App)|asked for by smoke-pages: $HOST (public)" ] && pass "the history names the app: $rev" || fail "revision: $rev"
st=$(api GET /api/proxy/status | field 'd["pendingChanges"]'); [ "$st" = "$PEND0" ] && pass "the app's route is not a pending change of the owner's ($st before and after)" || fail "pending changes: $st (was $PEND0)"
[ "$(api GET /api/routes | field 'next(x["madeByLabel"] for x in d["items"] if x["label"]=="site-x")')" = "Smoke pages" ] && pass "the route list says who made it" || fail "madeByLabel"
c=$(api PUT /api/routes/$(api GET /api/routes | field 'next(x["id"] for x in d["items"] if x["label"]=="site-x")') '{"label":"other"}'); echo "$c" | grep -q 'route.made_by_app' && pass "the owner cannot change an app's route" || fail "owner edit: $c"

echo "== the door of the apps is closed on the hosts that lead to this app, and passed through everywhere else"
[ "$(proxy self.example.com /api/apps/v1/grant -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $KEY")" = 404 ] && [ "$(proxy self.example.com /API/APPS -o /dev/null -w '%{http_code}')" = 404 ] && pass "on a host whose route leads to this app (caddy-app:8080) /api/apps and /api/apps/* answer 404 from the proxy" || fail "door reachable through the app's own host"
[ "$(proxy self.example.com /api/health -o /dev/null -w '%{http_code}')" = 200 ] && pass "the rest of the app's own host is untouched (/api/health answers)" || fail "app host broken"
o=$(proxy owner.example.com /api/apps/v1/grant); echo "$o" | grep -q '^stub host=owner.example.com:18443 path=/api/apps/v1/grant' && pass "on a host that leads to another service /api/apps/* is passed through to that upstream (the hub serves its own)" || fail "not passed through: $o"
o=$(proxy $HOST /api/apps/v1/grant); echo "$o" | grep -q "^stub host=$HOST " && pass "also on a host an app made (its upstream gets the path)" || fail "app host: $o"
[ "$(proxy owner.example.com /api/gate/check -o /dev/null -w '%{http_code}')" = 404 ] && pass "/api/gate/* stays closed on every host" || fail "gate door"

echo "== refused asks are answers"
r=$(app PUT /routes/x.other.test '{"protected":false}'); [ "$(code "$r")" = 200 ] && echo "$(body "$r")" | grep -q '"reason":"not_in_grant"' && pass "not_in_grant" || fail "not_in_grant: $r"
r=$(app PUT /routes/owner.example.com '{"protected":false}'); echo "$(body "$r")" | grep -q '"reason":"name_unavailable"' && pass "name_unavailable (a route of the owner's)" || fail "name_unavailable: $r"
r=$(app PUT /routes/www.example.com '{"protected":false}'); echo "$(body "$r")" | grep -q '"reason":"name_unavailable"' && pass "name_unavailable (reserved: the same answer)" || fail "reserved: $r"
r=$(app PUT /routes/other.example.com '{"protected":true}'); echo "$(body "$r")" | grep -q '"reason":"mode_not_allowed"' && pass "mode_not_allowed (the grant is public)" || fail "mode: $r"
r=$(app PUT /routes/Upper.example.com '{"protected":false}'); [ "$(code "$r")" = 400 ] && pass "400 for a host that is not valid" || fail "invalid host: $r"
r=$(app PUT /routes/$HOST '{"x":1}'); [ "$(code "$r")" = 400 ] && pass "400 for a body without the flag" || fail "bad body: $r"
r=$(app GET /routes/never.example.com); [ "$(code "$r")" = 404 ] && pass "404 for a host that is not this app's" || fail "404: $r"
big=$(python3 -c 'print("{\"protected\":false,\"x\":\"" + "a"*2000 + "\"}")'); [ "$(curl -s -o /dev/null -w '%{http_code}' -X PUT -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' -d "$big" "$DOOR/routes/big.example.com")" = 413 ] && pass "a body over 1 KiB: 413" || fail "body limit"
r=$(app GET /routes); echo "$(body "$r")" | grep -q "$HOST" && pass "GET /routes lists what the app holds" || fail "list: $r"

echo "== rotate the key: both work, a wrong one does not"
NEW=$(api POST /api/app-grants/$G/rotate-key | field 'd["key"]')
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $NEW" "$DOOR/grant")" = 200 ] && pass "the new key works at once" || fail "new key"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $KEY" "$DOOR/grant")" = 200 ] && pass "the old key still works (ten minutes of overlap)" || fail "old key"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer ${NEW:0:-3}abc" "$DOOR/grant")" = 401 ] && pass "a wrong key: 401" || fail "wrong key after rotation"
KEY=$NEW
THIRD=$(api POST /api/app-grants/$G/rotate-key '{"overlap":false}' | field 'd["key"]')
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $KEY" "$DOOR/grant")" = 401 ] && [ "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $THIRD" "$DOOR/grant")" = 200 ] && pass "rotating without overlap ends the old key at once" || fail "no-overlap rotation"
KEY=$THIRD

echo "== delete the host and wait for it to go"
r=$(app DELETE /routes/$HOST); [ "$(code "$r")" = 202 ] && echo "$(body "$r")" | grep -q '"state":"removing"' && pass "DELETE: 202 removing" || fail "DELETE: $r"
for i in $(seq 1 60); do r=$(app GET /routes/$HOST); [ "$(code "$r")" = 404 ] && break; sleep 3; done
[ "$(code "$r")" = 404 ] && pass "after the removal is live the host is 404" || fail "still there: $r"
out=$(proxy $HOST /hello -o /dev/null -w '%{http_code}'); [ "$out" = 404 ] && pass "the proxy answers 404 for it" || fail "proxy still serves: $out"
[ "$(code "$(app DELETE /routes/$HOST)")" = 204 ] && pass "deleting a host that is gone: 204" || fail "second delete"

echo "== an ask between the owner's preview and his apply does not make the apply fail"
pv=$(api POST /api/proxy/preview '{}' | field 'd["digest"]')
app PUT /routes/late-x.example.com '{"protected":false}' >/dev/null
ap=$(api POST /api/proxy/apply "{\"expect\":\"$pv\",\"acceptDrift\":true}")
echo "$ap" | grep -q 'changed_since_preview' && fail "apply after a preview and an ask: $ap" || pass "the owner's apply with the old preview digest went through ($(echo "$ap" | field 'd.get("state")'))"
app DELETE /routes/late-x.example.com >/dev/null
for i in $(seq 1 60); do r=$(app GET /routes/late-x.example.com); [ "$(code "$r")" = 404 ] && break; sleep 3; done
[ "$(code "$r")" = 404 ] && pass "late-x is gone again" || fail "late-x still there: $r"

echo "== the owner's side: the audit, switching off, deleting the grant"
d=$(api GET /api/app-grants/$G)
n=$(echo "$d" | field 'len(d["audit"])'); [ "$n" -ge 10 ] && pass "the last calls are in the audit ($n rows, newest first)" || fail "audit rows: $n"
res=$(echo "$d" | field '" ".join(sorted(set(a["result"] for a in d["audit"])))'); echo "$res" | grep -q 'not_found' && echo "$res" | grep -q 'ok' && pass "results in the audit: $res" || fail "audit results: $res"
echo "$d" | grep -q "$KEY" && fail "the key is in the owner's detail" || pass "no key anywhere in the owner's view"
api POST /api/app-grants/$G/enabled '{"enabled":false}' >/dev/null
r=$(app PUT /routes/after.example.com '{"protected":false}'); echo "$(body "$r")" | grep -q '"reason":"grant_disabled"' && pass "a switched-off grant still authenticates and says grant_disabled" || fail "disabled: $r"
c=$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" -H 'X-Base: 1' -H "Origin: $BASE" -X DELETE "$BASE/api/app-grants/$G"); [ "$c" = 204 ] && pass "the grant is deleted (it holds no routes)" || fail "delete grant: $c"
api DELETE /api/routes/$(api GET /api/routes | field 'next((x["id"] for x in d["items"] if x["label"]=="owner"), "")') >/dev/null

echo
if [ $fails = 0 ]; then echo "ALL OK"; else echo "$fails FAILED"; fi
exit $fails
