#!/usr/bin/env bash
# Measures the pages of the start app (samples/StartApp) in a release build against a throwaway PostgreSQL
# with 10 000 made-up items and a real person with a real session row (a made-up password hash that no password matches, so
# nobody can sign in with it): warms each request, asks it 20 times, prints ONE table (server time by step from Server-Timing,
# the counts of X-Base-Counts, the time curl saw) with a line for every page of the start app (GET: the list, new entry, the entry, its edit page, the question
# before deleting it, the settings, and the base's own /account, /people (an administrator's page of 50 of 200 made-up people) and /settings/connections, and the question page /ask) and for the four actions (create, edit, tick, delete: each a POST of the page's own form, as the browser sends it; a delete
# uses a fresh made-up entry every time), for the door
# (GET /sign-in, no session) and for a real sign-in (POST /sign-in: a second person whose password is hashed by the base's own hasher, a made-up
# authenticator secret, and many made-up one-time recovery codes, because a code of the app works once per 30 seconds; the skeleton's own
# helper makes them). The sign-in is slow by design (the hash of the password, AUTH-01) and exempt from the 30 ms (PERF-01); its line is
# printed to show how slow, and "calls" and "trips" do not see what it does (Op.Execute, the logic owns its connections).
# Then the statements PostgreSQL logged for ONE request of each, so a hidden trip (BEGIN, COMMIT, DISCARD ALL, SET) would show. Counts are what CI gates (PageBudgetTests); the milliseconds here are only measured.
# Usage: scripts/measure.sh        Needs: Docker, dotnet, curl, awk.
set -euo pipefail
cd "$(dirname "$0")/.."

WARM=5
RUNS=20
TOKEN="measure-token"
FORM_TOKEN="measure-form-token"
ADMIN_TOKEN="measure-admin-token"                    # an administrator, for the pages of the people (they need the permission of the base)
ADMIN_FORM_TOKEN="measure-admin-form-token"
ADMIN_ID="00000000-0000-7000-8000-000000000002"
PEOPLE_COUNT=200                                      # made-up people behind /people
USER_ID="00000000-0000-7000-8000-000000000001"
ITEM_ID="00000000-0000-7000-8000-0000000000aa"        # one made-up entry for the pages of an entry, its edit and its tick
DELETE_COUNT=60                                       # made-up entries that the delete line removes one by one (warm-up, runs and the statement log)
SIGNIN_USER="measure-signin"
SIGNIN_PASSWORD="measure-throwaway-password-0001"
SIGNIN_SECRET="JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP"      # made up (the same in the Totp examples of the tests), never a real secret
RECOVERY_PREFIX="MEAS-0000-0000"
RECOVERY_COUNT=200
work="$(mktemp -d)"
name="base-measure-pg-$$"
app_pid=""
cleanup() {
  [ -n "$app_pid" ] && kill "$app_pid" 2>/dev/null && wait "$app_pid" 2>/dev/null || true
  docker rm -fv "$name" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

echo "measure: load $(cut -d' ' -f1-3 /proc/loadavg), free memory $(free -m | awk '/^Mem:/ {print $7}') MB"

nice -n 10 dotnet build samples/StartApp -c Release --nologo -v q >/dev/null

. tools/probe-db.sh; probe_sweep; probe="$(probe_args postgres:18 measure)"
# shellcheck disable=SC2086 # the probe arguments are words on purpose
docker run -d --rm --name "$name" $probe -e POSTGRES_DB=base -e POSTGRES_USER=base -e POSTGRES_PASSWORD=test-throwaway \
  -p 127.0.0.1::5432 postgres:18 -c log_statement=all >/dev/null
dbport="$(docker port "$name" 5432/tcp | head -n1 | sed 's/.*://')"
for _ in $(seq 1 60); do
  docker exec "$name" pg_isready -U base -d base >/dev/null 2>&1 && break
  sleep 0.5
done

port=0
for _ in $(seq 1 50); do
  p=$(( (RANDOM % 20000) + 20000 ))
  if ! (exec 3<>"/dev/tcp/127.0.0.1/$p") 2>/dev/null; then port=$p; break; fi
done
[ "$port" -ne 0 ] || { echo "measure: no free port" >&2; exit 1; }

export BASE_DB="Host=127.0.0.1;Port=$dbport;Database=base;Username=base;Password=test-throwaway"
# the key of the encrypted authenticator secrets and the folder of its file: throwaway, in the work folder (the app would else write ./data)
BASE_SECRET_KEY="$(head -c 32 /dev/urandom | base64)"
export BASE_SECRET_KEY
export BASE_DATA="$work/data"
export ASPNETCORE_URLS="http://127.0.0.1:$port"
export ASPNETCORE_ENVIRONMENT=Production
nice -n 10 dotnet "samples/StartApp/bin/Release/net10.0/StartApp.dll" >"$work/app.log" 2>&1 &
app_pid=$!
url="http://127.0.0.1:$port"
for _ in $(seq 1 120); do
  [ "$(curl -s -o /dev/null -w '%{http_code}' "$url/" || true)" = "303" ] && break   # answers 303 (to sign-in) once it has migrated and started
  sleep 0.5
done

docker exec -i "$name" psql -q -U base -d base -v ON_ERROR_STOP=1 >/dev/null <<SQL
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles)
  values ('$USER_ID', 'Measure Person', '!no-password-matches-this', 'made-up-secret', true, '{member}');
insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at, form_token)
  values (gen_random_uuid(), encode(sha256(convert_to('$TOKEN', 'UTF8')), 'hex'), '$USER_ID', now(), now(), now(), '$FORM_TOKEN');
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles)
  values ('$ADMIN_ID', 'Measure Admin', '!no-password-matches-this', 'made-up-secret', true, '{admin}');
insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at, form_token)
  values (gen_random_uuid(), encode(sha256(convert_to('$ADMIN_TOKEN', 'UTF8')), 'hex'), '$ADMIN_ID', now(), now(), now(), '$ADMIN_FORM_TOKEN');
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state)
  select gen_random_uuid(), 'person' || lpad(g::text, 4, '0'), '', '', true, '{member}', 'active' from generate_series(1, $PEOPLE_COUNT) g;
analyze users;
insert into sk_items (id, user_id, title, note, done, created_at)
  select gen_random_uuid(), '$USER_ID', 'Item ' || g, 'A made-up note for item ' || g, g % 3 = 0, now() - g * interval '1 minute'
  from generate_series(1, 10000) g;
insert into sk_items (id, user_id, title, note) values ('$ITEM_ID', '$USER_ID', 'The made-up entry', 'Measured by the pages of one entry');
insert into sk_items (id, user_id, title)
  select ('00000000-0000-7000-8000-' || lpad(to_hex(4096 + g), 12, '0'))::uuid, '$USER_ID', 'To delete ' || g from generate_series(1, $DELETE_COUNT) g;
analyze sk_items;
SQL
nice -n 10 dotnet "samples/StartApp/bin/Release/net10.0/StartApp.dll" seed-person "$SIGNIN_USER" "$SIGNIN_PASSWORD" "$SIGNIN_SECRET" "$RECOVERY_PREFIX" "$RECOVERY_COUNT" >"$work/seed.log" 2>&1 \
  || { echo "measure: the helper that makes the sign-in person failed:" >&2; cat "$work/seed.log" >&2; exit 1; }
echo 1 >"$work/recovery-n"
echo 1 >"$work/delete-n"

