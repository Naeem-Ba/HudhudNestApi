#!/usr/bin/env bash
# Deploy (or re-deploy) an API image tag on the VPS, with health check and automatic rollback.
# Usage (as deploy, in /opt/hudhudnest):  scripts/deploy.sh <git-sha> [sha256:<expected-image-digest>]
# The tag must be a full git SHA (never "latest"). Before traffic is switched, scripts/verify-image.sh checks that the pulled
# image was built from that commit (OCI label) and, when a digest is given, that it is exactly the image the release
# workflow pushed. A mismatch aborts with the running version untouched.
# Migrations are NOT run here on purpose: several pending migrations are irreversible data fixes.
# Run scripts/migrate.sh <tag> explicitly first when the release contains migrations.
# Safe to re-run with the same tag.
set -euo pipefail
cd "$(dirname "$0")/.."

TAG="${1:?usage: deploy.sh <git-sha> [sha256:<expected-image-digest>]}"
EXPECTED_DIGEST="${2:-}"
[[ "${TAG}" =~ ^[0-9a-f]{40}$ ]] || { echo "refused: image tag must be a full 40-character git SHA, got '${TAG}'" >&2; exit 2; }
REPO="$(grep -E '^API_IMAGE=' .env | cut -d= -f2- | sed 's/:[^:/]*$//')"
NEW_IMAGE="${REPO}:${TAG}"
STATE=.deployed-tags            # newest last, one tag per line (rollback.sh reads it)
LOG=.deployed-log               # "<utc time> <tag> <image digest>": what each healthy deploy really was
PREV_IMAGE="$(grep -E '^API_IMAGE=' .env | cut -d= -f2-)"

set_image() { sed -i "s|^API_IMAGE=.*|API_IMAGE=$1|" .env; }
# The digest the running container's /api/operational/version reports (docker-compose.yml passes it through).
set_digest() {
  if grep -qE '^API_IMAGE_DIGEST=' .env; then sed -i "s|^API_IMAGE_DIGEST=.*|API_IMAGE_DIGEST=$1|" .env
  else printf 'API_IMAGE_DIGEST=%s\n' "$1" >> .env; fi
}
PREV_DIGEST="$(grep -E '^API_IMAGE_DIGEST=' .env | cut -d= -f2- || true)"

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
NEW_DIGEST="$("$(dirname "$0")/verify-image.sh" "${NEW_IMAGE}" "${TAG}" "${EXPECTED_DIGEST}")" || {
  echo "ABORT: image verification failed; nothing was changed." >&2
  exit 1
}
echo "Verified ${NEW_IMAGE} (digest ${NEW_DIGEST:-unknown})"
set_image "${NEW_IMAGE}"
set_digest "${NEW_DIGEST}"
docker compose up -d --remove-orphans

if health; then
  echo "${TAG}" >> "${STATE}"
  echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) ${TAG} ${NEW_DIGEST:-unknown}" >> "${LOG}"
  echo "Deployed ${NEW_IMAGE}: /health/ready OK"
  # keep the last 3 API images, prune dangling layers
  docker image ls "${REPO}" --format '{{.Repository}}:{{.Tag}}' | tail -n +4 | xargs -r docker image rm || true
  docker image prune -f >/dev/null
else
  echo "UNHEALTHY: rolling back to ${PREV_IMAGE}" >&2
  docker compose logs --tail 80 api >&2 || true
  set_image "${PREV_IMAGE}"
  set_digest "${PREV_DIGEST}"
  docker compose up -d
  health && echo "Rollback healthy" >&2 || echo "ROLLBACK ALSO UNHEALTHY - investigate now" >&2
  exit 1
fi
