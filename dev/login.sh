#!/usr/bin/env bash
# Development only: a throw-away account on the local test stack, and a cookie jar to call the app with curl (base 1.0: the pages' own forms, as a browser sends them).
#   dev/login.sh              prints the path of the cookie jar (created or refreshed)
#   curl -b "$(dev/login.sh)" -H "X-Base: 1" http://localhost:8080/api/proxy/status        (the JSON addresses that services keep ask for the session cookie and the header X-Base: 1)
#   a change through a page: curl -b "$JAR" -H "X-Base: 1" -H "Origin: $BASE" --data-urlencode name=value "$BASE/<page>"   (the header takes the place of the form's token; the Origin is the app's own)
# The password is made at random here and kept only in the jar's folder. Never use a real password with this app's test stack.
# BASE_URL names another address (a local instance), SETUP_CODE the setup code when it is not in the log of the compose service caddy-app.
set -eu
cd "$(dirname "$0")/.."
DIR=${DEV_LOGIN_DIR:-/tmp/caddy-dev-login}
BASE=${BASE_URL:-http://localhost:8080}
mkdir -p "$DIR"; chmod 700 "$DIR"
JAR=$DIR/jar; CRED=$DIR/cred; PAGE=$DIR/page.html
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
# a form post as a browser sends it from the app's own page: the app's Origin; no token (the sign-in and the setup are public pages: nobody has a token yet). Prints the status; the answer is in $PAGE.
form() { local path=$1; shift; curl -s -o "$PAGE" -w '%{http_code}' -c "$JAR" -b "$JAR" -H "Origin: $BASE" -X POST "$BASE$path" "$@"; }
signed_in() { [ "$(curl -s -o /dev/null -w '%{http_code}' -b "$JAR" -H 'X-Base: 1' "$BASE/api/proxy/status" 2>/dev/null)" = 200 ]; }

if [ -s "$CRED" ] && [ -s "$JAR" ] && signed_in; then echo "$JAR"; exit 0; fi

# the setup page answers 200 while there is no account and leads to the sign-in (303) after it
if [ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/setup")" = 200 ]; then
  CODE=${SETUP_CODE:-$(docker compose logs caddy-app 2>/dev/null | grep -io 'setup code[^A-Za-z0-9]*[A-Za-z0-9-]*' | tail -1 | grep -o '[A-Za-z0-9-]*$')}
  [ -n "$CODE" ] || { echo "dev/login.sh: no setup code (the log of caddy-app has none; SETUP_CODE names it)" >&2; exit 1; }
  PASS=$(python3 -c 'import secrets; print(secrets.token_urlsafe(24))')
  # step 1: the code, a name and a password; the answer is the page with the secret of the authenticator (shown once) and the form for the first code
  [ "$(form /setup --data-urlencode "code=$CODE" --data-urlencode user=dev --data-urlencode "password=$PASS")" = 200 ] || { echo "dev/login.sh: the setup was refused" >&2; exit 1; }
  SECRET=$(python3 - "$PAGE" <<'PY'
import re, sys
html = open(sys.argv[1], encoding="utf-8").read()
m = re.search(r'<code class="secret[^"]*">([^<]+)</code>', html)
print(m.group(1).replace(" ", "") if m else "")
PY
)
  [ -n "$SECRET" ] || { echo "dev/login.sh: the setup page shows no secret" >&2; exit 1; }
  # step 2: the first code and "I have saved the recovery codes"; success signs the person in (the cookie lands in the jar)
  [ "$(form /setup --data-urlencode step=2 --data-urlencode "code=$CODE" --data-urlencode user=dev --data-urlencode saved=1 --data-urlencode "totp=$(totp "$SECRET")")" = 303 ] || { echo "dev/login.sh: the first code was refused" >&2; exit 1; }
  (umask 077; printf '%s\n%s\n' "$PASS" "$SECRET" > "$CRED")
  signed_in && { echo "$JAR"; exit 0; }
fi
[ -s "$CRED" ] || { echo "dev/login.sh: an account exists but its throw-away password is not at $CRED (another stack?): remove the volumes of the test stack or set DEV_LOGIN_DIR" >&2; exit 1; }
PASS=$(sed -n 1p "$CRED"); SECRET=$(sed -n 2p "$CRED")
: > "$JAR"
# the sign-in: name, password and the code of the moment in one form (a 303 with the session cookie is the answer of a good one)
[ "$(form /sign-in --data-urlencode user=dev --data-urlencode "password=$PASS" --data-urlencode "code=$(totp "$SECRET")")" = 303 ] || { echo "dev/login.sh: the sign-in was refused (the account of $CRED is not this stack's?)" >&2; exit 1; }
signed_in || { echo "dev/login.sh: signed in, but the session does not open the JSON addresses" >&2; exit 1; }
echo "$JAR"
