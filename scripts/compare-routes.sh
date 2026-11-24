#!/usr/bin/env bash
# "The same hosts answer the same way" (docs/ARCHITECTURE.md, section 8). Starts a throw-away REFERENCE Caddy that runs the Caddyfile the old app generated
# (here the made-up fixture dev/fixtures/old-app.Caddyfile; at the switch the real one, which only the orchestrator reads) and asks it and the CANDIDATE
# (the test Caddy that this app configured from the imported data) the same requests. Compared: status, Location, body (the port of the test setup is removed).
# Usage:  scripts/compare-routes.sh [reference-Caddyfile]      Exit code 0 when there is no unexpected difference.
set -u
cd "$(dirname "$0")/.."
REF_FILE=$(realpath "${1:-dev/fixtures/old-app.Caddyfile}")
NET=${COMPOSE_NETWORK:-caddy_default}
IMG=${CADDY_IMAGE:-caddy-caddy-test}
CAND=18443; REF=18444
unexpected=0; expected=0; same=0
cleanup() { docker rm -f caddy-reference >/dev/null 2>&1; }
trap cleanup EXIT; cleanup

docker run -d --name caddy-reference --network "$NET" -p 127.0.0.1:$REF:443 --sysctl net.ipv4.ip_unprivileged_port_start=0 \
  --tmpfs /data:uid=1900,gid=1900 --tmpfs /config:uid=1900,gid=1900 -v "$REF_FILE":/etc/caddy/Caddyfile:ro \
  "$IMG" run --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null || { echo "cannot start the reference Caddy"; exit 2; }
sleep 5   # the internal certificates are made in the background

ask() {   # ask PORT HOST PATH -> "status|location|body"
  local h=/tmp/cmp-h.$$ out status body loc
  out=$(curl -sk -m 8 --resolve "$2:$1:127.0.0.1" "https://$2:$1$3" -D $h -w '\n%{http_code}' 2>/dev/null) || { echo "none||"; rm -f $h; return; }
  status=${out##*$'\n'}; body=${out%$'\n'*}
  loc=$(tr -d '\r' < $h | grep -i '^location:' | head -1 | cut -d' ' -f2-)
  rm -f $h
  echo "$status|$loc|$(echo "$body" | sed -E 's/:(18443|18444)//g' | tr '\n' ' ')"
}
CASES=$'app.example.com /\napp.example.com /x\napp.example.com /api\napp.example.com /api/v1\nold.example.com /\nold.example.com /deep/path?a=1\nhello.example.com /\nplain.example.org /\nnobody.example.com /'
while read -r host path; do
  [ -z "$host" ] && continue
  a=$(ask $REF "$host" "$path"); b=$(ask $CAND "$host" "$path")
  if [ "$a" = "$b" ]; then same=$((same+1)); printf 'same        %-22s %-16s %s\n' "$host" "$path" "${b%%|*}"
  elif [ "$host" = "nobody.example.com" ]; then expected=$((expected+1)); printf 'EXPECTED    %-22s %-16s old: %s   new: %s   (a host nobody owns: the new proxy answers 404, the old one had no answer)\n' "$host" "$path" "${a%%|*}" "${b%%|*}"
  else unexpected=$((unexpected+1)); printf 'DIFFERENT   %-22s %-16s\n              old: %s\n              new: %s\n' "$host" "$path" "$a" "$b"; fi
done <<<"$CASES"
# routes the import does not switch on (protected, mini-site, custom text, no domain): the reference file has nothing for them, and the candidate must not serve them
for host in private.example.com site.example.com snippet.example.com orphan.example.com; do
  b=$(ask $CAND "$host" "/")
  if [ "${b%%|*}" = "404" ] || [ "${b%%|*}" = "none" ]; then expected=$((expected+1)); printf 'EXPECTED    %-22s not served by the new proxy (protected, mini-site, custom text or no domain: not switched on by the import)\n' "$host"
  else unexpected=$((unexpected+1)); printf 'DIFFERENT   %-22s the new proxy serves a route the import should have left off: %s\n' "$host" "$b"; fi
done
echo
echo "same: $same   expected differences: $expected   unexpected: $unexpected"
[ $unexpected -eq 0 ]
