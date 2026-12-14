#!/usr/bin/env bash
# Development only: a believable home-lab demo on the test stack, for the screenshots in docs/screenshots/ and for looking around.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build
#   dev/demo.sh            (about ten minutes: the traffic goes into the log in small pieces)
# Everything is made up: example.com / example.org / example.net, private addresses of a made-up LAN (192.168.10.x), documentation addresses for clients,
# the fake DNS provider and the block-list fixtures of the test stack. Nothing here talks to the internet. Run it once on a fresh stack (it is not idempotent).
# The traffic part (dev/demo-traffic.py) writes access-log lines of the last days into the test Caddy's log so the statistics have curves.
# Base 1.0: everything is made through the pages' forms (dev/forms.sh); the JSON addresses that stay (the apply, the blocks, the shield, the door of the apps, the reader's status) are used where they are the way.
set -eu
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
DC="docker compose -f docker-compose.yml -f dev/test-caddy.yml"
JAR=$(dev/login.sh)
. dev/forms.sh
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
fake() { curl -s -X POST "http://127.0.0.1:18053/_ctl/$1" ${2:+-d "$2"}; }
apply() { local d; d=$(api POST /api/proxy/preview | field 'd["digest"]'); api POST /api/proxy/apply "{\"expect\":\"$d\",\"acceptDrift\":true}" | field 'd.get("state") or d'; }
say() { echo "== $*"; }

say "settings (the test stack's own addresses)"
setting acme.issuer internal
setting gate.appUrl "$BASE"
setting gate.publicPort 18443
setting ddns.servicesV4 $'http://fake-dns:8053/ipa\nhttp://fake-dns-b:8053/ipb'
fake ip '{"A":"198.51.100.7","B":"198.51.100.7"}' >/dev/null

say "the zones of the fake DNS provider"
fake zone/example.com '[
 {"hostname":"www","type":"CNAME","destination":"example.com."},
 {"hostname":"@","type":"TXT","destination":"v=spf1 -all"},
 {"hostname":"@","type":"MX","priority":"10","destination":"mail.example.net"},
 {"hostname":"mail","type":"CNAME","destination":"mail.example.net."},
 {"hostname":"vpn","type":"A","destination":"198.51.100.7"},
 {"hostname":"_acme-challenge","type":"TXT","destination":"challenge-token"}]' >/dev/null
fake zone/example.org '[{"hostname":"@","type":"TXT","destination":"v=spf1 -all"},{"hostname":"www","type":"CNAME","destination":"example.org."}]' >/dev/null

say "provider and domains"
step_up
P=$(row_id /providers "Home DNS provider" /providers/)
if [ -z "$P" ]; then
  form /providers/new --data-urlencode "label=Home DNS provider" --data-urlencode customerNumber=1 --data-urlencode endpoint=http://fake-dns:8053/ --data-urlencode apiKey=demo-key --data-urlencode apiPassword=demo-pass >/dev/null
  P=$(row_id /providers "Home DNS provider" /providers/)
fi
form /domains/new --data-urlencode name=example.com --data-urlencode certPlan=wildcard --data-urlencode coverApex=1 --data-urlencode challenge=dns --data-urlencode "dnsProviderId=$P" >/dev/null
D=$(echo "$LOC" | uuid_of)
form "/domains/$D/edit" --data-urlencode name=example.com --data-urlencode certPlan=wildcard --data-urlencode coverApex=1 --data-urlencode challenge=dns --data-urlencode "dnsProviderId=$P" --data-urlencode extraWildcards=os >/dev/null
form /domains/new --data-urlencode name=example.org --data-urlencode certPlan=single --data-urlencode challenge=dns --data-urlencode "dnsProviderId=$P" >/dev/null
O=$(echo "$LOC" | uuid_of)
echo "      example.com $D, example.org $O"

say "routes"
route() { # domain label host port [extra --data-urlencode ...]
  local d=$1 l=$2 h=$3 p=$4; shift 4
  [ "$(route_make "$d" "$l" proxy --data-urlencode "upstreamHost=$h" --data-urlencode "upstreamPort=$p" "$@")" = 303 ] || echo "      FAILED $l: $(head -c 200 "$PAGE")"
}
route $D photos 192.168.10.21 2283 --data-urlencode "note=Photo library"
route $D notes 192.168.10.22 3000 --data-urlencode "note=Notes and todo lists"
route $D recipes 192.168.10.22 9925
route $D media 192.168.10.23 8096 --data-urlencode "note=Films and music"
route $D home 192.168.10.30 8123 --data-urlencode "note=Home automation"
route $D git 192.168.10.24 3001 --data-urlencode abroadPath=/api/hooks/deploy --data-urlencode "note=Git server; its deploy hook is called by the CI runners"
route $D docs 192.168.10.22 8000
route $D status 192.168.10.25 3001
route $D nas.os 192.168.10.5 5001 --data-urlencode upstreamTls=1 --data-urlencode upstreamTlsSkipVerify=1 --data-urlencode "note=The NAS web interface"
route $D router.os 192.168.10.1 443 --data-urlencode upstreamTls=1 --data-urlencode upstreamTlsSkipVerify=1
route $D printer.os 192.168.10.7 80
route $D grafana 192.168.10.26 3000 --data-urlencode access=login --data-urlencode "note=Only after signing in"
route $O blog 192.168.10.27 2368 --data-urlencode "note=The family blog"
route $O wiki 192.168.10.27 8081
route_make $D old-blog redirect --data-urlencode 'redirectTarget=https://blog.example.org{uri}' --data-urlencode redirectPermanent=1 --data-urlencode "note=The blog moved to example.org" >/dev/null
route_make $D hello answer --data-urlencode answerStatus=200 --data-urlencode 'answerBody=Nothing to see here, but the proxy is up.' --data-urlencode "note=A fixed answer" >/dev/null
echo "      $(curl -s -b "$JAR" "$BASE/routes" | grep -o '/routes/[0-9a-f]\{8\}-[0-9a-f-]\{27\}"' | sort -u | wc -l) routes"

