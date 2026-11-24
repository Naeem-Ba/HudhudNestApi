#!/usr/bin/env bash
# Run EF Core migrations once, explicitly, BEFORE deploying the matching API tag.
# Usage (as deploy, in /opt/hudhudnest):  scripts/migrate.sh <image-tag>
# Back up the database first (Supabase backups or the "Encrypted PostgreSQL Backup" workflow).
set -euo pipefail
cd "$(dirname "$0")/.."
TAG="${1:?usage: migrate.sh <image-tag>}"
REPO="$(grep -E '^MIGRATOR_IMAGE=' .env | cut -d= -f2- | sed 's/:[^:/]*$//')"
IMAGE="${REPO}:${TAG}"
read -r -p "Run migrations from ${IMAGE} against PRODUCTION? Type yes: " ok
[ "${ok}" = "yes" ] || { echo "aborted"; exit 1; }
grep -q '^ConnectionStrings__DefaultConnection=.' api.env || {
  echo "api.env lacks ConnectionStrings__DefaultConnection (the Migrator in Testing mode reads only that key)" >&2; exit 1; }
docker pull "${IMAGE}"
sed -i "s|^MIGRATOR_IMAGE=.*|MIGRATOR_IMAGE=${IMAGE}|" .env
# Same mode CI uses for the Migrator (see memory/runbook): Testing, with the Production DB string.
docker compose --profile migrate run --rm -e DOTNET_ENVIRONMENT=Testing migrator
