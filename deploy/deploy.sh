#!/usr/bin/env bash
#
# Idempotent production redeploy for Hogsmeade.
#
# Steps:
#   1. Fetch and hard-reset the master branch to origin/master.
#   2. Render the project site snippet and start/reload the shared edge proxy (Caddy).
#   3. Build and start the production Compose stack (app profile + TLS overlay).
#   4. Apply EF Core database migrations.
#   5. Wait until /health/ready returns HTTP 200 (up to ~60s).
#
# Usage:
#   bash deploy/deploy.sh
#
# Options:
#   -h, --help    Show this help message and exit

set -euo pipefail

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
  sed -n '2,16p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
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

export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-hogsmeade}"
export EDGE_NETWORK="${EDGE_NETWORK:-edge}"
export EDGE_DIR="${EDGE_DIR:-/opt/edge}"
APEX_DOMAIN="${APEX_DOMAIN:-}"

# COMPOSE_PROJECT_NAME is exported for the app stack, so edge Compose calls
# must pass --project-name edge explicitly to stay in the separate edge project.

if [[ ! -f "$EDGE_DIR/compose.yaml" || ! -f "$EDGE_DIR/.env" ]]; then
  echo "ERROR: Shared edge proxy is not installed in ${EDGE_DIR} (missing compose.yaml or .env)." >&2
  echo "Install it once as a docker-group user before deploying:" >&2
  echo "  ACME_EMAIL=admin@example.com EDGE_DIR=${EDGE_DIR} bash deploy/edge/setup-edge.sh" >&2
  echo "If ${EDGE_DIR} does not exist yet or is not writable, create it as root first:" >&2
  echo "  sudo mkdir -p '${EDGE_DIR}/sites' && sudo chown -R $(id -un):$(id -un) '${EDGE_DIR}'" >&2
  exit 1
fi

if ! mkdir -p "$EDGE_DIR/sites" 2>/dev/null || [[ ! -w "$EDGE_DIR/sites" ]]; then
  echo "ERROR: Cannot write to ${EDGE_DIR}/sites. Check ownership of ${EDGE_DIR} for user '$(id -un)'." >&2
  exit 1
fi

# Render the site snippet atomically (temp file in the same directory + mv).
render_site_snippet() {
  local target="$1"
  local tmp
  tmp="$(mktemp "${target}.tmp.XXXXXX")"

  if [[ -n "$APEX_DOMAIN" && "$APEX_DOMAIN" != "$PUBLIC_DOMAIN" ]]; then
    cat > "$tmp" <<EOF
${APEX_DOMAIN} {
	redir https://${PUBLIC_DOMAIN}{uri} permanent
}

EOF
  fi

  cat >> "$tmp" <<EOF
${PUBLIC_DOMAIN} {
	encode zstd gzip
	header {
		Strict-Transport-Security "max-age=31536000; includeSubDomains"
		X-Content-Type-Options "nosniff"
		Referrer-Policy "strict-origin-when-cross-origin"
		-Server
	}
	reverse_proxy ${COMPOSE_PROJECT_NAME}-client:80
	log {
		output stdout
		format json
	}
}
EOF

  if [[ -n "${GRAFANA_AUTH_HASH:-}" ]]; then
    cat >> "$tmp" <<EOF

grafana.${PUBLIC_DOMAIN} {
	encode zstd gzip
	basic_auth {
		${GRAFANA_AUTH_USER:-admin} ${GRAFANA_AUTH_HASH}
	}
	reverse_proxy ${COMPOSE_PROJECT_NAME}-grafana:3000
	log {
		output stdout
		format json
	}
}
EOF
  fi

  chmod 644 "$tmp"
  mv -f "$tmp" "$target"
}

echo "==> [1/5] Updating repository (origin/master)..."
GIT_TERMINAL_PROMPT=0 git fetch origin --prune
GIT_TERMINAL_PROMPT=0 git checkout master
GIT_TERMINAL_PROMPT=0 git reset --hard origin/master

echo "==> [2/5] Configuring shared edge proxy (${EDGE_DIR})..."
SITE_FILE="${EDGE_DIR}/sites/${COMPOSE_PROJECT_NAME}.caddy"
render_site_snippet "$SITE_FILE"
echo "    Site snippet: ${SITE_FILE}"

docker compose --project-name edge --env-file "$EDGE_DIR/.env" -f "$EDGE_DIR/compose.yaml" up -d

# Retry briefly on cold start while the Caddy admin API comes up.
RELOADED=false
for _ in 1 2 3 4 5; do
  if docker compose --project-name edge --env-file "$EDGE_DIR/.env" -f "$EDGE_DIR/compose.yaml" \
    exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null 2>&1; then
    RELOADED=true
    break
  fi
  sleep 1
done
if [[ "$RELOADED" != true ]]; then
  echo "ERROR: Failed to reload Caddy configuration in ${EDGE_DIR}." >&2
  docker compose --project-name edge --env-file "$EDGE_DIR/.env" -f "$EDGE_DIR/compose.yaml" \
    exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile >&2 || true
  exit 1
fi

echo "==> [3/5] Building and starting Docker Compose stack (${COMPOSE_PROJECT_NAME})..."
docker compose --env-file .env \
  -f deploy/compose.yaml \
  -f deploy/compose.tls.yaml \
  --profile app \
  up -d --build --remove-orphans

echo "==> [4/5] Applying database migrations..."
bash deploy/migrate.sh

HEALTH_URL="https://${PUBLIC_DOMAIN}/health/ready"
echo "==> [5/5] Waiting for readiness at ${HEALTH_URL} (up to 60s)..."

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
  echo "  docker compose --project-name edge --env-file $EDGE_DIR/.env -f $EDGE_DIR/compose.yaml logs --tail=100" >&2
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
