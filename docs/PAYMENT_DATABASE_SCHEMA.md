# Payment Database Schema

Migration `AddPaymentSystem` (additive: new tables only, no change to existing tables). Risk-gate entry: HIGH_RISK because it creates ten tables and a trigger; reviewed. Money is `numeric(18,4)`; all timestamps UTC; concurrency via PostgreSQL `xmin` row versions.

| Table | Purpose | Key constraints |
|---|---|---|
| `PaymentOrders` | One purchase with its **frozen price snapshot** (currency, unit, discount, tax rate, tax, total, USD total, exchange rate, price source) and state | unique (UserId, IdempotencyKey); unique OrderNumber; CHECKs: amounts >= 0, `RefundedAmount <= TotalAmount`, 3-letter currency, a paid status must have `PaidAt`; FKs to user, plan, Property (Restrict) |
| `PaymentTransactions` | Provider-side attempts (charge / refund) with provider reference and raw status | unique (ProviderCode, ProviderReference) |
| `PaymentRefunds` | Refund requests and results | unique `IdempotencyKey` (a retried refund call returns the same refund); CHECK amount > 0, 3-letter currency; the service refuses a second open request per order |
| `PaymentWebhookEvents` | Webhook **inbox**: raw verified event, payload hash, attempts, last error, status | unique (ProviderCode, ProviderEventId) |
| `PaymentOutbox` | Transactional outbox for entitlement delivery | unique dedupe key `grant:{orderId}` |
| `PaymentEntitlements` | What was granted for an order (Pending / Granted / Failed / Revoked) | unique OrderId (one per order) |
| `PaymentSubscriptions` | Active subscription: period, cancel-at-period-end, consent (time, terms version, amount, currency, method ref), renewal attempts, grace end, pending downgrade | partial unique `IX_PaymentSubscriptions_OneLivePerUser` (Active/PastDue); CHECK period end > start; CHECK an authorised renewal has its consent fields |
| `PaymentInvoices` | Invoice and credit note snapshots: seller, customer, net/tax/gross, period | unique Number; partial unique one invoice per order and one credit note per refund |
| `PaymentAuditLogs` | **Append-only** audit of every money-relevant action (actor type, action, order, details, correlation id) | DB trigger `trg_payment_audit_logs_append_only` rejects UPDATE/DELETE |
| `PaymentProviderSettings` | Admin-controlled provider enablement, currencies, countries, business approval note/time | unique ProviderCode |
| `PaymentNumberCounters` | Gapless counter for `INV-yyyy-nnnnnn` and `CN-yyyy-nnnnnn` | upsert inside the settlement transaction |

## Design notes

- **No card data anywhere.** Only provider references and an opaque payment-method reference for renewals.
- **Snapshots, not joins:** changing a plan price or exchange rate never alters an old order or invoice.
- **Idempotency lives in the database** (unique indexes), not only in code, so concurrent requests cannot both win.
- Amounts that must not be negative or zero are protected by CHECK constraints; foreign keys are `Restrict` so financial history cannot be cascaded away.
- Retention: orders, invoices and audit rows are kept; German commercial law generally requires keeping invoices for years, so no deletion job exists. Account deletion must anonymise the customer name on invoices only after the retention duty is confirmed by an accountant (open item).