# one request; the headers go to $1, the time curl saw to stdout. A POST of the page sends the form as the page's own form does: the origin and the token.
# GET /sign-in and POST /sign-in are the door: no session. The sign-in takes the next unused recovery code (each works once).
ask() {
  local path="${3//\{id\}/$ITEM_ID}"
  case "$2 $3" in
    "POST /sign-in")
      local n code
      n="$(cat "$work/recovery-n")"; echo $((n + 1)) >"$work/recovery-n"
      code="$(printf '%s-%04d' "$RECOVERY_PREFIX" "$n")"
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Origin: $url" \
        --data-urlencode "user=$SIGNIN_USER" --data-urlencode "password=$SIGNIN_PASSWORD" --data-urlencode "code=$code" "$url/sign-in" ;;
    "GET /sign-in")
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' "$url/sign-in" ;;
    "POST /items/{del}/delete")
      # each delete takes the next made-up entry, so every request really deletes one
      local n id
      n="$(cat "$work/delete-n")"; echo $((n + 1)) >"$work/delete-n"
      id="$(printf '00000000-0000-7000-8000-%012x' $((4096 + n)))"
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Cookie: startapp_sid=$TOKEN" -H "Origin: $url" --data-urlencode "_token=$FORM_TOKEN" "$url/items/$id/delete" ;;
    "POST /items/new")
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Cookie: startapp_sid=$TOKEN" -H "Origin: $url" \
        --data-urlencode "title=A made-up entry" --data-urlencode "note=Made up by measure.sh" --data-urlencode "_token=$FORM_TOKEN" "$url/items/new" ;;
    "POST /items/{id}/edit")
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Cookie: startapp_sid=$TOKEN" -H "Origin: $url" \
        --data-urlencode "title=The made-up entry" --data-urlencode "note=Changed by measure.sh" --data-urlencode "_token=$FORM_TOKEN" "$url$path" ;;
    "POST /items/{id}/done")
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Cookie: startapp_sid=$TOKEN" -H "Origin: $url" \
        --data-urlencode "done=1" --data-urlencode "next=/" --data-urlencode "_token=$FORM_TOKEN" "$url$path" ;;
    "POST "*)
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -X POST -H "Cookie: startapp_sid=$TOKEN" -H "Origin: $url" --data-urlencode "_token=$FORM_TOKEN" "$url$path" ;;
    "GET /people"|"GET /settings/connections")
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -H "Cookie: startapp_sid=$ADMIN_TOKEN" "$url$path" ;;
    *)
      curl -s -o /dev/null -D "$1" -w '%{time_starttransfer}\n' -H "Cookie: startapp_sid=$TOKEN" "$url$path" ;;
  esac
}

# median and 95th percentile (nearest rank) of a column of the runs
pct() { awk -v c="$2" '{print $c}' "$1" | sort -n | awk -v p="$3" '{a[NR]=$1} END {i = int((p / 100) * NR + 0.999999); if (i < 1) i = 1; printf "%.1f", a[i]}'; }

