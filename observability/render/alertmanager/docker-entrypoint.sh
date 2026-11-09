#!/bin/sh
# Render sets $PORT; the configuration is generated from the ALERT_* environment variables at start.
#
# One instance only: gossip clustering is switched off (--cluster.listen-address= with an empty value). By default
# Alertmanager opens a second port, 9094 (TCP and UDP), and waits for peers that do not exist; a Render Web Service
# should expose exactly the one port in $PORT, and a single Free-plan instance has nothing to cluster with.
set -eu
/render-config.sh /tmp/alertmanager.yml
exec /bin/alertmanager \
  --config.file=/tmp/alertmanager.yml \
  --storage.path=/tmp/alertmanager \
  --cluster.listen-address= \
  --web.listen-address="0.0.0.0:${PORT:-9093}"
