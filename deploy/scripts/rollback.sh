#!/usr/bin/env bash
# Roll the API back to the previously deployed tag (from .deployed-tags) or to an explicit tag.
# Usage: scripts/rollback.sh [image-tag]
# Does NOT roll back database migrations.
set -euo pipefail
cd "$(dirname "$0")/.."
if [ $# -ge 1 ]; then TAG="$1"; else
  TAG="$(tail -n 2 .deployed-tags | head -n 1)"
fi
[ -n "${TAG}" ] || { echo "no previous tag recorded"; exit 1; }
exec scripts/deploy.sh "${TAG}"