# the page, warmed, then asked $RUNS times; one line per request: shell data render total curl_ms. Prints one table row.
measure_row() {
  local method="$1" path="$2" runs="$work/runs-$1-${2//[\/\{\}]/_}"
  for _ in $(seq 1 "$WARM"); do ask "$work/h" "$method" "$path" >/dev/null; done
  : >"$runs"
  for _ in $(seq 1 "$RUNS"); do
    t="$(ask "$work/h" "$method" "$path")"
    tr -d '\r' <"$work/h" | awk -v t="$t" -F': ' 'tolower($1) == "server-timing" {
        n = split($2, parts, ", ")
        for (i = 1; i <= n; i++) { split(parts[i], kv, ";dur="); v[kv[1]] = kv[2] }
      } END { printf "%s %s %s %s %.1f\n", v["shell"], v["data"] == "" ? 0 : v["data"], v["render"] == "" ? 0 : v["render"], v["total"], t * 1000 }' >>"$runs"
  done
  local counts calls trips stmts bytes wtrips wstmts
  counts="$(tr -d '\r' <"$work/h" | awk -F': ' 'tolower($1) == "x-base-counts" {print $2}')"
  calls="$(sed -E 's/.*calls=([0-9]+).*/\1/' <<<"$counts")"
  trips="$(sed -E 's/.*[ ,]trips=([0-9]+).*/\1/' <<<"$counts")"
  stmts="$(sed -E 's/.*[ ,]statements=([0-9]+).*/\1/' <<<"$counts")"
  bytes="$(sed -E 's/.*bytes=([0-9]+).*/\1/' <<<"$counts")"
  wtrips="$(sed -E 's/.*wtrips=([0-9]+).*/\1/' <<<"$counts")"
  wstmts="$(sed -E 's/.*wstatements=([0-9]+).*/\1/' <<<"$counts")"
  printf '%-25s | %-13s | %-13s | %-13s | %-13s | %-13s | %5s | %5s | %5s | %6s | %6s | %7s\n' "$method $path" \
    "$(pct "$runs" 4 50) / $(pct "$runs" 4 95)" "$(pct "$runs" 1 50) / $(pct "$runs" 1 95)" "$(pct "$runs" 2 50) / $(pct "$runs" 2 95)" \
    "$(pct "$runs" 3 50) / $(pct "$runs" 3 95)" "$(pct "$runs" 5 50) / $(pct "$runs" 5 95)" \
    "$calls" "$trips" "$stmts" "$wtrips" "$wstmts" "$(awk -v b="$bytes" 'BEGIN {if (b == 0) print "-"; else printf "%.1f", b / 1000}')"
}

echo
echo "Start app, release build, $RUNS requests after $WARM warm-up, 10 000 items, 50 rows a page (times in ms, server steps from Server-Timing; a POST has no data and render step)"
echo "POST /sign-in hashes a password: slow by design and exempt from the 30 ms (PERF-01); since 1.0.2 its trips are counted too (the logic opens its own connections inside Op.Execute; the page declares them, decision 329)."
printf '%-25s | %-13s | %-13s | %-13s | %-13s | %-13s | %5s | %5s | %5s | %6s | %6s | %7s\n' request "total p50/p95" "shell p50/p95" "data p50/p95" "render p50/p95" "curl p50/p95" calls trips stmts wtrips wstmts "HTML kB"
measure_row GET /
measure_row GET /items/counts          # the part the list loads after itself: the numbers; 100 ms, not 30 (curl sends no marker, and its Accept is not HTML, so it gets the fragment)
measure_row GET /items/new
measure_row GET '/items/{id}'
measure_row GET '/items/{id}/edit'
measure_row GET '/items/{id}/delete'
measure_row GET /settings
measure_row GET /account
measure_row GET /people
measure_row GET /settings/connections     # the connections of the two hubs, an administrator's page (1.0 step 6b): the settings are read by the logic's own statements
measure_row GET /ask                      # the question page without a hub (the AI itself is a call to another server, exempt from the 30 ms)
measure_row POST /items/new
measure_row POST '/items/{id}/edit'
measure_row POST '/items/{id}/done'
measure_row POST '/items/{del}/delete'
measure_row GET /sign-in
measure_row POST /sign-in

# what PostgreSQL logged for one request of each kind
for request in "GET /" "GET /items/counts" "GET /items/new" "GET /items/{id}" "GET /items/{id}/edit" "GET /items/{id}/delete" "GET /settings" "GET /account" "GET /people" "GET /settings/connections" "GET /ask" "POST /items/new" "POST /items/{id}/edit" "POST /items/{id}/done" "POST /items/{del}/delete" "GET /sign-in" "POST /sign-in"; do
  before="$(docker logs "$name" 2>&1 | wc -l)"
  ask "$work/h" "${request% *}" "${request#* }" >/dev/null
  sleep 0.5
  echo
  echo "Statements PostgreSQL logged for one $request:"
  docker logs "$name" 2>&1 | tail -n +"$((before + 1))" | sed -E 's/^[0-9: .-]+ UTC \[[0-9]+\] //' | cut -c1-220
done
