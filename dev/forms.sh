# Development only: the small helper of the dev scripts for base 1.0. Source it after dev/login.sh made the jar:
#   BASE=http://localhost:8080; JAR=$(dev/login.sh); . dev/forms.sh
# Data is made the way a browser makes it: a form posted to the page that owns it, with the session cookie, the app's Origin and the header X-Base: 1
# (the header takes the place of the form's token; a post always carries a body, "_=1" when the form has no field, since a post without a form body is a 400). Nothing here is an address of the server and nothing weakens a check on it: the pages answer exactly
# as they do to a person. Throw-away values on a local test stack only.
#   form PATH [curl args]       posts a form (--data-urlencode name=value ...); prints the status; the Location is in $LOC, the page in $PAGE
#   ids PATH PREFIX             the ids (uuid) that follow PREFIX in the links of the page at PATH, in page order, each once
#   setting KEY VALUE           stores a setting of the proxy's settings page (its card is posted as a whole: the other keys of the card keep what this run set)
#   unsetting KEY               takes it back to its default
#   field_error CODE            the words of an error code in English (the pages show words, never codes)
: "${BASE:?BASE is the address of the app}"; : "${JAR:?JAR is the cookie jar of dev/login.sh}"
PAGE=${PAGE:-$(mktemp)}; LOC=""
FORMS_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
form() {
  local path=$1; shift
  local hdr; hdr=$(mktemp)
  local code; code=$(curl -s -o "$PAGE" -D "$hdr" -w '%{http_code}' -b "$JAR" -c "$JAR" -H 'X-Base: 1' -H "Origin: $BASE" -H 'Accept-Language: en' -X POST "$BASE$path" --data-urlencode _=1 "$@")
  # a change with a purpose of its own answers with the base's "Really?" first: the same fields again, with its word
  if grep -q 'id="really-form"' "$PAGE"; then
    local token word; token=$(grep -o 'name="_token" value="[^"]*"' "$PAGE" | tail -1 | cut -d'"' -f4); word=$(grep -o 'name="_confirms" value="[^"]*"' "$PAGE" | tail -1 | cut -d'"' -f4)
    code=$(curl -s -o "$PAGE" -D "$hdr" -w '%{http_code}' -b "$JAR" -c "$JAR" -H 'X-Base: 1' -H "Origin: $BASE" -H 'Accept-Language: en' -X POST "$BASE$path" --data-urlencode _=1 --data-urlencode "_token=$token" --data-urlencode "_confirms=$word" "$@")
  fi
  LOC=$(grep -i '^location:' "$hdr" | tr -d '\r' | sed 's/^[Ll]ocation: *//'); rm -f "$hdr"
  echo "$code"
}
ids() { curl -s -b "$JAR" -H 'Accept-Language: en' "$BASE$1" | grep -o "href=\"$2[0-9a-f]\{8\}-[0-9a-f-]\{27\}" | sed "s#href=\"$2##" | awk '!seen[$0]++'; }
field_error() { { grep -m1 -E "^form\.error\.$1 *=" "$FORMS_DIR/src/Caddy/Texts/en.txt" || grep -m1 -E "^field\.$1 *=" "$FORMS_DIR/src/Caddy/Texts/en.txt"; } | sed 's/^[^=]*= *//'; }

declare -A SETTINGS
declare -A SETTING_CARD
SETTING_CARD=([acme.issuer]=certs [acme.directory]=certs [acme.email]=certs [acme.staging]=certs [cert.warnDays]=certs [cert.criticalDays]=certs
  [gate.appUrl]=gate [gate.appUpstream]=gate [gate.publicPort]=gate [proxy.canaryHost]=proxy [proxy.canaryPort]=proxy [proxy.secretDirectory]=proxy [proxy.probeAddress]=proxy [proxy.adminSocket]=proxy [ddns.servicesV4]=ddns [ddns.servicesV6]=ddns)
