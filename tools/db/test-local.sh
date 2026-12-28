#!/usr/bin/env bash
# Runs the migrations and pgTAP tests against a throwaway local Postgres, without Docker.
# Needs the Postgres server binaries and pgTAP (Debian/Ubuntu: postgresql-17 postgresql-17-pgtap).
# CI uses `supabase test db` instead; this is the fast loop for writing migrations.
#   --dotnet  also runs the drift check and the server and importer database tests (needs the .NET SDK).
set -euo pipefail

DOTNET_CHECKS=0
case "${1:-}" in
  '') ;;
  --dotnet) DOTNET_CHECKS=1 ;;
  *) echo "Usage: $0 [--dotnet]" >&2; exit 2 ;;
esac

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PG_BIN="${PG_BIN:-$(ls -d /usr/lib/postgresql/*/bin 2>/dev/null | sort -V | tail -1)}"
DATA="$(mktemp -d)"
PORT="${PGPORT_TEST:-54329}"
SOCK="$DATA"

# initdb and pg_ctl refuse to run as root; use the postgres OS user when we are root.
RUN=()
if [ "$(id -u)" = 0 ]; then chown postgres "$DATA"; RUN=(runuser -u postgres --); fi

cleanup() { "${RUN[@]}" "$PG_BIN/pg_ctl" -D "$DATA" -m immediate stop >/dev/null 2>&1 || true; rm -rf "$DATA"; }
trap cleanup EXIT

"${RUN[@]}" "$PG_BIN/initdb" -D "$DATA" -U postgres -A trust >/dev/null
"${RUN[@]}" "$PG_BIN/pg_ctl" -D "$DATA" -l "$DATA/log" -o "-p $PORT -k $SOCK -c wal_level=logical -c listen_addresses=''" -w start >/dev/null

PSQL=(psql -X -q -v ON_ERROR_STOP=1 -h "$SOCK" -p "$PORT" -U postgres -d postgres)
"${PSQL[@]}" -f "$ROOT/tools/db/supabase-shim.sql" >/dev/null
for f in "$ROOT"/supabase/migrations/*.sql; do
  echo "migrate: $(basename "$f")"
  "${PSQL[@]}" -f "$f" >/dev/null
done
"${PSQL[@]}" -c 'create extension pgtap with schema extensions' >/dev/null

PGOPTIONS='--search_path=public,extensions' pg_prove -h "$SOCK" -p "$PORT" -U postgres -d postgres \
  "$ROOT"/supabase/tests/database/*.sql

if [ "$DOTNET_CHECKS" = 1 ]; then
  # The same commands as CI's database job, against this throwaway database.
  cd "$ROOT"
  export HEALTH360_TEST_DATABASE="Host=$SOCK;Port=$PORT;Username=postgres;Database=postgres"
  export HEALTH360_DRIFT_DATABASE="$HEALTH360_TEST_DATABASE"
  dotnet run --project tools/drift -c Release -p:ContinuousIntegrationBuild=true
  for project in Server Importers; do
    dotnet test --project "tests/Health360.$project.Tests" -c Release -p:ContinuousIntegrationBuild=true \
      --filter-trait "Category=Database"
  done
fi