say "DDNS jobs (the fake address services answer 198.51.100.7)"
for n in @ '*' vpn; do
  [ "$(ddns_make $D "$n" 300)" = 303 ] || echo "      job $n refused"
done
ddns_make $O @ 300 >/dev/null || true

say "first apply, then the proxy's own address as a trusted front proxy (the demo clients arrive as X-Forwarded-For)"
echo "      $(apply)"
for i in 1 2 3 4 5 6 7 8; do curl -sk -o /dev/null --resolve photos.example.com:18443:127.0.0.1 "https://photos.example.com:18443/"; sleep 2; $DC exec -T caddy-test sh -c "test -s /run/caddy/logs/access.json" && break; done
GW=$($DC exec -T caddy-test sh -c 'tail -n 3 /run/caddy/logs/access.json' | python3 -c "
import sys,json
for l in reversed(sys.stdin.read().splitlines()):
    try: print(json.loads(l)['request']['remote_ip']); break
    except Exception: pass")
echo "      the proxy sees: $GW"
proxies_set "$GW"

say "protection: a few blocks with reasons, block lists on, two countries"
api POST /api/blocks '{"address":"203.0.113.77","reason":"Scanner probing /wp-login.php and /.env","minutes":10080}' >/dev/null
api POST /api/blocks '{"address":"203.0.113.190","reason":"Password guessing against the git login","minutes":1440}' >/dev/null
api POST /api/blocks '{"address":"198.51.100.222","reason":"Crawler ignoring robots.txt","minutes":43200}' >/dev/null
api POST /api/blocks '{"address":"2001:db8:bad::17","reason":"Port scan, many 404 in a minute","minutes":4320}' >/dev/null
never_add 198.51.100.10 Office
api POST /api/shield/refresh >/dev/null
countries_set block countries="CN RU"
echo "      apply: $(apply)"

say "an app of the family asks for routes (the grant 'pages', two routes made by the app)"
grant_make pages Pages 192.168.10.40 8090 "$D"   # (extra maxRoutes/newNamesPerDay fields would be a second value of the same field: the form refuses that with a 422)
for h in garden.example.com trip-2026.example.com; do
  curl -s -o /dev/null -X PUT -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' -d '{"protected":false}' "$BASE/api/apps/v1/routes/$h"
done
echo "      waiting for the app's apply (up to 90 s)"
for i in $(seq 1 45); do [ "$(curl -s -b "$JAR" "$BASE/routes" | grep -c 'garden.example.com\|trip-2026.example.com')" -ge 2 ] && [ "$(api GET /api/proxy/status | field 'd["pendingChanges"]')" = 0 ] && break; sleep 2; done
echo "      final apply: $(apply)"

TMP=$(mktemp -d)
say "traffic of the last 14 days (backdated access-log lines), then a few real requests"
# in small pieces: a batch of 2 MB with many days in it ran the statistics file out of its 256 MB (found while making this demo); the reader takes one piece per cycle
python3 dev/demo-traffic.py > "$TMP/lines"
split -l 400 "$TMP/lines" "$TMP/part."
SIZE=$($DC exec -T caddy-test sh -c 'wc -c < /run/caddy/logs/access.json')
for f in "$TMP"/part.*; do
  $DC exec -T -u 0 caddy-test sh -c 'cat >> /run/caddy/logs/access.json' < "$f"
  SIZE=$((SIZE + $(wc -c < "$f")))
  for i in $(seq 1 60); do [ "$(api GET /api/stats/reader | field 'd["meters"]["offset"]')" -ge "$SIZE" ] && break; sleep 0.5; done
done
rm -rf "$TMP"
python3 dev/demo-traffic.py events | $DC exec -T -u 0 caddy-test sh -c 'cat >> /run/caddy/guard/events.json'   # the guard's log of refused requests (the protection page)
for h in photos notes media home git; do curl -sk -o /dev/null --resolve $h.example.com:18443:127.0.0.1 "https://$h.example.com:18443/"; done
echo "done. look at $BASE"
