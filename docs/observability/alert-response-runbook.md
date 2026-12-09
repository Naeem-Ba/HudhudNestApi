# Alert response runbook

## HudhudNestApiHigh5xxRate

Severity page. Check the 5xx panel, deployment version, error traces, database
and Redis health. Roll back or disable the failing dependency path if safe.
Escalate when sustained for ten minutes; recovery requires the ratio below 5%
for two evaluation periods and readiness healthy.

## HudhudNestApiHighP95Latency

Severity ticket. Check p95/p99 by route and dependency span metrics. Mitigate
pool saturation, slow queries, Redis/network failures, or regressions. Escalate
if the latency budget continues burning; confirm recovery below one second.

## HudhudNestApiAuthenticationFailures

Severity ticket. Separate bounded invalid-client failures from internal errors
and rate limiting. Never inspect credentials or OTP content. Escalate internal
errors immediately; recovery requires the bounded failure rate to normalize.

## HudhudNestApiDependencyFailures

Check child spans by `db.system.name` or client dependency, health checks, pool
metrics, and provider status. Apply circuit breaking/failover where supported.
Confirm child span error rate and readiness recover.

Every page requires timeline, impact, mitigation, evidence, and follow-up owner.

## HudhudNestSocialCredentialRejected

Severity page. A social platform (label `platform`) rejected the credential, so
the account was marked `Expired` and nothing more is sent to it. Open the admin
page (Accounts tab) to see which account, revoke/regenerate the token on the
platform (Telegram: @BotFather `/revoke`), then reconnect the account with the new
token and re-queue its dead letters. Details and the pause/kill-switch controls:
`docs/social-distribution/RUNBOOK-AR.md`. Never paste a token into chat or tickets.

## HudhudNestSocialPublishFailuresElevated

Severity ticket. Three or more publications failed on one platform within an
hour. Read the dead letters (admin page or `GET /api/social-distribution/dead-letters`)
for the bounded `failure_reason_category`: `RateLimited`/`NetworkError` are
transient, `InvalidContent`/`PermissionDenied` need a person (content rule, bot
removed from the channel). Pause the platform by deactivating its channel if the
failures embarrass the brand; see `docs/social-distribution/RUNBOOK-AR.md`.

## Who gets these alerts

Every alert carries `owner` (today `hudhudnest-admin`, the project owner) and a `runbook_url`; a test
(`AlertRuleHygieneTests`) fails the build for a rule without them or for a rules file Prometheus would not load.
Delivery goes through Alertmanager (`observability/alertmanager`, `docs/observability/alert-delivery.md`).

## HudhudNestApiRedisFeatureDegraded / HudhudNestApiRateLimiterFailClosed

See `docs/operations/redis-failure-and-failover-runbook.md`. FeatureDegraded means write rate limits are counted in
process memory (safe, abuse still bounded). FailClosed means sign-in and OTP answer 503 until Redis is back: page.

## HudhudNestOtpProviderFailing

Severity page. More than three codes in 15 minutes could not be delivered (`provider_unavailable` or
`channel_unavailable`). New registrations and password resets by phone are blocked. Check the SMS/WhatsApp
provider status page and credentials (never paste them anywhere), switch channel with `SmsProvider__*` settings if a
second one is configured, then watch `auth_otp_send_total{outcome="sent"}` recover.

## HudhudNestSmsDailyCapReached

Severity page. `SmsProvider:DailySendLimit` codes for new numbers were sent in 24 hours and registrations are refused
(`OTP_DAILY_LIMIT_REACHED`). Decide at once: real growth (raise the limit) or SMS pumping (look at the
`country_rejected` series and the sign-up sources, keep the cap). Every extra code costs money.

## HudhudNestSmsCountryProbing

Severity ticket. More than 20 registrations in 15 minutes were refused for a phone prefix outside
`SmsProvider:AllowedCountryCodes`. Usually a bot probing; check whether a legitimate market needs adding.

## HudhudNestEmailSendFailing

