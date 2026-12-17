#!/usr/bin/env bash
# Verify a pulled API image before traffic is switched to it.
# Usage: scripts/verify-image.sh <image-ref> <git-sha> [expected-digest]
#   - the image label org.opencontainers.image.revision must equal <git-sha>  (the image was built from that commit)
#   - when [expected-digest] (sha256:<64 hex>) is given, the image must carry exactly that registry digest
#     (the one the release workflow pushed), so a moved or re-pushed tag cannot be deployed by mistake.
# Prints the image's registry digest on stdout. Exit codes: 0 verified, 1 mismatch, 2 bad usage.
set -euo pipefail

IMAGE="${1:?usage: verify-image.sh <image-ref> <git-sha> [expected-digest]}"
SHA="${2:?usage: verify-image.sh <image-ref> <git-sha> [expected-digest]}"
EXPECTED_DIGEST="${3:-}"

[[ "${SHA}" =~ ^[0-9a-f]{40}$ ]] || { echo "refused: '${SHA}' is not a 40-character git SHA" >&2; exit 2; }
if [ -n "${EXPECTED_DIGEST}" ] && [[ ! "${EXPECTED_DIGEST}" =~ ^sha256:[0-9a-f]{64}$ ]]; then
  echo "refused: '${EXPECTED_DIGEST}' is not a sha256 digest" >&2
  exit 2
fi

revision="$(docker image inspect --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "${IMAGE}")"
if [ "${revision}" != "${SHA}" ]; then
  echo "MISMATCH: ${IMAGE} was built from '${revision:-<no revision label>}', expected ${SHA}" >&2
  exit 1
fi

repo="${IMAGE%:*}"
digests="$(docker image inspect --format '{{ range .RepoDigests }}{{ println . }}{{ end }}' "${IMAGE}")"
actual="$(printf '%s\n' "${digests}" | sed -n "s|^${repo}@||p" | head -n 1)"

if [ -n "${EXPECTED_DIGEST}" ] && ! printf '%s\n' "${digests}" | grep -Fxq "${repo}@${EXPECTED_DIGEST}"; then
  echo "MISMATCH: ${IMAGE} has digest '${actual:-<none>}', expected ${EXPECTED_DIGEST}" >&2
  exit 1
fi

printf '%s\n' "${actual}"
