#!/usr/bin/env bash
# Runs all tests. The database tests need a PostgreSQL: they use the database of the test stack (dev/test-caddy.yml publishes it on 127.0.0.1:15432),
# each test class in a schema of its own that is dropped afterwards. Without the stack they are skipped, and the script says so.
#   docker compose -f docker-compose.yml -f dev/test-caddy.yml up -d db     (once)
#   scripts/test.sh
set -u
cd "$(dirname "$0")/.."
PORT=${CADDY_TEST_DB_PORT:-15432}   # another port when a second test stack runs on this machine (its own project name and ports)
if [ -n "${BASE_TEST_DB:-}" ]; then
  :   # named by the caller
elif (exec 3<>/dev/tcp/127.0.0.1/$PORT) 2>/dev/null; then   # the database password of the test stack is fixed (OPS-02)
  export BASE_TEST_DB="Host=127.0.0.1;Port=$PORT;Database=app;Username=app;Password=caddy"   # the one name of the test database (the app kit of the base, TEST-01)
else
  echo "no test database on 127.0.0.1:$PORT: the database tests are skipped"
fi
if command -v nice >/dev/null 2>&1; then nice -n 10 dotnet test tests/Caddy.Tests "$@"; else dotnet test tests/Caddy.Tests "$@"; fi   # nice where it exists (not in Git Bash on Windows)