Severity ticket. More than three emails failed in 15 minutes. Read the `Resend rejected the message` log lines (status
and Resend's reason: domain not verified, revoked key, quota). Password reset and verification mail depend on it.

## HudhudNestPasswordBreachScreeningDown

Severity ticket. The breached-password check is failing open (`unavailable` or `circuit_open`), so weak passwords are
being accepted unchecked. Check outbound access to the screening service; no user impact otherwise.

## HudhudNestLeadNoticesFailing

Severity ticket. More than three notices about public buy/rent requests failed in 30 minutes (`audience` says whether
office or admin). The requests themselves are safe: each one is saved first, and a failed office notice is retried every
five minutes up to eight times (the admin lead page shows the attempts and the error class per office). Check the
notification service and push provider; after the fix nothing needs to be re-sent by hand.

## HudhudNestLeadsWithoutOffice

Severity ticket. More than five requests in six hours found no eligible office (no active, listed, accepting, unblocked
office for the place). Each one is saved and shows in the admin lead list with the status `NoEligibleOffice`; the admins
got one notice per request. Open the admin lead page, add or unblock an office for that place (an office can declare
coverage areas), then redistribute from the same page. A cluster for one governorate means a coverage gap, not a fault.

## HudhudNestLeadEscalationFailing

Severity ticket. The background job that escalates public requests (`LeadEscalationHostedService`) failed for at least one
request in the last hour (`hudhudnest_public_lead_escalation_total{outcome="failed"}`). Each request is handled on its own, so
the others were not affected and the failed one is retried at the next pass (every few minutes). Read the log line `Lead
escalation failed for one request` (it carries the request id only, never contact data) and its exception. A database timeout
or a notification outage clears by itself; a repeated failure for the same id means that request is in an unexpected state:
open it in the admin lead page and redistribute or contact an office by hand. Switching the job off for a while:
`Leads__EscalationJobEnabled=false` (nothing is lost; requests are caught up when it is switched back on).

## HudhudNestLeadsOverdue

Severity ticket. More than three requests passed their response target (five working days, Sunday to Thursday, Damascus time)
in 24 hours without any office reporting contact. They are marked on the admin lead list (`responseOverdue`) and each one
produced an admin notice. Nothing is closed automatically. Open each request, look at which offices got it and whether they
viewed it, redistribute to other offices or call an office, and write down what the customer was told. A cluster for one
governorate or one office points to a coverage or responsiveness problem, not to a fault in the system.

## HudhudNestClientErrorsElevated

Severity ticket. More than ten unhandled errors were reported by the web or mobile app in 30 minutes
(`hudhudnest_client_errors_total`, labelled by `kind` and `platform`). Read the matching `Client error` log lines: they
carry the app version, the route (ids replaced by `:id`), the error name and message and the first stack frames, with
e-mail addresses, numbers and tokens already removed. A spike on one `appVersion` right after a release means roll the
release back or hotfix; a spike of `chunk` errors usually means users hold an old build after a deploy. Details of what
is and is not collected: `docs/privacy/analytics-inventory.md`.

## HudhudNestAiModelFailing

Severity ticket. More than half of the calls to the self-hosted Hudhud AI model failed in 15 minutes
(`hudhudnest_ai_model_calls_total`, labelled by `outcome`). Users still get answers: every failed call falls back to the
rule-based understanding (`hudhudnest_ai_intents_total{source="RulesAfterModelFailure"}`). By outcome: `Overloaded`
means all slots were busy (raise `HudhudAi__Model__MaxConcurrency` only together with llama-server `--parallel`, or move
to the larger server); `Timeout` means the host is too slow for `HudhudAi__Model__TimeoutSeconds`; `Transient` or
`Permanent` usually means the host is down, its key changed or TLS failed (check `journalctl -u llama-server` and
`journalctl -u caddy` on the host, see `ops/hudhud-ai-inference/README.md`); `InvalidOutput` means the model answered
outside the schema (a model or llama.cpp change). To stop the calls at once, set `HudhudAi__ModelMode=Off` on Render.

## HudhudNestApiTelemetryMissing

Severity ticket. No request metrics reached Prometheus for 30 minutes. Either the API is down/asleep, or export is
broken: check `Observability__Otlp__Endpoint`/`Headers` on Render, the collector's health and
`docs/observability/telemetry-export-failure-runbook.md`.

## HudhudNestApiLatencySloFastBurn / HudhudNestApiAuthSloFastBurn

Severity ticket. More than 72 % of requests slower than 500 ms (budget 5 % x 14.4), or more than 14.4 % of valid
sign-in attempts failing (budget 1 % x 14.4), for ten minutes with real traffic. Follow `slo-response-runbook.md`.