_card_post() {
  local card=$1 k args=()
  for k in "${!SETTINGS[@]}"; do [ "${SETTING_CARD[$k]}" = "$card" ] && args+=(--data-urlencode "$k=${SETTINGS[$k]}"); done
  form "/settings/proxy?g=$card" "${args[@]}" >/dev/null
}
setting() { SETTINGS[$1]=$2; _card_post "${SETTING_CARD[$1]:?no card known for $1}"; }
unsetting() { unset "SETTINGS[$1]"; _card_post "${SETTING_CARD[$1]:?no card known for $1}"; }
# route_id HOST: the id of the route of that host (the list of the routes shows the host in the row of its link)
route_id() { curl -s -b "$JAR" -H 'Accept-Language: en' "$BASE/routes" | python3 -c '
import re, sys
host = sys.argv[1]
for row in re.findall(r"<tr[^>]*>.*?</tr>", sys.stdin.read(), re.S):
    if host in row:
        m = re.search(r"/routes/([0-9a-f]{8}-[0-9a-f-]{27})", row)
        if m: print(m.group(1)); break
' "$1"; }
# seed_basic: a fake provider, the wildcard domain example.com and a route app.example.com to upstream-a, when there is no route of the label "app" yet
seed_basic() {
  [ -n "$(route_id app.example.com)" ] && return 0
  setting acme.issuer internal
  form /providers/new --data-urlencode label=fake --data-urlencode customerNumber=1 --data-urlencode endpoint=http://fake-dns:8053/ --data-urlencode apiKey=smoke-key --data-urlencode apiPassword=smoke-pass >/dev/null
  local p; p=$(ids /providers /providers/ | head -1)
  form /domains/new --data-urlencode name=example.com --data-urlencode certPlan=wildcard --data-urlencode challenge=dns --data-urlencode "dnsProviderId=$p" >/dev/null
  local d; d=$(echo "$LOC" | grep -o '[0-9a-f]\{8\}-[0-9a-f-]\{27\}')
  form /routes/new --data-urlencode "domainId=$d" --data-urlencode hostMode=sub --data-urlencode label=app --data-urlencode kind=proxy --data-urlencode certSource=inherit --data-urlencode upstreamHost=upstream-a --data-urlencode upstreamPort=9000 --data-urlencode then=save >/dev/null
}

# ---- more helpers for the smoke scripts (every one posts a page's own form or reads a page; nothing is an address the server added for scripts) ----
# row_id PATH NAME PREFIX: the id (uuid) after PREFIX in the row of the list at PATH that shows NAME
row_id() { curl -s -b "$JAR" -H 'Accept-Language: en' "$BASE$1" | python3 -c '
import re, sys
name, prefix = sys.argv[1], sys.argv[2]
for row in re.findall(r"<tr[^>]*>.*?</tr>", sys.stdin.read(), re.S):
    if name in row:
        m = re.search(re.escape(prefix) + r"([0-9a-f]{8}-[0-9a-f-]{27})", row)
        if m: print(m.group(1)); break
' "$2" "$3"; }
domain_id() { row_id /domains "$1" /domains/; }
uuid_of() { grep -o '[0-9a-f]\{8\}-[0-9a-f-]\{27\}' | head -1; }
# provider_make LABEL: a provider that talks to the fake DNS; prints its id
provider_make() {
  form /providers/new --data-urlencode "label=$1" --data-urlencode customerNumber=1 --data-urlencode endpoint=http://fake-dns:8053/ --data-urlencode apiKey=smoke-key --data-urlencode apiPassword=smoke-pass >/dev/null
  row_id /providers "$1" /providers/
}
# domain_make NAME PLAN CHALLENGE [PROVIDER_ID]: prints the id (the domain that exists already is found, not made twice)
domain_make() {
  local d; d=$(domain_id "$1"); [ -n "$d" ] && { echo "$d"; return; }
  form /domains/new --data-urlencode "name=$1" --data-urlencode "certPlan=$2" --data-urlencode "challenge=$3" ${4:+--data-urlencode "dnsProviderId=$4"} >/dev/null
  echo "$LOC" | uuid_of
}
# route_make DOMAIN_ID LABEL KIND [more --data-urlencode ...]: a route (the status is printed, the page is in $PAGE)
route_make() { local d=$1 label=$2 kind=$3; shift 3; form /routes/new --data-urlencode "domainId=$d" --data-urlencode hostMode=sub --data-urlencode "label=$label" --data-urlencode "kind=$kind" --data-urlencode certSource=inherit --data-urlencode then=save "$@"; }
# route_delete HOST: deletes the route of that host through its question page's post (nothing when there is none)
route_delete() { local r; r=$(route_id "$1"); [ -n "$r" ] && form "/routes/$r/delete" >/dev/null; }
# rule_post RULE NAME=VALUE...: the form of a protection rule's page (limiter, rate, errors, scanner, agent); it is posted as a whole, so give every field (an empty number is the default)
rule_post() { local rule=$1 kv args=(); shift; for kv in "$@"; do args+=(--data-urlencode "$kv"); done; form "/protection/rules/$rule" "${args[@]}"; }
# rules_default: every rule back to its defaults, switched on
rules_default() {
  rule_post limiter enabled=1 guard.requests= guard.burst= guard.window=1m >/dev/null
  rule_post rate enabled=1 protection.rate.perMinute= protection.rate.minutes= protection.rate.action=suggest >/dev/null
  rule_post errors enabled=1 protection.errors.minRequests= protection.errors.percent= protection.errors.action=suggest >/dev/null
  rule_post scanner enabled=1 protection.scanner.hits= protection.scanner.action=suggest protection.scanner.extraPaths= >/dev/null
  rule_post agent enabled=1 protection.agent.minRequests= protection.agent.action=suggest >/dev/null
}
# lists_set drop|firehol ...: the block lists that are ON (the others go off); no argument: both off. lists_default: both on (the defaults)
lists_set() { local k args=(); for k in "$@"; do args+=(--data-urlencode "shield.$k.enabled=1"); done; form /protection/lists "${args[@]}" >/dev/null; }
lists_default() { lists_set drop firehol; }
# countries_set MODE [continents="EU AS"] [countries="CN RU"]: the country rule's form; MODE is off, block or allow
countries_set() {
  local mode=$1 args=() c; shift
  for kv in "$@"; do
    case "$kv" in continents=*) for c in ${kv#continents=}; do args+=(--data-urlencode "continents=$c"); done;; countries=*) for c in ${kv#countries=}; do args+=(--data-urlencode "countries=$c"); done;; esac
  done
  form /protection/countries --data-urlencode "mode=$mode" "${args[@]}" >/dev/null
}
# never_add ADDRESS [NOTE]: the never-block list (a page of the exceptions); never_remove ADDRESS takes it off again
never_add() { form /protection/exceptions/new --data-urlencode "address=$1" --data-urlencode "note=${2:-smoke}" >/dev/null; }
never_remove() { form /protection/exceptions/remove --data-urlencode kind=trusted --data-urlencode "address=$1" >/dev/null; }
# block_release ID: the release of a block (the post of the row's button)
block_release() { form "/protection/blocks/$1/release" --data-urlencode go=1 --data-urlencode next=/protection >/dev/null; }
# The two settings of the guard that 0.x kept in its generic settings have pages on 1.0, and the scripts use those:
#   proxies_set ADDRESS...      the front proxies the guard believes (/protection/proxies, one to a line); no argument: none
#   allow_clear                 takes every address off the exempt list of the settings (the remove buttons of /protection/exceptions)
#   allow_set ADDRESS...        the exempt list is exactly these (the form /protection/exceptions/own, one address a post); no argument: empty
proxies_set() { local lines=""; local a; for a in "$@"; do lines+="$a"$'\n'; done; form /protection/proxies --data-urlencode "guard.trustedProxy=$lines" >/dev/null; }
allow_clear() {
  local a
  for a in $(curl -s -b "$JAR" -H 'Accept-Language: en' "$BASE/protection/exceptions" | python3 -c '
import re, sys
for f in re.findall(r"<form[^>]*exceptions/remove.*?</form>", sys.stdin.read(), re.S):
    if "name=\"kind\" value=\"list\"" in f:
        m = re.search(r"name=\"address\" value=\"([^\"]+)\"", f)
        if m: print(m.group(1))
'); do form /protection/exceptions/remove --data-urlencode kind=list --data-urlencode "address=$a" >/dev/null; done
}
allow_set() { local a; allow_clear; for a in "$@"; do form /protection/exceptions/own --data-urlencode "address=$a" >/dev/null; done; }

# ddns_make DOMAIN_ID NAME [every seconds]: a DDNS job, first run confirmed (the dialog's "do=confirm"); the job is then in /api/ddns-jobs
ddns_make() { form "/domains/$1/ddns/new" --data-urlencode recordType=A --data-urlencode "name=$2" --data-urlencode "every=${3:-60}" --data-urlencode do=confirm; }
# ddns_do JOB_ID ACTION [more]: the buttons of a job's page: toggle, resume, take_theirs, write_mine (the job overwrites the value that is there)
ddns_do() { local id=$1 a=$2; shift 2; form "/ddns/$id" --data-urlencode "do=$a" "$@"; }
# grant_make NAME LABEL HOST PORT DOMAIN_ID [more --data-urlencode]: an app's grant (any free name, public, five routes); the key is in the answer page: KEY, and the id in GRANT
grant_make() {
  local name=$1 label=$2 host=$3 port=$4 d=$5; shift 5
  form /apps/new --data-urlencode "name=$name" --data-urlencode "label=$label" --data-urlencode "upstreamHost=$host" --data-urlencode "upstreamPort=$port" --data-urlencode mode=public \
    --data-urlencode "domainIds=$d" --data-urlencode names=any --data-urlencode maxRoutes=5 --data-urlencode newNamesPerDay=20 "$@"
  KEY=$(grep -o 'cdy_[A-Za-z0-9_-]*' "$PAGE" | head -1); GRANT=$(row_id /apps "$label" /apps/)
}
# grant_rotate ID [no]: a new key (the old one for ten minutes, or "no": not at all); the new key is in KEY
grant_rotate() { form "/apps/$1/key" --data-urlencode "overlap=${2:-yes}" >/dev/null; KEY=$(grep -o 'cdy_[A-Za-z0-9_-]*' "$PAGE" | head -1); }
grant_off() { form "/apps/$1/off" --data-urlencode next=/apps >/dev/null; }
grant_delete() { form "/apps/$1/delete" >/dev/null; }
