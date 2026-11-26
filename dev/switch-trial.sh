#!/usr/bin/env bash
# Development only: the switch and the way back, tried on the test stack with made-up data (docs/SWITCH.md).
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && ... up -d --build     then   dev/switch-trial.sh
# What it does: the fixture is imported and applied (the NEW Caddy, port 18443); an OLD Caddy (the Caddyfile the old app generated for the fixture) holds the stand-in
# production port 19443; a prober asks it ten times a second; then the old one is stopped and the new one takes 19443 (the switch), then the way back.
# It prints the gap of each move and whether the same requests were answered the same way before, after the switch and after the way back.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
D="docker compose -f docker-compose.yml -f dev/test-caddy.yml"
JAR=$(dev/login.sh)
IMG=${CADDY_IMAGE:-caddy-caddy-test}; NET=${COMPOSE_NETWORK:-caddy_default}
PORT=19443
fails=0; pass() { echo "PASS  $*"; }; fail() { echo "FAIL  $*"; fails=$((fails+1)); }
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }
cleanup() { docker rm -f old-caddy >/dev/null 2>&1; [ "$PROBE" -gt 0 ] && kill $PROBE 2>/dev/null; }   # never "kill 0": that is the whole process group
PROBE=0; trap cleanup EXIT; cleanup

