#!/usr/bin/env bash
# Development only: the proof by running of milestone 2 (access protection for routes), against the test Caddy with curl. Starts from nothing:
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && ... up -d --build     then   dev/smoke-gate.sh
# The people involved: the app's own address A (http://localhost:8080) with a throw-away account, and a protected host H (p.example.com on the test proxy).
set -u
cd "$(dirname "$0")/.."
BASE=http://localhost:8080
JAR=$(dev/login.sh)
. dev/forms.sh
W=$(mktemp -d); trap 'rm -rf $W' EXIT
fails=0
pass() { echo "PASS  $*"; }
fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
# what the sign-in page does with the address it is sent to: read the packed host, path and nonce and ask for a ticket
# the gate page at the app (GET /gate/<packed>) is what asks for the ticket on 1.0: signed in, its answer holds the link to the protected host (the address of the redirect is the argument)
ticket() { curl -s -b "$JAR" "$BASE/gate/${1#*/gate/}" | python3 -c 'import sys,re,html; m=re.search(r"href=\"(https://[^\"]*__gate/accept[^\"]*)\"", sys.stdin.read()); print(html.unescape(m.group(1)) if m else "")'; }
unpack() { python3 -c 'import sys,base64,json; s=sys.argv[1].split("/gate/")[1]; d=json.loads(base64.urlsafe_b64decode(s+"="*(-len(s)%4))); print(json.dumps({"host":d["host"],"return":d["ret"],"nonce":d["n"]}))' "$1"; }
# a request to the proxy as a visitor with its own cookie jar ($1 = jar name)
proxy() { local jar=$1 host=$2 path=$3; shift 3; curl -sk -m 10 --resolve "$host:18443:127.0.0.1" -b "$W/$jar" -c "$W/$jar" "$@" "https://$host:18443$path"; }
status() { local jar=$1 host=$2 path=$3; shift 3; proxy "$jar" "$host" "$path" -o /dev/null -w '%{http_code}' "$@"; }
location() { local jar=$1 host=$2 path=$3; shift 3; proxy "$jar" "$host" "$path" -o /dev/null -D - "$@" | tr -d '\r' | grep -i '^location:' | cut -d' ' -f2-; }

echo "== set up: a domain, an open route, a protected route, the address of the app"
setting acme.issuer internal; setting gate.appUrl "$BASE"; setting gate.publicPort 18443
form /domains/new --data-urlencode name=example.com --data-urlencode certPlan=single --data-urlencode challenge=http >/dev/null
D=$(echo "$LOC" | grep -o '[0-9a-f]\{8\}-[0-9a-f-]\{27\}')
route() { local label=$1; shift; form /routes/new --data-urlencode "domainId=$D" --data-urlencode hostMode=sub --data-urlencode "label=$label" --data-urlencode kind=proxy --data-urlencode certSource=inherit --data-urlencode upstreamHost=upstream-a --data-urlencode upstreamPort=9000 --data-urlencode then=save "$@"; }
route open >/dev/null
route p --data-urlencode access=login >/dev/null
R=$(route_id p.example.com)
curl -s -b "$JAR" "$BASE/routes/$R" | grep -qi 'login\|sign' && pass "a route can be marked as needing sign-in" || fail "protected flag"
# without the address of the app nothing can be protected
unsetting gate.appUrl
nc=$(api POST /api/proxy/apply '{}'); echo "$nc" | grep -q 'gate.not_configured' && pass "without the address of the app the apply says what is missing" || fail "not configured: $nc"
setting gate.appUrl "$BASE"
ap=$(api POST /api/proxy/apply '{}'); [ "$(echo "$ap" | field 'd["state"]')" = "applied" ] && pass "applied (the verify step asked the protected route and got the redirect to sign in)" || fail "apply: $ap"
sleep 2

echo "== an open route is unchanged, and a client cannot forge what the proxy speaks"
o=$(proxy a1 open.example.com /x -H 'Remote-User: forged' -H 'X-Gate-Secret: forged')
echo "$o" | grep -q '^stub host=open.example.com' && pass "the open route answers" || fail "open route: $o"
echo "$o" | grep -q 'remote-user=""' && echo "$o" | grep -q 'gate-secret=""' && pass "a client-sent Remote-User and X-Gate-Secret never reach an upstream" || fail "forged headers arrived: $o"

echo "== a protected route sends a visitor without a session to sign in at the app"
loc=$(location v1 p.example.com '/deep/path?q=1')
echo "      location: ${loc:0:70}…"
case "$loc" in "$BASE/gate/"*) pass "302 to the app's address";; *) fail "no redirect to the app: '$loc'";; esac
grep -q '__Host-gate-nonce' "$W/v1" && pass "a nonce cookie was set on the protected host" || fail "no nonce cookie"
payload=$(unpack "$loc")
echo "$payload" | python3 -c 'import sys,json; d=json.load(sys.stdin); assert d["host"]=="p.example.com:18443" and d["return"]=="/deep/path?q=1", d' && pass "the host and the path to come back to travel along" || fail "payload $payload"
[ "$(status v2 p.example.com / -H 'X-Gate-Secret: guess' -H 'Remote-User: dev' -H 'Cookie: __Host-gate=guess')" = "302" ] && pass "a forged secret, user or cookie does not pass" || fail "forged request passed"

