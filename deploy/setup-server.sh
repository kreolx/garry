#!/usr/bin/env bash
#
# One-time idempotent bootstrap for a fresh Ubuntu 22.04 / 24.04 server.
#
# Preconditions (created manually before running this script):
#   - Docker Engine + Compose plugin installed
#   - deploy user exists and is in the sudo and docker groups
#
# This script verifies those preconditions, optionally installs an SSH key and
# hardens sshd, configures UFW, clones the repository, installs the shared edge
# proxy, generates a production .env (never overwritten) and runs the first deploy.
#
# Usage (as root):
#   ACME_EMAIL=admin@white-games.ru SSH_PUBKEY="ssh-ed25519 AAAA..." \
#     bash deploy/setup-server.sh
#
# Options:
#   -h, --help    Show this help message and exit

set -euo pipefail

usage() {
  cat <<'EOF'
One-time idempotent bootstrap for a fresh Ubuntu 22.04 / 24.04 server.

Preconditions (created manually before running this script):
  - Docker Engine + Compose plugin installed
  - deploy user exists and is in the sudo and docker groups

This script verifies those preconditions, optionally installs an SSH key and
hardens sshd, configures UFW, clones the repository, installs the shared edge
proxy, generates a production .env (never overwritten) and runs the first deploy.

Usage (as root):
  ACME_EMAIL=admin@white-games.ru SSH_PUBKEY="ssh-ed25519 AAAA..." \
    bash deploy/setup-server.sh

Environment variables:
  DEPLOY_USER           Deploy user name (default: deploy; must already exist)
  APP_DIR               Application directory (default: /opt/hogsmeade)
  REPO_URL              Git repository URL (default: https://github.com/kreolx/garry.git)
  BRANCH                Git branch to deploy (default: master)
  COMPOSE_PROJECT_NAME  Compose project name / prefix (default: hogsmeade)
  EDGE_DIR              Shared edge proxy directory (default: /opt/edge)
  EDGE_NETWORK          Shared external Docker network name (default: edge)
  HTTP_PORT             Public HTTP port for edge (default: 80)
  HTTPS_PORT            Public HTTPS port for edge (default: 443)
  PUBLIC_DOMAIN         Public game domain (default: garry.white-games.ru)
  APEX_DOMAIN           Apex redirect domain (default: white-games.ru; only one
                        project on the server should set it)
  ACME_EMAIL            Email for ACME / Let's Encrypt registration (REQUIRED)
  SSH_PUBKEY            Public SSH key for DEPLOY_USER (optional; if empty, skips
                        authorized_keys installation and sshd hardening)
EOF
}

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
  usage
  exit 0
fi

if [[ $# -gt 0 ]]; then
  echo "ERROR: Unknown argument: $1" >&2
  usage >&2
  exit 1
fi

if [[ "${EUID:-$(id -u)}" -ne 0 ]]; then
  echo "ERROR: This script must be run as root (for example, via sudo)." >&2
  exit 1
fi

DEPLOY_USER="${DEPLOY_USER:-deploy}"
APP_DIR="${APP_DIR:-/opt/hogsmeade}"
REPO_URL="${REPO_URL:-https://github.com/kreolx/garry.git}"
BRANCH="${BRANCH:-master}"
COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-hogsmeade}"
EDGE_DIR="${EDGE_DIR:-/opt/edge}"
EDGE_NETWORK="${EDGE_NETWORK:-edge}"
PUBLIC_DOMAIN="${PUBLIC_DOMAIN:-garry.white-games.ru}"
APEX_DOMAIN="${APEX_DOMAIN:-white-games.ru}"
ACME_EMAIL="${ACME_EMAIL:-}"
SSH_PUBKEY="${SSH_PUBKEY:-}"

if [[ -z "$ACME_EMAIL" ]]; then
  echo "ERROR: ACME_EMAIL is required for TLS certificate registration." >&2
  echo "Example: ACME_EMAIL=admin@white-games.ru bash $0" >&2
  exit 1
fi

export DEBIAN_FRONTEND=noninteractive

echo "==> [1/9] Updating apt index and installing base packages..."
apt-get update
apt-get install -y ca-certificates curl gnupg git ufw openssl sudo

echo "==> [2/9] Verifying Docker Engine and Compose plugin (pre-installed manually)..."
if ! command -v docker >/dev/null 2>&1; then
  echo "ERROR: Docker Engine is not installed. Install it manually, then re-run." >&2
  exit 1
fi
if ! docker compose version >/dev/null 2>&1; then
  echo "ERROR: Docker Compose plugin is not installed. Install docker-compose-plugin, then re-run." >&2
  exit 1
fi
echo "    Docker OK: $(docker --version)"
docker compose version

echo "==> [3/9] Verifying deploy user '${DEPLOY_USER}' (pre-created manually)..."
if ! id -u "$DEPLOY_USER" >/dev/null 2>&1; then
  echo "ERROR: User '${DEPLOY_USER}' does not exist. Create it manually, then re-run:" >&2
  echo "  sudo adduser --disabled-password --gecos \"\" ${DEPLOY_USER}" >&2
  echo "  sudo usermod -aG sudo,docker ${DEPLOY_USER}" >&2
  exit 1
fi
if ! id -nG "$DEPLOY_USER" | tr ' ' '\n' | grep -qx docker; then
  echo "ERROR: User '${DEPLOY_USER}' is not in the 'docker' group. Add it manually, then re-run:" >&2
  echo "  sudo usermod -aG docker ${DEPLOY_USER}" >&2
  exit 1
fi
echo "    User '${DEPLOY_USER}' exists and is in the docker group."

if [[ -n "$SSH_PUBKEY" ]]; then
  echo "==> [4/9] Installing SSH public key for '${DEPLOY_USER}' and hardening sshd..."
  DEPLOY_HOME="$(getent passwd "$DEPLOY_USER" | cut -d: -f6)"
  DEPLOY_HOME="${DEPLOY_HOME:-/home/${DEPLOY_USER}}"
  SSH_DIR="${DEPLOY_HOME}/.ssh"
  AUTH_KEYS="${SSH_DIR}/authorized_keys"

  install -d -m 700 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "$SSH_DIR"
  touch "$AUTH_KEYS"
  if ! grep -qxF "$SSH_PUBKEY" "$AUTH_KEYS"; then
    echo "$SSH_PUBKEY" >> "$AUTH_KEYS"
  fi
  chmod 600 "$AUTH_KEYS"
  chown "$DEPLOY_USER:$DEPLOY_USER" "$AUTH_KEYS"

  # Update sshd_config in place (replace active or commented directives, or append).
  SSHD_CONFIG="/etc/ssh/sshd_config"
  if [[ -f "$SSHD_CONFIG" ]]; then
    [[ -f "${SSHD_CONFIG}.hogsmeade-bak" ]] || cp "$SSHD_CONFIG" "${SSHD_CONFIG}.hogsmeade-bak"
    for directive in \
      "PasswordAuthentication no" \
      "PermitRootLogin prohibit-password" \
      "ChallengeResponseAuthentication no"; do
      key="${directive%% *}"
      if grep -qE "^[#[:space:]]*${key}[[:space:]]" "$SSHD_CONFIG"; then
        sed -i -E "s|^[#[:space:]]*${key}[[:space:]].*|${directive}|" "$SSHD_CONFIG"
      else
        echo "$directive" >> "$SSHD_CONFIG"
      fi
    done
  fi

  # Drop-in sorted before 50-cloud-init.conf so cloud images cannot re-enable password auth.
  if [[ -d /etc/ssh/sshd_config.d ]]; then
    cat > /etc/ssh/sshd_config.d/00-hogsmeade-hardening.conf <<'EOF'
PasswordAuthentication no
PermitRootLogin prohibit-password
ChallengeResponseAuthentication no
EOF
    chmod 644 /etc/ssh/sshd_config.d/00-hogsmeade-hardening.conf
  fi

  # Validate configuration before reloading so we never lock out SSH access.
  sshd -t
  systemctl reload ssh
else
  echo "==> [4/9] SSH_PUBKEY not provided; skipping key install and sshd hardening."
fi

echo "==> [5/9] Configuring UFW firewall (OpenSSH, 80/tcp, 443/tcp)..."
ufw allow OpenSSH
ufw allow 80/tcp
ufw allow 443/tcp
ufw --force enable

echo "==> [6/9] Preparing repository at ${APP_DIR}..."
mkdir -p "$(dirname "$APP_DIR")"
if [[ ! -d "${APP_DIR}/.git" ]]; then
  # /opt is root-owned, so pre-create APP_DIR and hand it to DEPLOY_USER before cloning.
  mkdir -p "$APP_DIR"
  chown "$DEPLOY_USER:$DEPLOY_USER" "$APP_DIR"
  sudo -u "$DEPLOY_USER" env GIT_TERMINAL_PROMPT=0 git clone --branch "$BRANCH" "$REPO_URL" "$APP_DIR"
else
  chown -R "$DEPLOY_USER:$DEPLOY_USER" "$APP_DIR"
  sudo -u "$DEPLOY_USER" env GIT_TERMINAL_PROMPT=0 git -C "$APP_DIR" remote set-url origin "$REPO_URL"
  sudo -u "$DEPLOY_USER" env GIT_TERMINAL_PROMPT=0 git -C "$APP_DIR" fetch origin --prune
fi

echo "==> [7/9] Installing shared edge proxy at ${EDGE_DIR}..."
mkdir -p "$EDGE_DIR"
chown "$DEPLOY_USER:$DEPLOY_USER" "$EDGE_DIR"
sudo -u "$DEPLOY_USER" env \
  ACME_EMAIL="$ACME_EMAIL" \
  EDGE_DIR="$EDGE_DIR" \
  EDGE_NETWORK="$EDGE_NETWORK" \
  HTTP_PORT="${HTTP_PORT:-80}" \
  HTTPS_PORT="${HTTPS_PORT:-443}" \
  bash "${APP_DIR}/deploy/edge/setup-edge.sh"

ENV_FILE="${APP_DIR}/.env"
if [[ ! -f "$ENV_FILE" ]]; then
  echo "==> [8/9] Generating ${ENV_FILE} with a strong random POSTGRES_PASSWORD..."
  POSTGRES_PASSWORD="$(openssl rand -hex 32)"
  cat > "$ENV_FILE" <<EOF
# Production environment for Hogsmeade (generated by deploy/setup-server.sh).
# Never commit this file. Back it up securely; it is never overwritten by setup-server.sh.

COMPOSE_PROJECT_NAME=${COMPOSE_PROJECT_NAME}
EDGE_DIR=${EDGE_DIR}
EDGE_NETWORK=${EDGE_NETWORK}

PUBLIC_DOMAIN=${PUBLIC_DOMAIN}
APEX_DOMAIN=${APEX_DOMAIN}
ACME_EMAIL=${ACME_EMAIL}

POSTGRES_DB=hogsmeade
POSTGRES_USER=hogsmeade
POSTGRES_PASSWORD=${POSTGRES_PASSWORD}

# VK ID is enabled by default. Fill in VK_ID_CLIENT_ID and VK_ID_SERVICE_TOKEN from the
# VK ID business cabinet for VK login to become active, then redeploy:
VK_ID_ENABLED=true
# VK_ID_CLIENT_ID=
# VK_ID_SERVICE_TOKEN=
# VK_ID_REDIRECT_URI=https://${PUBLIC_DOMAIN}/api/auth/vk/callback
# VK Mini App and VK Votes are disabled by default. Uncomment and fill in the variables below
# to enable them, then redeploy:
# VK_MINI_APP_ENABLED=false
# VK_MINI_APP_APP_ID=
# VK_MINI_APP_SECRET=
# VK_VOTES_ENABLED=false
# VK_VOTES_APP_ID=
# VK_VOTES_SECRET=
# VK_VOTES_ITEM_PHOTO_URL=
# Yandex ID OAuth (callback URL: https://${PUBLIC_DOMAIN}/api/auth/yandex/callback)
# YANDEX_ID_ENABLED=true
# YANDEX_ID_CLIENT_ID=
# YANDEX_ID_CLIENT_SECRET=
# YANDEX_ID_REDIRECT_URI=https://${PUBLIC_DOMAIN}/api/auth/yandex/callback
EOF
  chmod 600 "$ENV_FILE"
  chown "$DEPLOY_USER:$DEPLOY_USER" "$ENV_FILE"
else
  echo "==> [8/9] ${ENV_FILE} already exists; leaving existing configuration untouched."
  echo "    Defaults for missing keys: COMPOSE_PROJECT_NAME=hogsmeade, EDGE_DIR=/opt/edge, EDGE_NETWORK=edge."
fi

echo "==> [9/9] Running first deployment as '${DEPLOY_USER}'..."
if ! sudo -u "$DEPLOY_USER" bash "${APP_DIR}/deploy/deploy.sh"; then
  echo "" >&2
  echo "WARNING: First deploy did not complete successfully." >&2
  echo "If /health/ready timed out, make sure DNS A records for ${APEX_DOMAIN} and ${PUBLIC_DOMAIN}" >&2
  echo "point to this server so Caddy can issue a TLS certificate, then re-run:" >&2
  echo "  sudo -u ${DEPLOY_USER} bash ${APP_DIR}/deploy/deploy.sh" >&2
  exit 1
fi

echo ""
echo "============================================================"
echo " Hogsmeade server bootstrap complete"
echo "============================================================"
echo " Deploy user:    ${DEPLOY_USER}"
echo " App directory:  ${APP_DIR}"
echo " Project name:   ${COMPOSE_PROJECT_NAME}"
echo " Edge directory: ${EDGE_DIR} (network: ${EDGE_NETWORK})"
echo " Environment:    ${ENV_FILE} (chmod 600, strong POSTGRES_PASSWORD generated)"
echo " ACME email:     ${ACME_EMAIL} (edge ACME registration)"
echo ""
echo " Next steps:"
echo "  1. DNS: point A records for both ${APEX_DOMAIN} and ${PUBLIC_DOMAIN}"
echo "     to this server's public IPv4 address (required for TLS issuance)."
echo "  2. GitHub Actions secrets (repo Settings -> Secrets and variables -> Actions):"
echo "       DEPLOY_HOST     = <server public IP or hostname>"
echo "       DEPLOY_USER     = ${DEPLOY_USER}"
echo "       DEPLOY_SSH_KEY  = <private SSH key matching the installed public key>"
echo "       DEPLOY_PORT     = 22"
echo "       DEPLOY_APP_DIR  = ${APP_DIR} (optional, defaults to /opt/hogsmeade)"
echo "  3. Verify the deployment:"
echo "       curl -fsS https://${PUBLIC_DOMAIN}/health/live"
echo "       curl -fsS https://${PUBLIC_DOMAIN}/health/ready"
echo "============================================================"
