#!/usr/bin/env bash
#
# Apply EF Core migrations to the production PostgreSQL database.
#
# The server runtime image has no .NET SDK, so migrations run in a one-off
# mcr.microsoft.com/dotnet/sdk:10.0 container attached to the project default
# network (<COMPOSE_PROJECT_NAME>_default, or COMPOSE_NETWORK if set).
#
# Usage:
#   bash deploy/migrate.sh
#
# Options:
#   -h, --help    Show this help message and exit

set -euo pipefail

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
  sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
  exit 0
fi

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# Load environment variables from .env and export them to child processes.
set -a; [ -f "$ROOT/.env" ] && . "$ROOT/.env"; set +a

COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-hogsmeade}"
COMPOSE_NETWORK="${COMPOSE_NETWORK:-${COMPOSE_PROJECT_NAME}_default}"

if [[ -z "${POSTGRES_PASSWORD:-}" ]]; then
  echo "ERROR: POSTGRES_PASSWORD is empty or unset. Set a strong POSTGRES_PASSWORD in $ROOT/.env." >&2
  exit 1
fi

if [[ "$POSTGRES_PASSWORD" == *hogsmeade_dev_password* ]]; then
  echo "ERROR: POSTGRES_PASSWORD contains the development password 'hogsmeade_dev_password', which is forbidden in Production." >&2
  exit 1
fi

DB_NAME="${POSTGRES_DB:-hogsmeade}"
DB_USER="${POSTGRES_USER:-hogsmeade}"
CONNECTION_STRING="Host=postgres;Port=5432;Database=${DB_NAME};Username=${DB_USER};Password=${POSTGRES_PASSWORD}"
PROJECT="server/Hogsmeade.Server/Hogsmeade.Server.csproj"

echo "==> Restoring pinned dotnet tools, NuGet packages and applying EF Core migrations..."
echo "    Database: ${DB_USER}@postgres:5432/${DB_NAME}"
echo "    Network:  ${COMPOSE_NETWORK}"
echo "    Project:  ${PROJECT}"

docker run --rm --network "$COMPOSE_NETWORK" \
  -e "ConnectionStrings__Postgres=${CONNECTION_STRING}" \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -v "$ROOT:/src" -w /src \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  bash -lc "dotnet tool restore && dotnet restore server/Hogsmeade.Server/Hogsmeade.Server.csproj && dotnet ef database update --project server/Hogsmeade.Server/Hogsmeade.Server.csproj --startup-project server/Hogsmeade.Server/Hogsmeade.Server.csproj"

echo "==> Migrations applied successfully."
