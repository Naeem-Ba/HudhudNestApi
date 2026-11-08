#!/bin/sh
# Render sets $PORT at runtime and expects the service to bind there; Prometheus itself has
# no config-file env-var expansion, so the listen address is passed as a CLI flag here instead.
#
# ALERTMANAGER_HOST (host only, e.g. hudhudnest-alertmanager.onrender.com) adds the alerting block, so rules that
# fire are delivered by the Alertmanager service. Without it Prometheus still evaluates the rules and tells
# nobody (QA Phase 21, P21-D01), so the start-up line below says so.
set -eu
cp /etc/prometheus/prometheus.yml /tmp/prometheus.yml
if [ -n "${ALERTMANAGER_HOST:-}" ]; then
  cat >> /tmp/prometheus.yml <<YAML

alerting:
  alertmanagers:
    - scheme: https
      static_configs:
        - targets: ['${ALERTMANAGER_HOST}']
YAML
else
  echo "WARNING: ALERTMANAGER_HOST is not set - alerts are evaluated but never delivered." >&2
fi
exec /bin/prometheus \
  --config.file=/tmp/prometheus.yml \
  --storage.tsdb.path=/prometheus \
  --web.enable-lifecycle \
  --web.enable-remote-write-receiver \
  --web.listen-address="0.0.0.0:${PORT:-9090}"
