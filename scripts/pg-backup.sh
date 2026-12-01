#!/usr/bin/env bash
# Backup and restore for the Raggar database.
#
#   ./scripts/pg-backup.sh backup  [outdir]   pg_dump -Fc
#   ./scripts/pg-backup.sh restore <file>     pg_restore --clean --if-exists
#   ./scripts/pg-backup.sh verify  <file>     restore into a scratch database and count rows
#
# A backup nobody has restored is a file, not a backup — `verify` is the point of this script.
#
# Where the tools run: this deployment keeps PostgreSQL in a Docker container inside WSL, while the
# shell is on Windows with no psql installed. Commands are therefore sent through
# `wsl -e bash -lc "docker exec ..."`. A login shell is used on purpose — running `wsl -e docker`
# directly resolves through Windows interop and reaches a different daemon than the containers run
# on. Set PG_CONTAINER="" to use local binaries instead.

set -euo pipefail

: "${PG_CONTAINER:=}"

# Auto-detect the container publishing the database port instead of trusting a remembered name:
# this one is "bizdog-pg", and a single transposed letter costs an hour of "no such container".
if [ -z "${PG_CONTAINER}" ] && [ "${PG_CONTAINER:-auto}" != "local" ] && command -v wsl >/dev/null 2>&1; then
  PG_CONTAINER="$(wsl -e bash -lc "docker ps --filter publish=${PGPORT:-54321} --format '{{.Names}}' | head -1" 2>/dev/null | tr -d '')"
fi
: "${PGUSER:=postgres}"
: "${PGPASSWORD:=123456}"
: "${PGDATABASE:=raggar}"

export MSYS_NO_PATHCONV=1

have_local_pg() { command -v pg_dump >/dev/null 2>&1 && command -v psql >/dev/null 2>&1; }

if [ -z "${PG_CONTAINER}" ] && ! have_local_pg; then
  echo "PG_CONTAINER is empty but psql/pg_dump are not installed." >&2
  exit 2
fi

# Runs a shell snippet where the tools live.
run() {
  if [ -n "${PG_CONTAINER}" ]; then
    wsl -e bash -lc "PGPASSWORD='$PGPASSWORD' $1"
  else
    bash -lc "PGPASSWORD='$PGPASSWORD' $1"
  fi
}

backup() {
  local outdir="${1:-backups}"
  mkdir -p "$outdir"
  local file="$outdir/raggar-$(date +%Y%m%d-%H%M%S).dump"

  if [ -n "${PG_CONTAINER}" ]; then
    run "docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' pg_dump --format=custom --compress=6 --no-owner -U '$PGUSER' -d '$PGDATABASE'" >"$file"
  else
    run "pg_dump --format=custom --compress=6 --no-owner -U '$PGUSER' -d '$PGDATABASE'" >"$file"
  fi

  echo "wrote $file ($(du -h "$file" | cut -f1))"
}

restore() {
  local file="$1"
  [ -f "$file" ] || { echo "no such dump: $file" >&2; exit 2; }

  if [ -n "${PG_CONTAINER}" ]; then
    run "docker exec -i -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' pg_restore --no-owner --clean --if-exists -U '$PGUSER' -d '$PGDATABASE'" <"$file"
  else
    run "pg_restore --no-owner --clean --if-exists -U '$PGUSER' -d '$PGDATABASE'" <"$file"
  fi

  echo "restored $file into $PGDATABASE"
}

# Restores into a scratch database, counts what matters, then drops it.
verify() {
  local file="$1"
  [ -f "$file" ] || { echo "no such dump: $file" >&2; exit 2; }

  local scratch="raggar_verify_$$"

  if [ -n "${PG_CONTAINER}" ]; then
    run "docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' psql -q -U '$PGUSER' -d postgres -c 'CREATE DATABASE \"$scratch\"'" >/dev/null
    trap "run \"docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' psql -q -U '$PGUSER' -d postgres -c 'DROP DATABASE IF EXISTS \\\"$scratch\\\"'\" >/dev/null 2>&1 || true" EXIT
    run "docker exec -i -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' pg_restore --no-owner -U '$PGUSER' -d '$scratch'" <"$file" >/dev/null
    run "docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' psql -t -A -U '$PGUSER' -d '$scratch' -c \"
      SELECT 'tenants=' || count(*) FROM tenants
      UNION ALL SELECT 'spaces=' || count(*) FROM spaces
      UNION ALL SELECT 'documents=' || count(*) FROM documents
      UNION ALL SELECT 'chunks=' || count(*) FROM chunks
      UNION ALL SELECT 'chunks_with_embedding=' || count(*) FROM chunks WHERE embedding IS NOT NULL
      UNION ALL SELECT 'migrations=' || count(*) FROM schema_versions\""
    run "docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' psql -t -A -U '$PGUSER' -d '$scratch' -c \"SELECT 'vector=' || extversion FROM pg_extension WHERE extname='vector'\""
    run "docker exec -e PGPASSWORD='$PGPASSWORD' '$PG_CONTAINER' psql -t -A -U '$PGUSER' -d '$scratch' -c \"SELECT 'hnsw_indexes=' || count(*) FROM pg_indexes WHERE indexdef ILIKE '%hnsw%'\""
  else
    run "psql -q -U '$PGUSER' -d postgres -c 'CREATE DATABASE \"$scratch\"'" >/dev/null
    trap "run \"psql -q -U '$PGUSER' -d postgres -c 'DROP DATABASE IF EXISTS \\\"$scratch\\\"'\" >/dev/null 2>&1 || true" EXIT
    run "pg_restore --no-owner -U '$PGUSER' -d '$scratch'" <"$file" >/dev/null
    run "psql -t -A -U '$PGUSER' -d '$scratch' -c \"
      SELECT 'tenants=' || count(*) FROM tenants
      UNION ALL SELECT 'spaces=' || count(*) FROM spaces
      UNION ALL SELECT 'documents=' || count(*) FROM documents
      UNION ALL SELECT 'chunks=' || count(*) FROM chunks
      UNION ALL SELECT 'chunks_with_embedding=' || count(*) FROM chunks WHERE embedding IS NOT NULL
      UNION ALL SELECT 'migrations=' || count(*) FROM schema_versions\""
    run "psql -t -A -U '$PGUSER' -d '$scratch' -c \"SELECT 'vector=' || extversion FROM pg_extension WHERE extname='vector'\""
    run "psql -t -A -U '$PGUSER' -d '$scratch' -c \"SELECT 'hnsw_indexes=' || count(*) FROM pg_indexes WHERE indexdef ILIKE '%hnsw%'\""
  fi
}

case "${1:-backup}" in
  backup)  backup "${2:-backups}" ;;
  restore) restore "${2:?usage: $0 restore <file>}" ;;
  verify)  verify "${2:?usage: $0 verify <file>}" ;;
  *) echo "usage: $0 {backup [outdir]|restore <file>|verify <file>}" >&2; exit 2 ;;
esac