echo "== at the app: the signed-in administrator gets a ticket and is sent back"
tk=$(ticket "$loc")
case "$tk" in "https://p.example.com:18443/__gate/accept?t="*) pass "a ticket for the protected host";; *) fail "ticket: $tk";; esac
[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/gate/${loc#*/gate/}")" = "303" ] && pass "without a session the gate page leads to the sign-in and makes no ticket" || fail "ticket page without session"
evil=$(python3 -c 'import base64,json; print(base64.urlsafe_b64encode(json.dumps({"host":"evil.example.net","ret":"/","n":"01234567890123456789012345"}).encode()).decode().rstrip("="))')
c=$(curl -s -o "$W/evil" -w '%{http_code}' -b "$JAR" -H 'Accept-Language: en' "$BASE/gate/$evil"); [ "$c" = "403" ] && grep -q 'not a page of this installation' "$W/evil" && ! grep -q '__gate/accept' "$W/evil" && pass "no ticket for a host that is not protected here (the card says so)" || fail "ticket for a foreign host: $c"
back=$(proxy v1 p.example.com "${tk#https://p.example.com:18443}" -o /dev/null -D - | tr -d '\r')
echo "$back" | grep -iq '^location: /deep/path?q=1' && pass "the ticket is taken and the browser returns to the original path" || fail "accept: $back"
echo "$back" | grep -i '^set-cookie: __Host-gate=' | grep -iq 'secure' && echo "$back" | grep -i '^set-cookie: __Host-gate=' | grep -iq 'httponly' && echo "$back" | grep -i '^set-cookie: __Host-gate=' | grep -iq 'samesite=lax' && pass "the gate cookie is Secure, HttpOnly, SameSite=Lax" || fail "cookie flags: $back"
p1=$(proxy v1 p.example.com '/deep/path?q=1' -H 'Remote-User: forged')
echo "$p1" | grep -q '^stub host=p.example.com' && pass "with the gate session the protected route answers" || fail "protected route: $p1"
echo "$p1" | grep -q 'remote-user="dev"' && pass "the upstream gets Remote-User from the gate, not the forged one" || fail "remote-user: $p1"
echo "$p1" | grep -q '__Host-gate' && fail "the gate cookie reached the upstream: $p1" || pass "the gate cookie never reaches the upstream"
echo "$p1" | grep -q 'gate-secret=""' && pass "the gate secret never reaches the upstream" || fail "secret leaked: $p1"

echo "== where a request comes from: the host's own pages, links and programs pass, a page of another address does not"
own="https://p.example.com:18443"; other="https://open.example.com:18443"
from() { local want=$1 what=$2; shift 2; local c; c=$(status v1 p.example.com /x "$@"); [ "$c" = "$want" ] && pass "$what: $c" || fail "$what: $c instead of $want"; }
from 200 "a program that says nothing" -X POST -d a=b
from 200 "a window of the desk" -H 'Sec-Fetch-Site: same-site' -H 'Sec-Fetch-Mode: navigate' -H 'Sec-Fetch-Dest: iframe'
from 200 "the app's own form" -X POST -d a=b -H "Origin: $own" -H 'Sec-Fetch-Site: same-origin'
from 200 "the app's own script" -H "Origin: $own" -H 'Sec-Fetch-Mode: cors'
from 403 "a form of a neighbour" -X POST -d a=b -H "Origin: $other" -H 'Sec-Fetch-Site: same-site'
from 403 "a script of a neighbour" -H "Origin: $other" -H 'Sec-Fetch-Site: same-site' -H 'Sec-Fetch-Mode: cors'
ws=(--http1.1 -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==')
from 200 "the app's own socket (the stub answers it as a page)" "${ws[@]}" -H "Origin: $own"
from 403 "a socket of a neighbour" "${ws[@]}" -H "Origin: $other"
from 403 "a socket of a sealed frame" "${ws[@]}" -H 'Origin: null'

echo "== a second browser, a replayed ticket, a ticket planted in another browser"
[ "$(status v3 p.example.com /)" = "302" ] && pass "a second browser without a session does not pass" || fail "second browser passed"
rp=$(proxy v4 p.example.com "${tk#https://p.example.com:18443}" -o /dev/null -D - | tr -d '\r' | grep -i '^location:' | cut -d' ' -f2-)
case "$rp" in "$BASE/gate-denied/"*) pass "a replayed ticket is refused (it works once): ${rp#$BASE/gate-denied/}";; *) fail "replay: $rp";; esac
loc2=$(location v5 p.example.com /)
tk2=$(ticket "$loc2")
planted=$(proxy v6 p.example.com "${tk2#https://p.example.com:18443}" -o /dev/null -D - | tr -d '\r' | grep -i '^location:' | cut -d' ' -f2-)   # a browser that holds no nonce
case "$planted" in "$BASE/gate-denied/"*) pass "a ticket planted in a browser without its nonce is refused: ${planted#$BASE/gate-denied/}";; *) fail "planted: $planted";; esac
tk3=$(ticket "$loc2")
proxy v7 p.example.com / -o /dev/null; wrong=$(proxy v7 p.example.com "${tk3#https://p.example.com:18443}" -o /dev/null -D - | tr -d '\r' | grep -i '^location:' | cut -d' ' -f2-)   # a browser with ANOTHER nonce
case "$wrong" in "$BASE/gate-denied/"*) pass "a ticket with the wrong nonce is refused: ${wrong#$BASE/gate-denied/}";; *) fail "wrong nonce: $wrong";; esac
[ "$(status v1 p.example.com /)" = "200" ] && pass "the first browser still has its session" || fail "first browser lost its session"

