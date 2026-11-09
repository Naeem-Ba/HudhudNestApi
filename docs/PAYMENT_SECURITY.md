# Payment Security

## Threat model and controls

| Threat | Control | Evidence |
|---|---|---|
| Client sets its own price | Server quote and price snapshot; request DTOs have no amount | `PaymentSecurityTests`, `payments-api.service.spec.ts` |
| Fake "payment succeeded" (forged webhook, replayed webhook, redirect URL) | Signature verified by the provider adapter (HMAC-SHA256 `t=...,v1=...` for the sandbox; each real adapter uses the provider's documented scheme), 5-minute timestamp tolerance, inbox unique on (provider, event id), payload-hash check (same id + different body is rejected), amount and currency compared with the frozen order, redirect never trusted | `PaymentFlowTests`, `PaymentSecurityTests`, `PaymentProviderTests` |
| Admin fakes a payment | No mark-paid route or service method; admin can only re-ask the provider | architecture test `NoManualMarkPaid` |
| IDOR (read or act on another user's order, invoice, refund, subscription) | Every query filters by the caller's user id; foreign ids answer 404 | `PaymentSecurityTests` (14 tests) |
| Duplicate charge (double tap, retry, two tabs) | Idempotency key unique per user; one live subscription per user (partial unique index); advisory lock per order | 5-parallel settlement test: one invoice, one outbox row, one entitlement, one subscription |
| Race between webhook and reconciliation | Same per-order advisory lock inside the settlement transaction | `PaymentLifecycleTests` |
| Lost benefit after a crash | Transactional outbox, retried by the hosted processor; failed delivery raises a refund | `PaymentLifecycleTests` |
| Secrets leak | No secrets in code or git; provider credentials only from environment variables (`Payments__Providers__{code}__*`); never logged | review + `ProductionStartupValidator` |
| Sandbox used in Production | `PaymentProviderRegistry` refuses `Sandbox` providers when the environment is Production; the boot validator throws if `AllowTestProvider=true` in Production; simulate route answers 404 | `PaymentProviderTests`, `ProductionStartupValidator` |
| Enabling a real provider by mistake | Needs: adapter implemented, allowed here, a business-approval note, an Admin action that is audited | `PaymentRefundAndAdminTests` |
| Tampering with the money history | `PaymentAuditLogs` append-only by DB trigger | migration |
| Abuse of write endpoints | `payments-write` limit 20/10 min; webhook limit 300/min; 64 KB body cap on the webhook | `PublicEndpointPolicyTests` allow-list |
| Card data exposure | Hosted checkout only; no PAN/CVV fields exist in the API, DB or UI | schema review |
| Renewal above what the customer agreed | Consent stores amount + currency; renewal is refused (needs approval notice) if the price rose | `PaymentLifecycleTests` |
| XSS / open redirect on checkout hand-off | The app follows only `https://` checkout URLs (or its own origin); others are ignored | `payment-checkout.page.spec.ts` |

## Logging and privacy

Logs carry order id, provider code, status and correlation id; they never carry card data, provider secrets, webhook bodies or full customer details. The webhook body is stored (needed for reprocessing) in the inbox table: it can contain the provider's customer reference, so the table is admin-read-only and subject to the retention decision below.

## Open security items

1. Finance and Read-only roles do not exist yet (both policies = Admin). Until then every payment admin can also refund.
2. Retention of `PaymentWebhookEvents` bodies is not scheduled; decide with the privacy officer (suggest 13 months).
3. Real adapters must be reviewed against the provider's current signature documentation before enabling; the sandbox scheme is not a template for their security.
4. Penetration test of the live endpoints with a real provider in sandbox mode is still to be done.
