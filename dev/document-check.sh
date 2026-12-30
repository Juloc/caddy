#!/usr/bin/env bash
# The real proxy takes the builder's document (caddy/testdata/document.json) and does what the unit tests only read in it: its logs hold no header and no query,
# and a protected route passes nobody without a user and no identity header from outside. Runs on GitHub (build.yml); needs Docker.
set -euo pipefail
cd "$(dirname "$0")/.."
image=caddy-proxy:check net="document-check-$$"
docker build -q -t "$image" -f caddy/Dockerfile . >/dev/null
docker network create "$net" >/dev/null
trap 'docker rm -f "$net-proxy" "$net-gate" "$net-echo" >/dev/null 2>&1; docker network rm "$net" >/dev/null 2>&1' EXIT
# the gate names the user the caller says (made up: the real one reads the session); the upstream says what reached it
docker run -d --name "$net-gate" --network "$net" --network-alias gate "$image" respond --listen :8080 --header 'Remote-User: {http.request.header.X-Check-User}' >/dev/null
docker run -d --name "$net-echo" --network "$net" --network-alias echo "$image" respond --listen :8080 \
  --body 'user={http.request.header.Remote-User};forwarded={http.request.header.X-Forwarded-User};email={http.request.header.Remote-Email};end' >/dev/null
docker run -d --name "$net-proxy" --network "$net" -p 127.0.0.1::443 -p 127.0.0.1::80 -v "$PWD/caddy/testdata:/check:ro" "$image" run --config /check/document.json >/dev/null

tls="$(docker port "$net-proxy" 443/tcp | head -n1 | sed 's/.*://')"; plain="$(docker port "$net-proxy" 80/tcp | head -n1 | sed 's/.*://')"
failed=0
ask() {   # host, path, then curl's own arguments
  local host="$1" path="$2"; shift 2
  curl -sk --max-time 10 --resolve "$host:$tls:127.0.0.1" -A check-agent -H 'X-Api-Key: SECRET-VALUE' -H 'Cookie: a=SECRET-VALUE' -H 'Authorization: Bearer SECRET-VALUE' "$@" "https://$host:$tls$path"
}
check() { if eval "$2"; then echo "  ok   $1"; else echo "  FAIL $1"; failed=1; fi; }

for _ in $(seq 1 60); do [ "$(ask hi.example.com / || true)" = hi ] && break; sleep 1; done
check "the proxy runs the document" '[ "$(ask hi.example.com "/seen?key=SECRET-VALUE")" = hi ]'
ask go.example.com '/from?code=SECRET-VALUE' -o /dev/null
ask dead.example.com '/gone?key=SECRET-VALUE' -o /dev/null
curl -s --max-time 10 -o /dev/null -H 'Host: hi.example.com' -H 'X-Api-Key: SECRET-VALUE' "http://127.0.0.1:$plain/plain?key=SECRET-VALUE"
passed="$(ask p.example.com / -H 'X-Check-User: chief' -H 'X-Forwarded-User: intruder' -H 'Remote-Email: intruder@example.com' -H 'Remote-User: intruder')"
check "a user of the gate passes, identity headers from outside do not" '[ "$passed" = "user=chief;forwarded=;email=;end" ]'
check "a yes without a user does not pass" '[ "$(ask p.example.com / -o /dev/null -w "%{http_code}")" = 403 ]'
sleep 2

access="$(docker exec "$net-proxy" cat /run/caddy/logs/access.json)"
own="$(docker exec "$net-proxy" cat /run/caddy/logs/proxy.json)"
stderr="$(docker logs "$net-proxy" 2>&1)"
for name in access own stderr; do check "no key in the $name log" '! grep -q SECRET-VALUE <<<"${!name}"'; done
check "no headers in the access log" '! grep -q "\"headers\"\|\"resp_headers\"" <<<"$access"'
check "the path is kept without its query" 'grep -q "\"uri\":\"/seen\"" <<<"$access"'
check "the user agent is a field" 'grep -q "\"user_agent\":\"check-agent\"" <<<"$access"'
check "the content type is a field" 'grep -q "\"content_type\":\"text/" <<<"$access"'
check "a redirect's address is kept without its query" 'grep -q "\"location\":\"https://example.org/from\"" <<<"$access"'
check "the dead target made an error line" 'grep -q "\"uri\":\"/gone\"" <<<"$own"'
[ "$failed" -eq 0 ] || { echo "--- access.json"; tail -n 20 <<<"$access"; echo "--- proxy.json"; tail -n 10 <<<"$own"; echo "--- stderr"; tail -n 30 <<<"$stderr"; exit 1; }