echo "== the doors of the gate are closed from outside"
[ "$(status v8 p.example.com /api/gate/check?route=$R)" = "404" ] && [ "$(status v8 open.example.com /api/gate/accept)" = "404" ] && pass "through the proxy /api/gate/* answers 404 on every host" || fail "gate door reachable through the proxy"
SECRET=$(docker compose exec -T caddy-test cat /run/caddy/secrets/GATE_SECRET); R=$(docker compose exec -T db psql -U app -d app -Atc 'select id from routes where protected limit 1')
[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/api/gate/check?route=$R")" = "401" ] && [ "$(curl -s -o /dev/null -w '%{http_code}' -H 'X-Gate-Secret: nope' "$BASE/api/gate/check?route=$R")" = "401" ] && pass "straight at the app, without or with a wrong secret: 401" || fail "gate door open at the app"
[ "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" -H 'X-Base: 1' "$BASE/api/gate/check?route=$R")" = "401" ] && pass "a signed-in session does not open the door (the cookie never counts there)" || fail "session opened the gate door"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H "X-Gate-Secret: $SECRET" -H 'X-Gate-Host: p.example.com:18443' "$BASE/api/gate/check?route=$R")" = "302" ] && pass "with the secret (what only the proxy has) the door answers" || fail "door with the secret"
api GET /api/proxy/status | grep -q "$SECRET" && fail "the secret is in an answer" || pass "the secret is in no answer of the API"
docker compose exec -T caddy-test sh -c "wget -qO- --no-check-certificate http://localhost:2019/ 2>/dev/null; true" >/dev/null
curl -s -b "$JAR" "$BASE/api/revisions" | grep -q "$SECRET" && fail "the secret is in the revisions" || pass "the secret is not in the stored revisions (the configuration only names the file)"
docker compose logs caddy-app 2>&1 | grep -q "$SECRET" && fail "the secret is in the app's log" || pass "the secret is not in the app's log"

echo "== sign-out at the app closes the gate at the next request"
[ "$(status v1 p.example.com /)" = "200" ] && curl -s -o /dev/null -b "$JAR" -H "X-Base: 1" -H "Origin: $BASE" -d "" -X POST "$BASE/sign-out" && c=$(status v1 p.example.com /) && [ "$c" = "302" ] && pass "after sign-out the same browser is sent to sign in again" || fail "gate stayed open after sign-out (status $c)"

echo "== the app is stopped: protected routes stay closed, open ones keep answering"
sleep $((31 - $(date +%s) % 30))   # the one-time code of the account may be used once per 30 seconds
rm -f /tmp/caddy-dev-login/jar; JAR=$(dev/login.sh)
tk4=$(ticket "$(location w1 p.example.com /)"); proxy w1 p.example.com "${tk4#https://p.example.com:18443}" -o /dev/null
[ "$(status w1 p.example.com /)" = "200" ] && pass "(a fresh session passes)" || fail "fresh session"
docker compose stop caddy-app >/dev/null 2>&1; sleep 1
c=$(status w1 p.example.com /); [ "$c" != "200" ] && pass "with the app down the protected route is closed (status $c), even with a session" || fail "protected route answered without the app"
[ "$(status w2 open.example.com /)" = "200" ] && pass "the open route keeps answering" || fail "open route down"
docker compose start caddy-app >/dev/null 2>&1; sleep 7

echo "== failed hand-offs are limited"
for i in $(seq 1 40); do [ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/sign-in")" = 200 ] && break; sleep 3; done   # the app was started again just before
# the hand-off sends the browser it refuses to the page that says why (/gate-denied/<code>): a limited address is sent to the page of gate.too_many, which answers 429
n=0; for i in $(seq 1 25); do l=$(location v9 p.example.com "/__gate/accept?t=wrong$i"); case "$l" in */gate-denied/gate.too_many) n=$((n+1));; esac; done
[ $n -gt 0 ] && pass "failed hand-offs are limited per address ($n of 25 were sent to the page of gate.too_many)" || fail "no rate limit on accept"
[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/gate-denied/gate.too_many")" = "429" ] && pass "and that page answers 429" || fail "the page of too_many"

echo
if [ $fails = 0 ]; then echo "ALL OK"; else echo "$fails FAILED"; fi
exit $fails
