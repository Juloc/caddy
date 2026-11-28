#!/usr/bin/env bash
# Development only: the numbers of the budget (docs/BUILD-PLAN.md phase 6, ARCHITECTURE.md section 6), measured on the test stack with made-up traffic. It prints PASS or FAIL per target.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml down -v && ... up -d --build     then   dev/measure.sh
# Environment (this script only): IDLE=seconds of idle measurement (default 300), LIVE=seconds per live-stream window (default 120), RPS (default 100),
#   LOAD=seconds of load (default 120), BACKLOG=lines (default 1000000).
# CPU is read from /proc/<pid>/stat of the app process (inside its container), twice, so the share is exact for the interval; the app is not asked (see cpu()).
# MEMORY IS REPORTED IN TWO NUMBERS, ALWAYS: the working set / RSS (what /api/stats/reader and `ps` show) and the ANONYMOUS memory (RssAnon of the app process,
# read inside the container from /proc/<pid>/status). The app links DuckDB, whose library and the .NET runtime are file-backed pages the kernel can drop and share;
# RSS counts them, anonymous memory does not. The 80 MB target of the app is therefore JUDGED ON THE ANONYMOUS MEMORY (the RSS is printed beside it, not hidden).
# PostgreSQL is judged on its processes' memory counted without double counting (see dbmem); the plain sum of RSS is printed beside it.
set -u
cd "$(dirname "$0")/.."
BASE=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh)
IDLE=${IDLE:-300}; LIVE=${LIVE:-120}; RPS=${RPS:-100}; LOAD=${LOAD:-120}; BACKLOG=${BACKLOG:-1000000}
DC="docker compose -f docker-compose.yml -f dev/test-caddy.yml"
FAILS=0
api() { curl -s -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X "$1" "$BASE$2" ${3:+-d "$3"}; }
field() { python3 -c "import sys,json; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
reader() { api GET /api/stats/reader; }
# CPU and memory are read from /proc inside the app container, NOT through the app: asking /api/stats/reader is work for the app itself
# (it reads the file's sizes) and would spoil exactly the idle numbers it is meant to measure. Only the line counter comes from the app.
# the .NET host's pid in the app container
apppid() { $DC exec -T caddy-app sh -c 'for p in /proc/[0-9]*; do n=$(cat $p/comm 2>/dev/null); case "$n" in dotnet|Caddy|caddy-app) echo ${p#/proc/}; exit;; esac; done' 2>/dev/null | tr -d '\r'; }
APP_PID=$(apppid)
pid() { [ -n "$APP_PID" ] || APP_PID=$(apppid); echo "$APP_PID"; }
# user + system time of the process in ms (fields 14 and 15 of /proc/<pid>/stat, in clock ticks); the comm field has no spaces here
cpu() { $DC exec -T caddy-app sh -c "awk -v hz=\$(getconf CLK_TCK) '{print int((\$14+\$15)*1000/hz)}' /proc/$(pid)/stat" 2>/dev/null | tr -d '\r'; }
rss() { $DC exec -T caddy-app sh -c "awk '/^VmRSS/{print \$2*1024}' /proc/$(pid)/status" 2>/dev/null | tr -d '\r'; }
lines() { reader | field 'd["meters"]["lines"]'; }
now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }
# RssAnon in bytes of the app's process (the one that is not the shell: the .NET host), read inside the app container
anon() { $DC exec -T caddy-app sh -c 'for p in /proc/[0-9]*; do n=$(cat $p/comm 2>/dev/null); case "$n" in dotnet|Caddy|caddy-app) awk "/^RssAnon/{print \$2*1024}" $p/status; exit;; esac; done' 2>/dev/null | tr -d '\r'; }
# PostgreSQL: all its processes inside the db container, from /proc/<pid>/status. "docker stats" is useless on this machine (every container shows the whole VM's cgroup).
# dbmem prints "real naive" in bytes. naive = the sum of VmRSS (what ps shows; counts the shared buffers and the binary once per process).
# real = the sum of RssAnon + the largest RssShmem (shared buffers, once) + the largest RssFile (the binary and libraries, once). The target is judged on real.
dbmem() { $DC exec -T db sh -c 'for p in /proc/[0-9]*; do awk "/^(Name|VmRSS|RssAnon|RssFile|RssShmem):/{printf \"%s \", \$2} END{print \"\"}" $p/status; done' | tr -d '\r' | awk '$1=="postgres"{n+=$2;a+=$3;if($4>f)f=$4;if($5>s)s=$5} END{printf "%d %d\n", (a+f+s)*1024, n*1024}'; }
mb() { python3 -c "print('%.0f' % (${1:-0}/1048576))"; }
verdict() { # label, ok(0/1), text
  if [ "$2" = 1 ]; then echo "PASS  $1: $3"; else echo "FAIL  $1: $3"; FAILS=$((FAILS+1)); fi
}
share() { python3 -c "print('%.3f' % (($2-$1)/($4-$3)*100))" ; }   # cpu0 cpu1 t0 t1 -> percent of one core

