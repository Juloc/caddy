#!/usr/bin/env bash
# Runs all tests. The database tests need a PostgreSQL: they use the database of the test stack (dev/test-caddy.yml publishes it on 127.0.0.1:15432),
# each test class in a schema of its own that is dropped afterwards. Without the stack they are skipped, and the script says so.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d db     (once)
#   scripts/test.sh
set -u
cd "$(dirname "$0")/.."
if PW=$(docker run --rm -v caddy_data:/v alpine cat /v/db-secret/password 2>/dev/null) && [ -n "$PW" ] && (exec 3<>/dev/tcp/127.0.0.1/15432) 2>/dev/null; then
  export CADDY_TEST_DB="Host=127.0.0.1;Port=15432;Database=app;Username=app;Password=$PW"
else
  echo "no test database on 127.0.0.1:15432: the database tests are skipped"
fi
nice -n 10 dotnet test tests/Caddy.Tests "$@"
