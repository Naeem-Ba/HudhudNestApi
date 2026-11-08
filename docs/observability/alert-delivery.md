# How an alert reaches a person (QA Phase 21, P21-D01)

Prometheus only evaluates the rules in `observability/prometheus/rules`. Telling someone is Alertmanager's job, and until
this change no Alertmanager existed, so the 16 alerts were visible only to somebody looking at the Prometheus page.

## What exists now

- `observability/alertmanager/render-config.sh` writes the Alertmanager configuration from environment variables: one
  receiver (`owner-email`), grouping by alert name, a four-hour repeat, `send_resolved: true`, and a null route for the
  deliberate smoke-test alert (`severity="test"`).
- `observability/render/alertmanager` is the Docker service for Render (Web Service, Free plan, build context = repo root).
- `observability/render/prometheus/docker-entrypoint.sh` adds the `alerting:` block when `ALERTMANAGER_HOST` is set and
  prints a warning when it is not.
- CI (`observability-validation.yml`) renders the configuration and runs `amtool check-config` on it, and `promtool` checks
  the rules. `AlertRuleHygieneTests` requires an `owner` label and a `runbook_url` on every alert and a rules file in the
  directory Prometheus loads.

## Owner steps (nothing here can be done from the repository)

1. In Render create a Web Service from `observability/render/alertmanager/Dockerfile` (root directory = repo, Free plan).
2. Set its environment: `ALERT_EMAIL_TO` (your address), `ALERT_EMAIL_FROM` (a Resend-verified sender), and the relay:
   `ALERT_SMTP_HOST=smtp.resend.com:587`, `ALERT_SMTP_USER=resend`, `ALERT_SMTP_PASSWORD=<a Resend API key>`. Use a
   separate key from the API's one so it can be revoked on its own.
3. On the Prometheus service set `ALERTMANAGER_HOST=<the alertmanager service host, without https://>` and redeploy.
4. Prove it: run `scripts/verify-observability.sh` (it fires the controlled alert, which is routed to nobody on purpose) and
   then stop the API's telemetry for 35 minutes or lower a threshold temporarily; an e-mail with `HudhudNestApiTelemetryMissing`
   or the lowered rule must arrive. Until you have received one, treat alert delivery as unproven.

## Limits stated plainly

- Render's Free plan sleeps a service after 15 minutes without traffic. A sleeping Prometheus evaluates nothing, so the
  stack is only as reliable as its keepalive. For the Production API the outside-in checks that do not depend on this stack
  are cron-job.org (every 13 minutes) and the Healthchecks dead-man for backups; keep them.
- The Prometheus on Render holds data in ephemeral storage: a restart forgets history and alert state.
- Alerts about Redis replica lag, role changes, timeouts and reconnects are not defined: nothing exports those numbers
  (they need a `redis_exporter`), and a rule on a series that never exists cannot fire.
