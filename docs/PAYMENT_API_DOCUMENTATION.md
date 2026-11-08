# Payment API

Base path `/api`. JSON, camelCase, enums as strings. Customer routes need a signed-in user; admin routes need the Admin role (policies `Payments.Read` / `Payments.Manage`). Error bodies carry a stable `code` the app translates.

## Customer

| Method and route | Purpose | Notes |
|---|---|---|
| `GET /payments/catalog?currency=&country=` | Providers that can be offered now | Public, rate limited. `enabled=false` and an empty list while payments are off |
| `POST /payments/quote` | Server price for what the user is about to buy | Body: `productType` (`PlanSubscription`, `FeaturedListing`, `ListingExtension`), `planTier`, `propertyId`, `interval` (`OneTime`, `Monthly`, `Yearly`), `currencyCode`, `billingCountry`. **Never accepts an amount** |
| `POST /payments/orders` | Create (or, for a repeated key, return) an order and open the provider checkout | Adds `providerCode`, `idempotencyKey` (8-100 chars), optional `renewalConsent {accepted, termsVersion}`. Rate limit 20 / 10 min |
| `GET /payments/orders?page=&pageSize=` | My orders (paged) | Only the caller's |
| `GET /payments/orders/{id}` | One order | 404 for someone else's order (no existence leak) |
| `POST /payments/orders/{id}/cancel` | Cancel an unpaid order | 409 `PAYMENT_ORDER_ALREADY_PAID` / `PAYMENT_ORDER_NOT_CANCELLABLE` |
| `POST /payments/orders/{id}/refund-request` | Ask for a refund `{reason}` | Within `RefundRequestWindowDays`; 409 codes `REFUND_*` |
| `GET /payments/refunds` | My refund requests and results | |
| `GET /payments/invoices`, `GET /payments/invoices/{id}` | My invoices and credit notes | |
| `GET /payments/subscription` | Current subscription | 204 when none |
| `POST /payments/subscription/cancel` | Stop renewal, keep access to period end | |
| `POST /payments/subscription/resume` | Undo a cancellation before the period ends | |
| `POST /payments/subscription/change` `{planTier}` | Schedule a downgrade for period end | An upgrade is a new order |
| `POST /payments/sandbox/orders/{id}/simulate` `{outcome}` | Sandbox only: `succeeded`, `failed`, `cancelled` | 404 in Production |

`PaymentOrderDto` fields the UI relies on: `status`, `entitlementStatus` (`Pending`/`Granted`/`Failed`/`Revoked`), `checkoutUrl`, `canCancel`, `canRequestRefund`, `invoiceId`, `isSandbox`, plus the frozen price fields.

### Error codes (HTTP status in brackets)

`PAYMENTS_DISABLED` [503], `PAYMENT_PROVIDER_UNAVAILABLE` [503], `PAYMENT_PROVIDER_UNAVAILABLE_FOR_REQUEST` [422], `PAYMENT_CURRENCY_UNSUPPORTED`/`_INVALID` [422], `PAYMENT_IDEMPOTENCY_KEY_INVALID` [422], `PAYMENT_IDEMPOTENCY_KEY_REUSED` [409], `PAYMENT_TOO_MANY_OPEN_ORDERS` [409], `PAYMENT_TERMS_VERSION_MISMATCH` / `PAYMENT_RENEWAL_*` [422], `PAYMENT_ORDER_ALREADY_PAID` / `PAYMENT_ORDER_NOT_CANCELLABLE` [409], `REFUND_WINDOW_CLOSED` / `REFUND_ALREADY_OPEN` / `REFUND_ORDER_NOT_REFUNDABLE` / `REFUND_AMOUNT_INVALID` / `REFUND_REASON_REQUIRED` [409/422], `WEBHOOK_ALREADY_PROCESSED` [409]. A 503 always means *nothing was decided or charged*.

## Provider webhook

`POST /payments/webhooks/{provider}`: anonymous by necessity, authenticated by the provider's **signature**. Raw body is read once (64 KB cap, 413 above), verified by the provider adapter, then stored and processed. Answers 200 for accepted and for duplicates, 404 for an unknown or disallowed provider, 400 for an invalid signature/body. Rate limited (300/min per client). Details: `PAYMENT_WEBHOOKS.md`.

## Admin (`/admin/payments`)

Read (`Payments.Read`): `GET dashboard`, `orders` (filters: status, product, provider, currency, user, search, dates), `orders/{id}` (order, transactions, refunds, audit, webhooks), `subscriptions`, `refunds`, `webhooks`, `audit`, `reports?groupBy=day|month|provider|product|currency`, `providers`.

Manage (`Payments.Manage`): `PUT providers/{code}` (enable needs a business-approval note for real providers), `POST orders/{id}/notes`, `POST orders/{id}/resync` (asks the provider, applies the answer), `POST reconcile`, `POST webhooks/{id}/reprocess`, `POST orders/{id}/refunds`, `POST refunds/{id}/approve|reject|retry`.

**There is no route that marks an order paid.** An architecture test fails the build if one is added.
