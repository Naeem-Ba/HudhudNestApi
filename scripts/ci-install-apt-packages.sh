#!/usr/bin/env bash
# Install CI helper packages without letting a flaky Ubuntu mirror fail the job.
#
# Usage: scripts/ci-install-apt-packages.sh "<command> [<command>...]" <package> [<package>...]
#
# 1. If every listed command is already on PATH, nothing is installed. The GitHub-hosted
#    runner image ships some of these tools, and skipping apt removes the network
#    dependency entirely in that case.
# 2. Otherwise apt-get update + install are retried with short network timeouts. A
#    mirror that cannot be resolved (observed 2026-11-11: "Temporary failure resolving
#    'azure.archive.ubuntu.com'", which made one apt-get run take 7 minutes and then fail)
#    now fails fast per attempt instead of hanging, and the whole sequence is retried.
# 3. The unrelated Microsoft package source that the runner image pre-configures is
#    dropped on the last attempt, because apt-get update fails closed when ANY configured
#    source errors (observed earlier: HTTP 403 from packages.microsoft.com).
#
# If the packages still cannot be installed after all attempts the script exits non-zero,
# so a real failure is never masked.
set -euo pipefail

if [ "$#" -lt 2 ]; then
  echo "usage: $0 \"<command> [<command>...]\" <package> [<package>...]" >&2
  exit 2
fi

required_commands="$1"
shift

missing=""
for cmd in ${required_commands}; do
  if ! command -v "${cmd}" >/dev/null 2>&1; then
    missing="${missing} ${cmd}"
  fi
done

if [ -z "${missing}" ]; then
  echo "All required commands already present (${required_commands}); skipping apt."
  exit 0
fi
echo "Missing commands:${missing}; installing: $*"

apt_options=(
  -o Acquire::Retries=2
  -o Acquire::http::Timeout=15
  -o Acquire::https::Timeout=15
  -o Acquire::ForceIPv4=true
)

# apt's own timeouts do not cover DNS resolution, so a dead mirror can keep a single
# apt-get running for many minutes (a first version of this script was cancelled by the
# 40-minute job timeout while stuck in apt). Every apt-get therefore runs under
# `timeout`, and the whole install has a hard time budget.
budget_seconds="${APT_INSTALL_BUDGET_SECONDS:-480}"
per_command_seconds="${APT_COMMAND_TIMEOUT_SECONDS:-150}"
started="${SECONDS}"

run_apt() {
  local remaining=$((budget_seconds - (SECONDS - started)))
  if [ "${remaining}" -le 20 ]; then
    echo "::error::apt time budget (${budget_seconds}s) exhausted." >&2
    return 124
  fi
  local limit="${per_command_seconds}"
  if [ "${remaining}" -lt "${limit}" ]; then
    limit="${remaining}"
  fi
  sudo timeout --kill-after=10 "${limit}" apt-get "${apt_options[@]}" "$@"
}

max_attempts=4
for attempt in $(seq 1 "${max_attempts}"); do
  if [ "${attempt}" = "${max_attempts}" ]; then
    echo "::warning::apt failed ${attempt} times; dropping the unrelated Microsoft package source for the last attempt." >&2
    sudo rm -f /etc/apt/sources.list.d/microsoft-prod.list
  fi

  if run_apt update && run_apt install -y --no-install-recommends "$@"; then
    exit 0
  fi

  if [ $((budget_seconds - (SECONDS - started))) -le 20 ]; then
    break
  fi

  if [ "${attempt}" != "${max_attempts}" ]; then
    delay=$((attempt * 10))
    echo "apt attempt ${attempt}/${max_attempts} failed; retrying in ${delay}s..." >&2
    sleep "${delay}"
  fi
done

echo "::error::Could not install: $* within ${budget_seconds}s." >&2
exit 1
