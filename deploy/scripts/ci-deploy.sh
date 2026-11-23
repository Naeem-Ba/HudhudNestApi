#!/usr/bin/env bash
# Forced command for the GitHub Actions deploy key. In /home/deploy/.ssh/authorized_keys:
#   command="/opt/hudhudnest/scripts/ci-deploy.sh",no-pty,no-port-forwarding,no-agent-forwarding,no-X11-forwarding ssh-ed25519 AAAA... gha-deploy
# The only thing that key can do is deploy one full git SHA tag.
set -euo pipefail
TAG="${SSH_ORIGINAL_COMMAND:-}"
[[ "${TAG}" =~ ^[0-9a-f]{40}$ ]] || { echo "refused: expected a 40-char git SHA" >&2; exit 2; }
exec /opt/hudhudnest/scripts/deploy.sh "${TAG}"
