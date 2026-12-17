#!/usr/bin/env bash
# Roll the API back to the previously deployed tag, or to a named tag that was already deployed and healthy here.
# Usage: scripts/rollback.sh [git-sha]
# Safety rules (the one place production rollback happens - Render is suspended and must stay off):
#   - only tags listed in .deployed-tags (they passed /health/ready on this host) are accepted;
#   - the target must differ from the running tag;
#   - the image is re-verified against the digest recorded when it was deployed (.deployed-log) and its OCI revision label;
#   - /health/ready is checked after the switch (deploy.sh); if the rolled-back version is unhealthy the script stops with
#     exit 1 and says so - nothing is retried and nothing else is touched.
# Does NOT roll back database migrations: check the migration compatibility note in deploy/RUNBOOK.md first.
set -euo pipefail
cd "$(dirname "$0")/.."

STATE=.deployed-tags
LOG=.deployed-log
[ -s "${STATE}" ] || { echo "no deployed tag recorded in ${STATE}" >&2; exit 1; }

CURRENT="$(tail -n 1 "${STATE}")"
if [ $# -ge 1 ]; then
  TAG="$1"
  [[ "${TAG}" =~ ^[0-9a-f]{40}$ ]] || { echo "refused: '${TAG}' is not a 40-character git SHA" >&2; exit 2; }
  grep -qxF "${TAG}" "${STATE}" || { echo "refused: ${TAG} was never deployed healthy on this host (not in ${STATE})" >&2; exit 1; }
else
  TAG="$(grep -vxF "${CURRENT}" "${STATE}" | tail -n 1 || true)"
  [ -n "${TAG}" ] || { echo "no previous tag recorded"; exit 1; }
fi
[ "${TAG}" != "${CURRENT}" ] || { echo "refused: ${TAG} is already the running tag" >&2; exit 1; }

DIGEST=""
if [ -f "${LOG}" ]; then
  DIGEST="$(awk -v t="${TAG}" '$2 == t && $3 ~ /^sha256:[0-9a-f]{64}$/ { d = $3 } END { print d }' "${LOG}")"
fi
[ -n "${DIGEST}" ] || echo "WARNING: no digest recorded for ${TAG} (deployed before digests were logged); only its OCI revision label is verified." >&2

echo "Rolling back ${CURRENT} -> ${TAG}"
exec scripts/deploy.sh "${TAG}" ${DIGEST:+"${DIGEST}"}
