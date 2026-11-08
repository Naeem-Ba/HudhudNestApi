# Payment Architecture

Status: **Development Complete, Sandbox Verified locally, Business Approval Pending.** Not Production Ready. See `PAYMENT_FINAL_REPORT.md`.

## 1. Goals and non-goals

HudhudNest earns from plan subscriptions (monthly / yearly), featured listings and listing extensions. This subsystem lets a customer pay for those through a **provider-hosted checkout**, and keeps the platform's own records (orders, invoices, refunds, entitlements) correct even when networks fail, webhooks arrive twice, or arrive out of order.

Non-goals (deliberately not built): taking card numbers (no PAN/CVV ever touches our servers), a manual "mark as paid", store billing (StoreKit / Play Billing), service-marketplace payments, tax filing, proration.

## 2. Layers (Clean Architecture, unchanged)

| Layer | Project | Payment content |
|---|---|---|
| Domain | `HudhudNestApi.Domain/Payments` | Entities with their own state machines: `PaymentOrder`, `PaymentTransaction`, `PaymentRefund`, `PaymentWebhookEvent`, `PaymentOutboxMessage`, `PaymentEntitlement`, `PaymentSubscription`, `PaymentInvoice`, `PaymentAuditLog`, `PaymentProviderSetting` |
| Application | `HudhudNestApi.Application/Payments` | `IPaymentProvider` abstraction, services (pricing, orders, settlement, fulfilment, invoices, subscriptions, refunds, webhooks, lifecycle, admin), DTOs. No EF, no HTTP. |
| Infrastructure | `HudhudNestApi.Infrastructure/Payments` | EF store and admin queries, provider registry, sandbox provider, documented empty adapters, the hosted background processor |
| API | `HudhudNestApi/Controllers` | `PaymentsController`, `PaymentWebhooksController`, `AdminPaymentsController` |

Reused, not duplicated: `UserAccount` plan fields (the benefit source of truth), the existing listing-fee Request/Confirm handlers (featured, extension delivery), the notification system (9 new types, never switchable), the admin area and policies, and `Currencies`/exchange rates.

## 3. The one rule that shapes everything

**The server decides; the client and the redirect never do.**

- The app asks for a *quote*; the server computes price, tax and total from its own catalog. The app never sends an amount.
- `?result=return` on the return URL means only "the browser came back". The order page shows the state the server holds and polls until a provider-verified event settles it.
- An order becomes `Succeeded` only through `PaymentSettlementService.ApplyChargeOutcomeAsync`, called from (a) the signed webhook processor, (b) a status query to the provider (reconciliation, admin re-check) or (c) a renewal result. No controller action can mark an order paid (guarded by an architecture test).

## 4. Order lifecycle

```
Created -> Pending -> Processing -> Succeeded -> RefundPending / PartiallyRefunded / Refunded / Disputed
   \          \           \
    +----------+-----------+--> Failed | Cancelled | Expired   (a late provider success still moves these to Succeeded: money wins)
```

Illegal moves throw in `PaymentOrder.TransitionTo`; it is the only place that decides which moves are legal.

## 5. Flow: one-time or first subscription payment

1. `POST /api/payments/quote` -> server price snapshot preview.
2. `POST /api/payments/orders` with an idempotency key (and, for auto-renew, the consent). The service freezes the **price snapshot** (unit, discount, tax rate, tax, total, currency, USD equivalent, exchange rate, price source) on the order, stores the consent, calls `provider.CreateCheckoutSessionAsync`, returns the `checkoutUrl`. If the provider is down the order is marked Failed and the API answers 503 `PAYMENT_PROVIDER_UNAVAILABLE`: **nothing is ever shown as paid or failed-but-charged**.
3. Customer pays on the provider's page.
4. Provider -> `POST /api/payments/webhooks/{provider}` (anonymous route, raw body read once, 64 KB cap, rate limited). The processor verifies the signature, stores the event in the inbox (unique on provider + event id), then settles.
5. `ApplyChargeOutcomeAsync` runs under a per-order PostgreSQL advisory lock inside one transaction: checks that the provider's amount and currency equal the frozen order total, moves the order, updates the transaction, creates the invoice (gapless number), writes the audit row, and writes the **outbox** row `grant:{orderId}`.
6. After commit the fulfilment service delivers the entitlement; if that fails the outbox retries it. If it can never be delivered (e.g. listing sold meanwhile) the entitlement is `Failed`, a refund request is raised and the customer is told.

## 6. Why these mechanisms

| Mechanism | Failure it removes |
|---|---|
| Idempotency key per user | Double tap / retry creating two orders |
| Webhook inbox unique (provider, event id) + payload hash | Duplicate delivery; same id with different body is rejected as tampering |
| Advisory lock per order | Two webhooks / a webhook and a reconciliation settling the same order twice |
| Transactional outbox | Money taken but benefit lost on a crash between commit and delivery |
| Amount/currency check against the frozen snapshot | A provider or attacker confirming a different amount |
| Append-only audit table (DB trigger) | Silent edits to the money history |
| Gapless invoice counter (upsert row) | Missing invoice numbers (German requirement; accountant must confirm) |

## 7. Background processing

`PaymentProcessingHostedService` ticks every minute, guarded by `BackgroundJobLock` so only one API instance works at a time: outbox + failed-webhook retry every tick; every 5 ticks entitlement repair and reconciliation of stale open orders; every 15 ticks renewals and subscription finalisation. Provider calls happen only when `Payments:Enabled` is true.

## 8. Store policy (Capacitor)

The installed iOS/Android app **must not** sell digital goods through an external checkout. Apple guideline 3.1.1 requires in-app purchase for subscriptions and unlocking features; Google Play requires Play Billing for in-app features and subscriptions (exceptions are physical goods/services, which these are not). Therefore:

- the checkout page and the pricing CTA are hidden/disabled when `Capacitor.isNativePlatform()`, with an explanation to use the website;
- the data model already has `PaymentChannel` so a store-purchased entitlement can be recorded later, but **no StoreKit / Play Billing code exists**;
- what is allowed today: a user who paid on the web sees the benefit and invoices in the app (Apple 3.1.3(b) multiplatform services; check the current text before submission).

This is a launch blocker for in-app sales, not for web sales. Needs a decision: web-only purchase, or build store billing.

## 9. Known limits (stated, not hidden)

No proration on upgrade (an upgrade is a new order); downgrade is scheduled for period end; one 14-day customer refund window regardless of consumption (business decision pending); Finance/Read-only roles are not separate roles yet (both policies resolve to Admin); the sandbox ledger is in memory and lost on restart; service-marketplace payments are not covered.
