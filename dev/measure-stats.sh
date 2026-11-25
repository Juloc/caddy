#!/usr/bin/env bash
# Development only: the numbers of the statistics budget (ARCHITECTURE.md, section 6), measured on the test stack with made-up traffic.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && ... up -d --build     then   dev/measure-stats.sh
# Environment (this script only): IDLE=seconds of idle measurement (default 300), RPS (default 100), LOAD=seconds (default 120), BACKLOG=lines (default 1000000).
# The CPU of the app is read from the process itself (/api/stats/reader: TotalProcessorTime), twice, so the share is exact for the interval.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh)
IDLE=${IDLE:-300}; RPS=${RPS:-100}; LOAD=${LOAD:-120}; BACKLOG=${BACKLOG:-1000000}
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
reader() { api GET /api/stats/reader; }
cpu() { reader | field 'd["process"]["cpuMs"]'; }
rss() { reader | field 'd["process"]["workingSetBytes"]'; }
lines() { reader | field 'd["meters"]["lines"]'; }
now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }
# runs a command, samples the working set every 5 s, prints "cpu_share_percent peak_rss_mb lines_counted seconds"
measure() {
  local label=$1; shift
  local c0 t0 l0; c0=$(cpu); t0=$(now_ms); l0=$(lines); local peak=0
  "$@" &
  local pid=$!
  while kill -0 $pid 2>/dev/null; do local r; r=$(rss); [ "${r:-0}" -gt "$peak" ] && peak=$r; sleep 5; done
  wait $pid 2>/dev/null
  sleep 12   # the reader's next wake-up after the last line
  local c1 t1 l1; c1=$(cpu); t1=$(now_ms); l1=$(lines)
  python3 - "$label" "$c0" "$c1" "$t0" "$t1" "$l0" "$l1" "$peak" <<'PY'
import sys
l,c0,c1,t0,t1,l0,l1,peak=sys.argv[1],*map(int,sys.argv[2:8]),int(sys.argv[8])
sec=(t1-t0)/1000
print("RESULT %-34s cpu %.2f %% of one core over %.0f s (%d ms) | peak working set %.0f MB | lines counted %d" % (l,(c1-c0)/(t1-t0)*100,sec,c1-c0,peak/1048576,l1-l0))
PY
}

echo "== set-up: a route on app.example.com"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
if [ "$(api GET /api/routes | grep -c '"label":"app"')" = "0" ]; then
  P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
  D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"wildcard\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
  api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
fi
dg=$(api POST /api/proxy/preview | field 'd["digest"]'); api POST /api/proxy/apply "{\"expect\":\"$dg\",\"acceptDrift\":true}" | field 'd["state"]'
sleep 15
echo "idle baseline: reader $(reader | cut -c1-200)"

echo "== 1. interface closed, no new log lines ($IDLE s)"
measure "idle" sleep "$IDLE"

echo "== 2. interface closed, $RPS requests per second through the proxy for $LOAD s"
measure "load $RPS/s" python3 dev/loadgen.py http "$RPS" "$LOAD"

echo "== 6. the same with the live log open"
( curl -s -N -m $((LOAD)) -b "$JAR" "$BASE/api/stats/live" >/dev/null ) &
measure "load $RPS/s + live log" python3 dev/loadgen.py http "$RPS" "$LOAD"
wait

echo "== 3. backlog of $BACKLOG lines appended to the access log at once"
SIZE0=$(docker compose exec -T caddy-test sh -c 'wc -c < /var/log/caddy/access.json' | tr -d '\r')
python3 dev/loadgen.py lines "$BACKLOG" 3 | docker compose exec -T caddy-test sh -c 'cat >> /var/log/caddy/access.json'
SIZE1=$(docker compose exec -T caddy-test sh -c 'wc -c < /var/log/caddy/access.json' | tr -d '\r')
echo "      appended $(( (SIZE1 - SIZE0) / 1048576 )) MB"
C0=$(cpu); T0=$(now_ms); L0=$(lines); PEAK=0
while :; do
  L=$(lines); R=$(rss); [ "${R:-0}" -gt "$PEAK" ] && PEAK=$R
  [ $((L - L0)) -ge "$BACKLOG" ] && break
  [ $(( $(now_ms) - T0 )) -gt 1800000 ] && { echo "      gave up after 30 minutes at $((L - L0)) lines"; break; }
  sleep 5
done
C1=$(cpu); T1=$(now_ms); L1=$(lines)
python3 - "$C0" "$C1" "$T0" "$T1" "$L0" "$L1" "$PEAK" <<'PY'
import sys
c0,c1,t0,t1,l0,l1,peak=map(int,sys.argv[1:8])
print("RESULT backlog: %d lines in %.0f s | cpu %.1f %% of one core | peak working set %.0f MB" % (l1-l0,(t1-t0)/1000,(c1-c0)/(t1-t0)*100,peak/1048576))
PY

echo "== 4. condensing: the size check and the fold, now"
echo "      $(api POST /api/stats/maintain)"
echo "== 5. storage"
reader | python3 -c '
import sys,json
d=json.load(sys.stdin); s=d["sizes"]; m=d["meters"]
print("RESULT storage: level 1 %.1f MB for %d single requests = %.0f MB per million | level 2 %.2f MB | level 3 %.2f MB | dictionary %.1f MB | %d day partitions" % (s["level1"]/1048576, m["rows"], s["level1"]/1048576/max(m["rows"],1)*1e6, s["level2"]/1048576, s["level3"]/1048576, s["dictionary"]/1048576, s["level1Days"]))'
docker compose exec -T db psql -U app -d app -At -c "select 'RESULT rows: hourly ' || count(*) || ' (' || pg_size_pretty(pg_total_relation_size('stat_hourly')) || '), daily ' || (select count(*) from stat_daily) || ', dictionary ' || (select count(*) from stat_dict) from stat_hourly"