# runs a command, samples RSS and anonymous memory every 5 s; sets M_CPU M_SEC M_LINES M_PEAKRSS M_PEAKANON (MB) after a 12 s wait for the reader's next wake-up
measure() {
  local c0 t0 l0 pr=0 pa=0; c0=$(cpu); t0=$(now_ms); l0=$(lines)
  "$@" > /tmp/measure-cmd.out 2>&1 &
  local pid=$!
  while kill -0 $pid 2>/dev/null; do
    local r a; r=$(rss); a=$(anon)
    [ "${r:-0}" -gt "$pr" ] && pr=$r; [ "${a:-0}" -gt "$pa" ] && pa=$a; sleep 5
  done
  wait $pid 2>/dev/null
  sleep 12
  local c1 t1 l1 r a; c1=$(cpu); t1=$(now_ms); l1=$(lines); r=$(rss); a=$(anon)
  [ "${r:-0}" -gt "$pr" ] && pr=$r; [ "${a:-0}" -gt "$pa" ] && pa=$a
  M_CPU=$(share "$c0" "$c1" "$t0" "$t1"); M_SEC=$(( (t1-t0)/1000 )); M_LINES=$((l1-l0)); M_PEAKRSS=$(mb "$pr"); M_PEAKANON=$(mb "$pa")
}

echo "== set-up: a route on app.example.com"
api PUT /api/instance-settings/acme.issuer '{"value":"internal"}' >/dev/null
if [ "$(api GET /api/routes | grep -c '"label":"app"')" = "0" ]; then
  P=$(api POST /api/dns-providers '{"label":"fake","customerNumber":"1","endpoint":"http://fake-dns:8053/","apiKey":"smoke-key","apiPassword":"smoke-pass"}' | field 'd["id"]')
  D=$(api POST /api/domains "{\"name\":\"example.com\",\"certPlan\":\"wildcard\",\"challenge\":\"dns\",\"dnsProviderId\":\"$P\"}" | field 'd["id"]')
  api POST /api/routes "{\"domainId\":\"$D\",\"label\":\"app\",\"kind\":\"proxy\",\"upstreamHost\":\"upstream-a\",\"upstreamPort\":9000}" >/dev/null
fi
dg=$(api POST /api/proxy/preview | field 'd["digest"]'); echo "apply: $(api POST /api/proxy/apply "{\"expect\":\"$dg\",\"acceptDrift\":true}" | field 'd["state"]')"
sleep 90   # DuckDB is closed after 45 s without work; the set-up above must not be in the idle numbers
echo "baseline: $(reader | cut -c1-200)"

echo "== 1. idle app, interface closed, no traffic ($IDLE s)"
C0=$(cpu); T0=$(now_ms); sleep "$IDLE"; C1=$(cpu); T1=$(now_ms); R=$(rss); A=$(anon)
IDLE_CPU=$(share "$C0" "$C1" "$T0" "$T1")
verdict "idle app CPU below 0.1 % of one core" "$(python3 -c "print(int($IDLE_CPU < 0.1))")" "$IDLE_CPU % over $(( (T1-T0)/1000 )) s"
verdict "idle app memory below 80 MB (judged on ANONYMOUS memory)" "$(python3 -c "print(int($A < 80*1048576))")" "anonymous $(mb "$A") MB | RSS / working set $(mb "$R") MB (file-backed runtime and DuckDB pages included, not judged)"

echo "== 2. PostgreSQL memory"
read -r DB DBN <<< "$(dbmem)"
verdict "PostgreSQL memory below 100 MB (shared parts counted once)" "$(python3 -c "print(int($DB < 100*1048576))")" "$(mb "$DB") MB | plain sum of RSS $(mb "$DBN") MB"

