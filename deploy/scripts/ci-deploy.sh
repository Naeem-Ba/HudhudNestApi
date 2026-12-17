#!/usr/bin/env bash
# Forced command for the GitHub Actions deploy key. In /home/deploy/.ssh/authorized_keys:
#   command="/opt/hudhudnest/scripts/ci-deploy.sh",no-pty,no-port-forwarding,no-agent-forwarding,no-X11-forwarding ssh-ed25519 AAAA... gha-deploy
# The only things that key can do:
#   <40-hex git SHA> [sha256:<64 hex digest>]   deploy that image tag (digest, when given, must match the pulled image)
#   rollback [<40-hex git SHA>]                 go back to the previous (or a named) tag that was already deployed healthy
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CMD="${SSH_ORIGINAL_COMMAND:-}"

SHA_RE='[0-9a-f]{40}'
DIGEST_RE='sha256:[0-9a-f]{64}'

if [[ "${CMD}" =~ ^(${SHA_RE})$ ]]; then
  exec "${HERE}/deploy.sh" "${BASH_REMATCH[1]}"
elif [[ "${CMD}" =~ ^(${SHA_RE})\ (${DIGEST_RE})$ ]]; then
  exec "${HERE}/deploy.sh" "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}"
elif [[ "${CMD}" == "rollback" ]]; then
  exec "${HERE}/rollback.sh"
elif [[ "${CMD}" =~ ^rollback\ (${SHA_RE})$ ]]; then
  exec "${HERE}/rollback.sh" "${BASH_REMATCH[1]}"
fi

echo "refused: expected '<40-char git SHA> [sha256:<digest>]' or 'rollback [<40-char git SHA>]'" >&2
exit 2
