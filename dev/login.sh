#!/usr/bin/env bash
# Development only: a throw-away account on the local test stack, and a cookie jar to call the API with curl.
#   dev/login.sh              prints the path of the cookie jar (created or refreshed)
#   curl -b "$(dev/login.sh)" http://localhost:8080/api/proxy/status      (a change needs -H "X-Base: 1" -H "Origin: http://localhost:8080")
# The password is made at random here and kept only in the jar's folder. Never use a real password with this app's test stack.
set -eu
cd "$(dirname "$0")/.."
DIR=${DEV_LOGIN_DIR:-/tmp/caddy-dev-login}
BASE=${BASE_URL:-http://localhost:8080}
mkdir -p "$DIR"; chmod 700 "$DIR"
JAR=$DIR/jar; CRED=$DIR/cred
totp() { python3 - "$1" <<'PY'
import base64, hmac, hashlib, struct, sys, time
secret = sys.argv[1].upper().replace(" ", "")
key = base64.b32decode(secret + "=" * (-len(secret) % 8))
counter = struct.pack(">Q", int(time.time()) // 30)
h = hmac.new(key, counter, hashlib.sha1).digest()
o = h[-1] & 15
print("%06d" % ((struct.unpack(">I", h[o:o+4])[0] & 0x7fffffff) % 1000000))
PY
}
post() { curl -s -c "$JAR" -b "$JAR" -H 'Content-Type: application/json' -H 'X-Base: 1' -H "Origin: $BASE" -X POST "$BASE$1" -d "$2"; }

if [ -s "$CRED" ] && [ "$(curl -s -b "$JAR" "$BASE/api/auth/me" | python3 -c 'import sys,json; print(json.load(sys.stdin).get("user") or "")' 2>/dev/null)" != "" ]; then echo "$JAR"; exit 0; fi

if [ "$(curl -s "$BASE/api/setup/status" | python3 -c 'import sys,json; print(json.load(sys.stdin)["needed"])')" = "True" ]; then
  CODE=$(docker compose logs caddy-app 2>/dev/null | grep -io 'setup code[^A-Za-z0-9]*[A-Za-z0-9-]*' | tail -1 | grep -o '[A-Za-z0-9-]*$')
  PASS=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  R=$(post /api/setup/begin "{\"code\":\"$CODE\",\"user\":\"dev\",\"password\":\"$PASS\"}")
  SECRET=$(echo "$R" | python3 -c 'import sys,json; print(json.load(sys.stdin)["secret"])')
  post /api/setup/finish "{\"code\":\"$CODE\",\"user\":\"dev\",\"totp\":\"$(totp "$SECRET")\"}" >/dev/null
  (umask 077; printf '%s\n%s\n' "$PASS" "$SECRET" > "$CRED")
fi
PASS=$(sed -n 1p "$CRED"); SECRET=$(sed -n 2p "$CRED")
post /api/auth/login "{\"user\":\"dev\",\"password\":\"$PASS\",\"code\":\"$(totp "$SECRET")\"}" >/dev/null
echo "$JAR"
