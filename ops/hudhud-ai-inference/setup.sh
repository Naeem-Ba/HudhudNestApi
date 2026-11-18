#!/usr/bin/env bash
# Hudhud AI inference host: one stateless Ubuntu 24.04 machine running llama.cpp's llama-server behind Caddy (TLS).
# Run as root on a fresh server, once, after you have bought it. Idempotent: running it again upgrades in place.
#
#   AI_DOMAIN=ai.example.org \
#   MODEL_URL=https://.../model-Q4_K_M.gguf MODEL_SHA256=<64 hex> \
#   LLAMA_CPP_TAG=b6000 \
#   bash setup.sh
#
# Optional: PARALLEL (default 2), CTX_PER_SLOT (default 4096), THREADS (default: physical cores),
#           ALLOW_FROM (space-separated source addresses allowed to reach 443; default: anyone, key still required).
#
# Holds no database, no user data and no message logs. Nothing here is deployed automatically.
set -euo pipefail

: "${AI_DOMAIN:?set AI_DOMAIN, e.g. ai.example.org (its DNS A record must point to this server)}"
: "${MODEL_URL:?set MODEL_URL to the GGUF file chosen by the evaluation}"
: "${MODEL_SHA256:?set MODEL_SHA256 (the download is refused without it)}"
: "${LLAMA_CPP_TAG:?set LLAMA_CPP_TAG to a llama.cpp release tag, e.g. b6000}"
PARALLEL="${PARALLEL:-2}"
CTX_PER_SLOT="${CTX_PER_SLOT:-4096}"
THREADS="${THREADS:-$(lscpu -p=core | grep -v '^#' | sort -u | wc -l)}"
ALLOW_FROM="${ALLOW_FROM:-}"

[[ "$(id -u)" == 0 ]] || { echo "run as root" >&2; exit 1; }
[[ "$MODEL_SHA256" =~ ^[0-9a-f]{64}$ ]] || { echo "MODEL_SHA256 must be 64 lowercase hex characters" >&2; exit 1; }

echo "== packages and automatic security updates"
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q build-essential cmake git curl ca-certificates ufw fail2ban unattended-upgrades \
  debian-keyring debian-archive-keyring apt-transport-https gnupg
dpkg-reconfigure -f noninteractive unattended-upgrades

echo "== firewall: SSH and HTTPS only"
ufw default deny incoming
ufw default allow outgoing
ufw allow 22/tcp
ufw delete allow 443/tcp >/dev/null 2>&1 || true
if [[ -n "$ALLOW_FROM" ]]; then
  for source in $ALLOW_FROM; do ufw allow from "$source" to any port 443 proto tcp; done
else
  ufw allow 443/tcp
fi
ufw allow 80/tcp   # only for the TLS certificate challenge; Caddy redirects everything else to 443
ufw --force enable

echo "== SSH: keys only"
sed -i 's/^#\?PasswordAuthentication .*/PasswordAuthentication no/' /etc/ssh/sshd_config
sed -i 's/^#\?PermitRootLogin .*/PermitRootLogin prohibit-password/' /etc/ssh/sshd_config
systemctl reload ssh || systemctl reload sshd || true

echo "== service user and folders"
id -u llama >/dev/null 2>&1 || useradd --system --home /opt/llama --shell /usr/sbin/nologin llama
install -d -o llama -g llama -m 0750 /opt/llama /opt/llama/models
install -d -o root -g llama -m 0750 /etc/hudhud-ai

echo "== llama.cpp $LLAMA_CPP_TAG (CPU build)"
if [[ ! -d /opt/llama/src/.git ]]; then
  git clone --quiet https://github.com/ggml-org/llama.cpp /opt/llama/src
fi
git -C /opt/llama/src fetch --quiet --tags
git -C /opt/llama/src checkout --quiet "$LLAMA_CPP_TAG"
cmake -S /opt/llama/src -B /opt/llama/build -DCMAKE_BUILD_TYPE=Release -DGGML_NATIVE=ON -DLLAMA_CURL=OFF >/dev/null
cmake --build /opt/llama/build --target llama-server -j "$(nproc)" >/dev/null
install -m 0755 /opt/llama/build/bin/llama-server /usr/local/bin/llama-server

echo "== model (checked against MODEL_SHA256)"
MODEL_FILE="/opt/llama/models/$(basename "${MODEL_URL%%\?*}")"
if [[ ! -f "$MODEL_FILE" ]] || ! echo "$MODEL_SHA256  $MODEL_FILE" | sha256sum -c --status; then
  curl -fL --retry 3 -o "$MODEL_FILE.part" "$MODEL_URL"
  echo "$MODEL_SHA256  $MODEL_FILE.part" | sha256sum -c --status || { rm -f "$MODEL_FILE.part"; echo "checksum mismatch" >&2; exit 1; }
  mv "$MODEL_FILE.part" "$MODEL_FILE"
fi
chown llama:llama "$MODEL_FILE"

echo "== API key (generated once; put the same value into Render as HudhudAi__Model__ApiKey)"
if [[ ! -s /etc/hudhud-ai/api-key ]]; then
  umask 077
  openssl rand -base64 48 | tr -d '\n' > /etc/hudhud-ai/api-key
  chgrp llama /etc/hudhud-ai/api-key
  chmod 0640 /etc/hudhud-ai/api-key
fi

echo "== llama-server service (listens on 127.0.0.1 only)"
cat > /etc/hudhud-ai/llama.env <<ENV
MODEL_FILE=$MODEL_FILE
PARALLEL=$PARALLEL
CTX_SIZE=$((PARALLEL * CTX_PER_SLOT))
THREADS=$THREADS
ENV
install -m 0644 "$(dirname "$0")/llama-server.service" /etc/systemd/system/llama-server.service
systemctl daemon-reload
systemctl enable --now llama-server
systemctl restart llama-server

echo "== Caddy (TLS, only /health and /v1/chat/completions are forwarded)"
if ! command -v caddy >/dev/null; then
  curl -1sLf 'https://dl.cloudsmith.io/public/caddy/stable/gpg.key' | gpg --dearmor -o /usr/share/keyrings/caddy-stable-archive-keyring.gpg
  curl -1sLf 'https://dl.cloudsmith.io/public/caddy/stable/debian.deb.txt' > /etc/apt/sources.list.d/caddy-stable.list
  apt-get update -q && apt-get install -y -q caddy
fi
sed "s/{AI_DOMAIN}/$AI_DOMAIN/" "$(dirname "$0")/Caddyfile.template" > /etc/caddy/Caddyfile
systemctl reload caddy || systemctl restart caddy

echo "== waiting for the model to load"
for _ in $(seq 1 120); do
  if curl -fsS http://127.0.0.1:8080/health >/dev/null 2>&1; then
    echo "ready: https://$AI_DOMAIN  (key: sudo cat /etc/hudhud-ai/api-key)"
    exit 0
  fi
  sleep 5
done
echo "llama-server did not become healthy; see: journalctl -u llama-server" >&2
exit 1
