# Payment Webhooks

## Receive path

1. `POST /api/payments/webhooks/{provider}`: provider code must exist and be allowed in this environment (the sandbox provider is unknown in Production, so the route answers 404 there).
2. Raw body read once, max 64 KB.
3. The adapter's `VerifyWebhookAsync` checks the signature **over the raw body** and the timestamp tolerance, then parses into a neutral `ParsedPaymentEvent` (event id, kind, provider reference, amount, currency, failure code...). Invalid -> 400, nothing stored as trusted.
4. Inbox: unique (provider, event id). A repeat delivery returns 200 and does nothing. The same id with a different payload hash is rejected (replay with tampering).
5. Resolve the order (by provider reference), then `ApplyChargeOutcomeAsync` under the per-order advisory lock, in one transaction with the outbox row.
6. Status of the inbox row: `Received -> Processed | Failed | Ignored | DeadLetter`.

## Event handling

| Event kind | Effect |
|---|---|
| PaymentSucceeded | Amount and currency must equal the frozen order, else `AmountMismatch`: nothing is granted, the event is dead-lettered, an audit row and an error log are written |
| PaymentFailed | Order -> Failed unless already paid (a failure after success is ignored) |
| PaymentPending / Processing | Order -> Pending / Processing |
| PaymentCancelled | Order -> Cancelled if still open |
| RefundSucceeded / RefundFailed | Refund and order refund totals updated; credit note issued |
| Disputed | Order -> Disputed, admin attention |
| Unknown | Stored as `Ignored` |

Out-of-order delivery is handled by the order state machine: a late success still wins over Failed/Cancelled/Expired (the money was taken), a late failure never undoes a success.

## Retry and recovery

- A processing error leaves the row `Failed` with `NextAttemptAt` (back-off); the hosted processor retries every minute until attempts are exhausted, then `DeadLetter`.
- Admin can `reprocess` a Failed/DeadLetter row. Reprocessing a Processed row answers 409 `WEBHOOK_ALREADY_PROCESSED`.
- If a webhook never arrives, `reconcile` (automatic every 5 ticks, or by an admin) asks the provider for the status of open orders older than a few minutes and applies the answer through the same settlement code.

## Monitoring

Admin dashboard shows failed webhooks, stale pending orders and paid-but-undelivered orders. Counters/alerts are described in `PAYMENT_OPERATIONS_RUNBOOK.md`.

## Sandbox signature

Header `X-Test-Signature: t=<unix seconds>,v1=<hex HMAC-SHA256 of "t.body">` with the secret from `Payments:Providers:test:WebhookSecret` (a random per-process secret if unset, so nothing outside the process can forge it). Real providers use their own documented scheme in their own adapter.
