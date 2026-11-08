#!/bin/sh
# Render sets $PORT; the configuration is generated from the ALERT_* environment variables at start.
set -eu
/render-config.sh /tmp/alertmanager.yml
exec /bin/alertmanager \
  --config.file=/tmp/alertmanager.yml \
  --storage.path=/tmp/alertmanager \
  --web.listen-address="0.0.0.0:${PORT:-9093}"
