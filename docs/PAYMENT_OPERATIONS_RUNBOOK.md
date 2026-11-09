# Payment Operations Runbook

## Signals to watch

| Signal | Where | Threshold | Action |
|---|---|---|---|
| Failed / dead-letter webhooks | Admin dashboard tile, Webhooks tab | any older than 15 min | read last error, fix, Reprocess |
| Stale pending orders | Dashboard | any older than the order TTL + 15 min | Reconcile; Re-check the order with the provider |
| Paid, not delivered | Dashboard | any | check entitlement failure reason; the system raised a refund; confirm it, tell the customer |
| Past-due subscriptions | Dashboard | trend up | provider incident or expired cards; customers are notified automatically |
| 503 `PAYMENT_PROVIDER_UNAVAILABLE` rate | API logs / metrics | sustained | provider status page; consider disabling the provider so customers see "unavailable" instead of failures |
| Amount mismatch audit rows (`OrderAmountMismatch`) | Admin audit | **any** | treat as security incident: provider misconfiguration or tampering; nothing was granted |
| Background processor not running | stale pending orders or Failed webhooks that never retry | | check the API instance logs; the job lock allows one runner |

## Playbooks

**Customer says "I paid, nothing happened".** Find the order by number. Pending -> Re-check with provider. Provider says paid -> the settlement runs and delivers. Provider does not know it -> not paid; ask for the provider's receipt. Never promise a benefit that the system has not granted.

**Webhook endpoint down for hours.** Providers retry. After recovery run Reconcile; check the Webhooks tab for Failed rows; Reprocess.

**Duplicate charge reported.** Check transactions of both orders. Two paid orders for the same purchase -> refund one through the provider (Refund via provider). Idempotency prevents duplicates from our side, so also check whether the customer used two provider sessions.

**Provider outage.** Disable the provider in admin; the app shows "unavailable"; existing orders are unaffected. Re-enable after the provider confirms recovery and a sandbox/live smoke order passes.

**Refund fails at the provider.** Refund shows Failed with the reason; fix the cause (insufficient balance, expired payment) and Retry; if impossible, pay out of band and record a note (the order stays as is; never edit amounts).

**Suspected leaked secret.** Rotate in the provider dashboard and in Render env; check audit for unfamiliar admin actions; Re-check recent orders.

**Wrong tax / invoice error.** Invoices are immutable snapshots. Correct with a credit note through the refund path and a new correct order. Do not edit rows.

## Maintenance

- Quarterly: restore-drill the database backup and confirm payment tables are in it; review admin accounts; review provider fees vs reports.
- On any terms change: bump `Payments__TermsVersion` (customers who consented to older terms keep their consent record; new consents use the new version).
- Retention: invoices and orders are kept; schedule the webhook-body retention once decided.

## Contacts to fill in before launch

Business owner for refund decisions: ____ . Accountant: ____ . Provider support / account manager: ____ . Legal counsel: ____ .