ask() {   # ask HOST PATH -> "status|location|body"
  local h=/tmp/sw-h.$$ out status body loc
  out=$(curl -sk -m 5 --resolve "$1:$PORT:127.0.0.1" "https://$1:$PORT$2" -D $h -w '\n%{http_code}' 2>/dev/null) || { echo "none||"; rm -f $h; return; }
  status=${out##*$'\n'}; body=${out%$'\n'*}
  loc=$(tr -d '\r' < $h | grep -i '^location:' | head -1 | cut -d' ' -f2-); rm -f $h
  echo "$status|$loc|$(echo "$body" | sed -E "s/:(18443|$PORT)//g" | tr '\n' ' ')"
}
CASES=$'app.example.com /\napp.example.com /x\napp.example.com /api/v1\nold.example.com /deep/path?a=1\nhello.example.com /\nplain.example.org /'
snapshot() { while read -r host path; do [ -n "$host" ] && echo "$host $path => $(ask "$host" "$path")"; done <<<"$CASES"; }

echo "== set-up: the fixture imported and applied on the new Caddy"
$D exec -T db psql -U app -d app -c "drop database if exists old_fixture" -c "create database old_fixture" >/dev/null
$D exec -T db psql -U app -d old_fixture -q < dev/fixtures/old-app.sql >/dev/null 2>&1
PW=$($D exec -T app cat /run/db-secret/password)
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
body="{\"host\":\"db\",\"port\":5432,\"database\":\"old_fixture\",\"user\":\"app\",\"password\":\"$PW\"}"
api POST /api/import/run "$body" >/dev/null
for id in $(api GET /api/dns-providers | field '" ".join(p["id"] for p in d["items"])'); do
  api PUT /api/dns-providers/$id '{"label":"main","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"trial-key","apiPassword":"trial-pass"}' >/dev/null; done
dg=$(api POST /api/proxy/preview | field 'd["digest"]'); st=$(api POST /api/proxy/apply "{\"expect\":\"$dg\",\"acceptDrift\":true}" | field 'd["state"]')
[ "$st" = "applied" ] && pass "the imported data is applied to the new Caddy" || fail "apply: $st"

echo "== the OLD Caddy holds the stand-in production port $PORT"
docker run -d --name old-caddy --network "$NET" -p 127.0.0.1:$PORT:443 --sysctl net.ipv4.ip_unprivileged_port_start=0 \
  --tmpfs /data:uid=1900,gid=1900 --tmpfs /config:uid=1900,gid=1900 -v "$(realpath dev/fixtures/old-app.Caddyfile)":/etc/caddy/Caddyfile:ro \
  "$IMG" run --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null
sleep 6
BEFORE=$(snapshot); echo "$BEFORE" | sed 's/^/      before: /'
echo "$BEFORE" | grep -q "=> none" && fail "the old Caddy does not answer" || pass "the old Caddy answers all six requests"

echo "== a prober asks ten times a second (a line per answer: time and status)"
: > /tmp/switch-probe.log
( while :; do t=$(now_ms); c=$(curl -sk -m 1 -o /dev/null -w '%{http_code}' --resolve app.example.com:$PORT:127.0.0.1 "https://app.example.com:$PORT/x" 2>/dev/null); echo "$t ${c:-000}" >> /tmp/switch-probe.log; sleep 0.1; done ) &
PROBE=$!
sleep 2

echo "== THE SWITCH: stop the old Caddy, the new one takes the port"
T0=$(now_ms)
docker stop -t 5 old-caddy >/dev/null
$D -f dev/switch-trial.yml up -d --no-deps --force-recreate caddy-test >/dev/null 2>&1
T1=0; for i in $(seq 1 300); do [ "$(curl -sk -m 1 -o /dev/null -w '%{http_code}' --resolve app.example.com:$PORT:127.0.0.1 "https://app.example.com:$PORT/x" 2>/dev/null)" = "200" ] && { T1=$(now_ms); break; }; sleep 0.1; done
[ "$T1" -gt 0 ] && echo "      first answer of the new Caddy on $PORT after $((T1 - T0)) ms (from the stop of the old one)" && pass "the new Caddy took the port and answers from its saved configuration" || fail "the new Caddy did not answer on $PORT"
GAP_SWITCH=$((T1 - T0))
sleep 3
AFTER=$(snapshot); echo "$AFTER" | sed 's/^/      after the switch: /'
[ "$AFTER" = "$BEFORE" ] && pass "the same six requests are answered the same way (status, Location, body)" || { fail "the answers differ after the switch"; diff <(echo "$BEFORE") <(echo "$AFTER") | sed 's/^/      /'; }
[ "$($D exec -T app dotnet Caddy.dll health >/dev/null 2>&1; echo $?)" = "0" ] && pass "the app is still healthy and the apply history is intact" || fail "app health"

echo "== THE WAY BACK: the new Caddy lets go of the port, the old one comes back"
T2=$(now_ms)
$D up -d --no-deps --force-recreate caddy-test >/dev/null 2>&1      # without the trial's port: 19443 is free again
docker start old-caddy >/dev/null
T3=0; for i in $(seq 1 300); do [ "$(curl -sk -m 1 -o /dev/null -w '%{http_code}' --resolve app.example.com:$PORT:127.0.0.1 "https://app.example.com:$PORT/x" 2>/dev/null)" = "200" ] && { T3=$(now_ms); break; }; sleep 0.1; done
[ "$T3" -gt 0 ] && echo "      first answer of the old Caddy on $PORT after $((T3 - T2)) ms" && pass "the old Caddy answers on the port again" || fail "the old Caddy did not answer"
GAP_BACK=$((T3 - T2))
sleep 4
BACK=$(snapshot); echo "$BACK" | sed 's/^/      after the way back: /'
[ "$BACK" = "$BEFORE" ] && pass "the same six requests are answered the same way as before the switch" || { fail "the answers differ after the way back"; diff <(echo "$BEFORE") <(echo "$BACK") | sed 's/^/      /'; }
[ "$(curl -sk -m 3 -o /dev/null -w '%{http_code}' --resolve app.example.com:18443:127.0.0.1 https://app.example.com:18443/x)" = "200" ] && pass "and the new Caddy still answers on its own port (the new stack was not harmed, a second try is possible)" || fail "the new Caddy on 18443"

[ "$PROBE" -gt 0 ] && kill $PROBE 2>/dev/null; PROBE=0
python3 - <<'PY'
import collections
rows=[l.split() for l in open('/tmp/switch-probe.log') if len(l.split())==2]
bad=[(int(t),c) for t,c in rows if c!='200']
runs=[]; 
for t,c in bad:
    if runs and t-runs[-1][1]<=400: runs[-1][1]=t
    else: runs.append([t,t])
print("      the prober made %d requests; %d were not answered 200; the failures form %d gap(s): %s" % (len(rows),len(bad),len(runs),", ".join("%d ms"%(b-a+100) for a,b in runs)))
PY
echo "      gap at the switch (stop of old to first answer of new): ${GAP_SWITCH} ms; gap on the way back: ${GAP_BACK} ms"
[ $fails -eq 0 ] && echo "ALL OK" || { echo "$fails FAILED"; exit 1; }