echo "== 3. an open live page ($LIVE s per stream, no other traffic)"
for S in overview "stats"; do
  C0=$(cpu); T0=$(now_ms)
  ( curl -s -N -m "$LIVE" -b "$JAR" "$BASE/api/live/$S" > /tmp/measure-live.out 2>&1 ) &
  sleep $((LIVE + 1)); wait
  C1=$(cpu); T1=$(now_ms); A=$(anon); R=$(rss)
  CPU=$(share "$C0" "$C1" "$T0" "$T1"); BYTES=$(wc -c < /tmp/measure-live.out)
  verdict "open live page /api/live/$S below 2 % of one core" "$(python3 -c "print(int($CPU < 2))")" "$CPU % over $((LIVE+1)) s ($BYTES bytes received) | anonymous $(mb "$A") MB, RSS $(mb "$R") MB"
done

echo "== 4. $RPS requests per second through the proxy for $LOAD s"
measure python3 dev/loadgen.py http "$RPS" "$LOAD"
echo "      generator: $(tail -1 /tmp/measure-cmd.out)"
echo "RESULT load $RPS/s: cpu $M_CPU % of one core over $M_SEC s | peak anonymous $M_PEAKANON MB, peak RSS $M_PEAKRSS MB | lines counted $M_LINES"
EXPECT=$((RPS*LOAD))
verdict "$RPS requests per second all counted (at least 95 %)" "$(python3 -c "print(int($M_LINES >= 0.95*$EXPECT))")" "$M_LINES of about $EXPECT lines"

echo "== 5. backlog of $BACKLOG lines appended to the access log at once"
api POST /api/stats/maintain >/dev/null; sleep 5
SZ0=$($DC exec -T caddy-app sh -c 'cat /data/stats.duckdb* 2>/dev/null | wc -c' | tr -d '\r')
# the clock starts before the lines are made: the reader is already working while the generator writes (the time includes the generator's first 20 s or so)
C0=$(cpu); T0=$(now_ms); L0=$(lines); PR=0; PA=0
python3 dev/loadgen.py lines "$BACKLOG" 3 | $DC exec -T caddy-test sh -c 'cat >> /run/caddy/logs/access.json' &
while :; do
  L=$(lines); R=$(rss); A=$(anon); [ "${R:-0}" -gt "$PR" ] && PR=$R; [ "${A:-0}" -gt "$PA" ] && PA=$A
  [ $((L - L0)) -ge "$BACKLOG" ] && break
  [ $(( $(now_ms) - T0 )) -gt 1800000 ] && { echo "      gave up after 30 minutes at $((L - L0)) lines"; break; }
  sleep 5
done
wait
C1=$(cpu); T1=$(now_ms); L1=$(lines)
echo "RESULT backlog: $((L1-L0)) lines in $(( (T1-T0)/1000 )) s | cpu $(share "$C0" "$C1" "$T0" "$T1") % of one core | peak anonymous $(mb "$PA") MB, peak RSS $(mb "$PR") MB"
verdict "backlog of $BACKLOG lines caught up within 30 minutes" "$(python3 -c "print(int($L1-$L0 >= $BACKLOG))")" "$(( (T1-T0)/1000 )) s (no numeric target; peak anonymous $(mb "$PA") MB, peak RSS $(mb "$PR") MB)"

echo "== 6. storage per million requests"
api POST /api/stats/maintain >/dev/null; sleep 5
SZ1=$($DC exec -T caddy-app sh -c 'cat /data/stats.duckdb* 2>/dev/null | wc -c' | tr -d '\r')
python3 - "$SZ0" "$SZ1" "$((L1-L0))" <<'PY'
import sys
s0,s1,n=map(int,sys.argv[1:4])
print("RESULT storage: stats.duckdb (and its write-ahead log) %.1f MB -> %.1f MB for %d lines = %.1f MB per million requests (no numeric target; PostgreSQL before: 116 MB)" % (s0/1048576,s1/1048576,n,(s1-s0)/1048576/max(n,1)*1e6))
PY
FAILED_CYCLES=$($DC logs caddy-app 2>&1 | grep -c "The access log reader failed")
verdict "the access log reader never failed during the run" "$([ "$FAILED_CYCLES" = 0 ] && echo 1 || echo 0)" "$FAILED_CYCLES failed cycles in the app's log"
echo "== settled: anonymous $(mb "$(anon)") MB, RSS $(mb "$(rss)") MB, PostgreSQL $(mb "$(dbmem | cut -d" " -f1)") MB"
echo "== $FAILS target(s) failed"
exit $((FAILS>0))
