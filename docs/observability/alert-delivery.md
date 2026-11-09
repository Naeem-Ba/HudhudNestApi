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
   `ALERT_SMTP_HOST=smtp.resend.com:2587`, `ALERT_SMTP_USER=resend`, `ALERT_SMTP_PASSWORD=<a Resend API key>`. Use a
   separate key from the API's one so it can be revoked on its own. **Use port 2587, not 587**: Render's Free plan
   blocks outbound SMTP on ports 25, 465 and 587 (changelog "free web services will no longer allow outbound traffic to
   SMTP ports"), so a 587 send never leaves the instance and fails silently.
3. On the Prometheus service set `ALERTMANAGER_HOST=<the alertmanager service host, without https://>` and redeploy.
   Check `GET <prometheus>/api/v1/alertmanagers`: the Alertmanager URL must be listed under `activeAlertmanagers`.
4. Prove it: post a real alert straight to Alertmanager (do **not** use `severity="test"`, that route goes to nobody):
   `curl -X POST https://<alertmanager-host>/api/v2/alerts -H 'Content-Type: application/json' -d '[{"labels":{"alertname":"DeliveryProof","severity":"warning","owner":"platform"},"annotations":{"summary":"delivery proof"},"startsAt":"<now UTC>","endsAt":"<now + 10 min UTC>"}]'`.
   Within about 30 seconds (`group_wait`) an e-mail `[FIRING:1] DeliveryProof` must arrive; the Resend log (Emails) shows
   it as Delivered, and the alert's expiry sends `[RESOLVED]`. Then confirm with a rule-driven alert (for example
   `HudhudNestApiTelemetryMissing` after the API's telemetry stops for 35 minutes). Until you have received one,
   treat alert delivery as unproven.

## Deployed state and evidence (2026-11-08)

Both environments run the same four services on Render (Docker Web Services, Free plan, Virginia). Services:
`hudhudnest-<env>-alertmanager`, `-prometheus`, `-otel-collector`, `-tempo` with `<env>` = `staging` or `production`.
Wiring: API -> `Observability__Otlp__Endpoint` (collector, with `Observability__Otlp__Protocol=http/protobuf`) -> collector
`PROMETHEUS_REMOTE_WRITE_URL` / `TEMPO_PUBLIC_URL` -> Prometheus `ALERTMANAGER_HOST` -> Alertmanager -> Resend SMTP.

- **Staging**: Alertmanager live; Prometheus lists it as active; `[FIRING:1] DeliveryProof` and a rule-driven
  `[FIRING:1] HudhudNestApiTelemetryMissing` were Delivered to the owner, with `[RESOLVED]` mails after.
- **Production**: Alertmanager, Prometheus and collector live; the Production API now exports to its own collector
  (before this change `Observability__Otlp__Endpoint` held a 32-character hex value, not a URL, so nothing was exported).
  Prometheus holds the API's series labelled `deployment_environment_name="Production"` and loads all 18 alert rules.
  `[FIRING:1] ProductionDeliveryProof (production platform warning)` was Delivered to the owner.
- **Tempo is not running in either environment**: `grafana/tempo:3.1.1` rejects `observability/render/tempo/tempo.yml`
  (`field ingester not found`, `field compactor not found`: both blocks were removed in Tempo 3). Alerts do not depend
  on traces, but trace export fails until `tempo.yml` is ported to the Tempo 3 schema or the image is pinned back to a
  2.x release.
- Deploying a changed environment variable to the Production API once failed with Supabase `EMAXCONNSESSION` (the old and
  new instance together exceeded the session pooler's client limit); the previous instance kept serving and a retry
  succeeded. Expect this on Free-plan overlapping deploys.

## When a monitoring deploy fails on Render (2026-11-09)

Symptom: Render mails "error during the deploy process" for `hudhudnest-<env>-alertmanager` with `Port scan timeout reached,
no open ports detected`, although the log shows Alertmanager "Listening on [::]:10000" a few seconds before it is stopped.

- A failed deploy leaves the previous instance live, so alerts keep flowing; check Render > the service > Events to confirm
  the old deploy is still "Live" before doing anything.
- The mail named an API commit that touches nothing under `observability/`. These services redeploy on every commit to
  `master`. In Render, each of the eight services (alertmanager, prometheus, otel-collector, tempo, in Staging and Production)
  can be limited under Settings > Build & Deploy > **Build Filters** with *Included paths* `observability/**`, so API commits stop
  rebuilding the monitoring stack at the same moment (eight Free-plan builds at once is also what makes a slow start likely).
- Alertmanager now runs without gossip clustering (`--cluster.listen-address=`), so it exposes only the port in `$PORT`
  instead of also opening 9094. Checked locally: with the default two TCP ports (10000 and 9094) plus UDP 9094 are open, with the
  flag only 10000, `/-/ready` answers 200 and a posted alert is accepted.
- To retry: Render > the service > Manual Deploy > Deploy latest commit (then "Clear build cache & deploy" if it repeats).

## Limits stated plainly

- Render's Free plan sleeps a service after 15 minutes without traffic. A sleeping Prometheus evaluates nothing, so the
  stack is only as reliable as its keepalive. For the Production API the outside-in checks that do not depend on this stack
  are cron-job.org (every 13 minutes) and the Healthchecks dead-man for backups; keep them.
- The Prometheus on Render holds data in ephemeral storage: a restart forgets history and alert state.
- Alerts about Redis replica lag, role changes, timeouts and reconnects are not defined: nothing exports those numbers
  (they need a `redis_exporter`), and a rule on a series that never exists cannot fire.
