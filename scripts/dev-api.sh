#!/usr/bin/env bash
# Runs the API for local development against the WSL PostgreSQL on localhost:54321.
#
#   ./scripts/dev-api.sh start     build, start, wait for /health
#   ./scripts/dev-api.sh stop      stop the process holding the build output
#   ./scripts/dev-api.sh restart   stop, build, start
#   ./scripts/dev-api.sh log       tail the log
#
# The stop step exists because a running Raggar.Api.exe locks bin/ and makes every later
# `dotnet build` fail with MSB3027; pkill does not reach a Windows process from Git Bash.

set -euo pipefail

export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}"
export ASPNETCORE_URLS="${ASPNETCORE_URLS:-http://localhost:5080}"
LOG="${LOG:-/tmp/raggar-api.log}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

stop() {
  powershell -NoProfile -Command \
    "Get-Process Raggar.Api -ErrorAction SilentlyContinue | Stop-Process -Force" >/dev/null 2>&1 || true
  sleep 1
}

build() {
  (cd "$ROOT" && dotnet build src/Raggar.Api -v q --nologo)
}

wait_healthy() {
  for _ in $(seq 1 45); do
    if [ "$(curl -s -o /dev/null -w '%{http_code}' -m 3 "${ASPNETCORE_URLS}/health" || true)" = "200" ]; then
      echo "up: ${ASPNETCORE_URLS}"
      return 0
    fi
    sleep 2
  done
  echo "did not become healthy; last log lines:" >&2
  tail -20 "$LOG" >&2
  return 1
}

case "${1:-start}" in
  start)
    stop
    build
    (cd "$ROOT" && nohup dotnet run --project src/Raggar.Api --no-launch-profile </dev/null >"$LOG" 2>&1 &)
    wait_healthy
    ;;
  stop)
    stop
    echo stopped
    ;;
  restart)
    stop
    build
    (cd "$ROOT" && nohup dotnet run --project src/Raggar.Api --no-launch-profile </dev/null >"$LOG" 2>&1 &)
    wait_healthy
    ;;
  log)
    tail -"${2:-40}" "$LOG"
    ;;
  *)
    echo "usage: $0 {start|stop|restart|log [n]}" >&2
    exit 2
    ;;
esac