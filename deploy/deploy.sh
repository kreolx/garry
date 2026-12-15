#!/usr/bin/env bash
#
# Idempotent production redeploy for Hogsmeade.
#
# Steps:
#   1. Fetch and hard-reset the master branch to origin/master.
#   2. Build and start the production Compose stack (app + tls profiles).
#   3. Apply EF Core database migrations.
#   4. Wait until /health/ready returns HTTP 200 (up to ~60s).
#
# Usage:
#   bash deploy/deploy.sh
#
# Options:
#   -h, --help    Show this help message and exit

set -euo pipefail

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
  sed -n '2,15p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
  exit 0
fi

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

# Load .env (PUBLIC_DOMAIN and POSTGRES_* are required for production).
set -a; [ -f "$ROOT/.env" ] && . "$ROOT/.env"; set +a

if [[ -z "${PUBLIC_DOMAIN:-}" ]]; then
  echo "ERROR: PUBLIC_DOMAIN is empty or unset. Set it in $ROOT/.env." >&2
  exit 1
fi

echo "==> [1/4] Updating repository (origin/master)..."
GIT_TERMINAL_PROMPT=0 git fetch origin --prune
GIT_TERMINAL_PROMPT=0 git checkout master
GIT_TERMINAL_PROMPT=0 git reset --hard origin/master

echo "==> [2/4] Building and starting Docker Compose stack (hogsmeade)..."
docker compose --env-file .env \
  -f deploy/compose.yaml \
  -f deploy/compose.tls.yaml \
  --profile app --profile tls \
  up -d --build --remove-orphans

echo "==> [3/4] Applying database migrations..."
bash deploy/migrate.sh

HEALTH_URL="https://${PUBLIC_DOMAIN}/health/ready"
echo "==> [4/4] Waiting for readiness at ${HEALTH_URL} (up to 60s)..."

READY=false
SECONDS=0
while (( SECONDS < 60 )); do
  if curl -fsS --max-time 5 "$HEALTH_URL" >/dev/null 2>&1; then
    READY=true
    break
  fi
  printf '.'
  sleep 2
done
printf '\n'

if [[ "$READY" != true ]]; then
  echo "ERROR: Service did not become ready at ${HEALTH_URL} within 60 seconds." >&2
  echo "Inspect container status and logs:" >&2
  echo "  docker compose --env-file .env -f deploy/compose.yaml -f deploy/compose.tls.yaml ps" >&2
  echo "  docker compose --env-file .env -f deploy/compose.yaml -f deploy/compose.tls.yaml logs --tail=100" >&2
  exit 1
fi

echo "==> Service is healthy and ready."
echo ""
echo "============================================================"
echo " Hogsmeade deploy complete ($(git rev-parse --short HEAD))"
echo "============================================================"
echo "  Site:         https://${PUBLIC_DOMAIN}/"
echo "  API:          https://${PUBLIC_DOMAIN}/api/"
echo "  WebSocket:    wss://${PUBLIC_DOMAIN}/ws"
echo "  Health live:  https://${PUBLIC_DOMAIN}/health/live"
echo "  Health ready: https://${PUBLIC_DOMAIN}/health/ready"
echo "============================================================"
