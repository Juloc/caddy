#!/usr/bin/env bash
# Development only: the README pictures (docs/screenshots/) from the demo stack. Run it at every release (C-21).
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d --build
#   dev/demo.sh                      the made-up installation: domains, routes, an app, blocks and two weeks of traffic (about ten minutes)
#   dev/screenshots.sh [name ...]    all pictures, or the named ones (see the keys in dev/screenshots.mjs)
# Needs the test stack with the demo data, Chromium (CHROMIUM=... names another), Node and ImageMagick. It signs in with the throw-away account of
# dev/login.sh and sets the language of that account to English (the README is English).
# ONE THING IS CHANGED on the way, in the test stack's database only: the test proxy's own authority issues certificates that live 12 hours, which the
# app rightly calls "running out". The stored results of the certificate check (certificate_checks) are set to what an ACME certificate looks like for most
# of its life (90 days, 30 to 70 left, a public issuer's name); the app's own check only refreshes them every six hours, so the pictures are taken at once.
# COMPOSE_PROJECT_NAME / DEV_LOGIN_DIR / BASE_URL are passed on to dev/login.sh and docker compose like everywhere in dev/.
set -eu
cd "$(dirname "$0")/.."
export BASE_URL=${BASE_URL:-http://localhost:8080}
JAR=$(dev/login.sh); export JAR
curl -s -o /dev/null -b "$JAR" -H 'X-Base: 1' -H "Origin: $BASE_URL" -d 'lang=en&next=/' "$BASE_URL/preferences"
docker compose -f docker-compose.yml -f dev/test-caddy.yml exec -T db psql -U app app -q -c "
  update certificate_checks c set issuer = 'CN=E7,O=Let''s Encrypt,C=US', error = null, checked_at = now(),
         not_after = now() + interval '1 day' * (30 + (n.i * 13) % 41), not_before = now() + interval '1 day' * (30 + (n.i * 13) % 41 - 90)
  from (select subject, row_number() over (order by subject) as i from certificate_checks) n where n.subject = c.subject"
exec nice -n 10 node dev/screenshots.mjs "$@"
