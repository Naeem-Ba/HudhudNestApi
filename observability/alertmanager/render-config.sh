#!/bin/sh
# Writes the Alertmanager configuration to $1 from environment variables (Alertmanager has no env expansion).
# Required: ALERT_EMAIL_TO. For e-mail delivery also ALERT_SMTP_HOST (host:port), ALERT_SMTP_USER,
# ALERT_SMTP_PASSWORD, ALERT_EMAIL_FROM. Resend works as the SMTP relay:
#   ALERT_SMTP_HOST=smtp.resend.com:2587  ALERT_SMTP_USER=resend  ALERT_SMTP_PASSWORD=<a Resend API key>
# Use port 2587 (STARTTLS), not 587: Render's Free plan blocks outbound 25/465/587, so a 587 send hangs and the
# notification never leaves (the Resend key shows "No activity" and Alertmanager logs nothing useful).
# Values are placed inside single quotes, so a value must not itself contain a single quote.
# QA Phase 21, P21-D01: before this existed no alert reached anybody.
set -eu
out="${1:?usage: render-config.sh <output file>}"
: "${ALERT_EMAIL_TO:?ALERT_EMAIL_TO is required}"
: "${ALERT_SMTP_HOST:?ALERT_SMTP_HOST is required (host:port)}"
: "${ALERT_SMTP_USER:?ALERT_SMTP_USER is required}"
: "${ALERT_SMTP_PASSWORD:?ALERT_SMTP_PASSWORD is required}"
: "${ALERT_EMAIL_FROM:?ALERT_EMAIL_FROM is required}"

cat > "$out" <<YAML
global:
  smtp_smarthost: '${ALERT_SMTP_HOST}'
  smtp_from: '${ALERT_EMAIL_FROM}'
  smtp_auth_username: '${ALERT_SMTP_USER}'
  smtp_auth_password: '${ALERT_SMTP_PASSWORD}'
  smtp_require_tls: true

route:
  receiver: owner-email
  group_by: ['alertname']
  group_wait: 30s
  group_interval: 5m
  repeat_interval: 4h
  routes:
    # The controlled smoke-test alert fires on purpose; nobody should be mailed for it.
    - matchers: ['severity="test"']
      receiver: nobody

receivers:
  - name: owner-email
    email_configs:
      - to: '${ALERT_EMAIL_TO}'
        send_resolved: true
  - name: nobody
YAML
