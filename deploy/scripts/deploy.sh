#!/usr/bin/env bash
# Deploy (or re-deploy) an API image tag on the VPS, with health check and automatic rollback.
# Usage (as deploy, in /opt/hudhudnest):  scripts/deploy.sh <image-tag>
# Migrations are NOT run here on purpose: several pending migrations are irreversible data fixes.
# Run scripts/migrate.sh <tag> explicitly first when the release contains migrations.
# Safe to re-run with the same tag.
set -euo pipefail
cd "$(dirname "$0")/.."

TAG="${1:?usage: deploy.sh <image-tag>}"
REPO="$(grep -E '^API_IMAGE=' .env | cut -d= -f2- | sed 's/:[^:/]*$//')"
NEW_IMAGE="${REPO}:${TAG}"
STATE=.deployed-tags            # newest last
PREV_IMAGE="$(grep -E '^API_IMAGE=' .env | cut -d= -f2-)"

set_image() { sed -i "s|^API_IMAGE=.*|API_IMAGE=$1|" .env; }

health() {
  for i in $(seq 1 30); do
    if docker compose exec -T caddy wget -q -O /dev/null -T 5 http://api:8080/health/ready; then
      return 0
    fi
    sleep 5
  done
  return 1
}

echo "Pulling ${NEW_IMAGE}"
docker pull "${NEW_IMAGE}"
set_image "${NEW_IMAGE}"
docker compose up -d --remove-orphans

if health; then
  echo "${TAG}" >> "${STATE}"
  echo "Deployed ${NEW_IMAGE}: /health/ready OK"
  # keep the last 3 API images, prune dangling layers
  docker image ls "${REPO}" --format '{{.Repository}}:{{.Tag}}' | tail -n +4 | xargs -r docker image rm || true
  docker image prune -f >/dev/null
else
  echo "UNHEALTHY: rolling back to ${PREV_IMAGE}" >&2
  docker compose logs --tail 80 api >&2 || true
  set_image "${PREV_IMAGE}"
  docker compose up -d
  health && echo "Rollback healthy" >&2 || echo "ROLLBACK ALSO UNHEALTHY - investigate now" >&2
  exit 1
fi
