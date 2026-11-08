# Payment: Audit of the Existing System and Gaps (written before the implementation)

## What existed

- **Plans:** a user's plan lives on `UserAccount` (tier, status, expiry). A paid plan was a *request*: `POST` records a pending plan request; an administrator confirms in `/admin/payment-requests` after the customer paid by bank transfer, then the plan is activated for N days (`PlanActivationSource`).
- **Listing fees:** featured placement and listing extension were *Transactions* in the listing-fee ledger (`ListingFeesApiService`, `RequestListingExtensionCommandHandler`, `ConfirmListingExtensionPaymentCommandHandler`); an administrator confirmed them. The app's `/checkout/:kind/:propertyId` page says explicitly that there is no gateway.
- **Notifications, admin area, audit log, currencies and rates** existed and were reused.

## Gaps against the requirements

| Requirement | State before | Now |
|---|---|---|
| Online payment through a provider | None | `IPaymentProvider` + hosted checkout; sandbox adapter; four documented empty adapters |
| Server-side price snapshot per order | Price on the plan/fee only | Frozen on every order |
| Webhooks: signature, replay protection, idempotency | None | Inbox, signature, tolerance, payload hash, unique event id |
| Reconciliation | None | Hosted job + admin action, via the same settlement code |
| Subscriptions with consent, grace, retries | Manual renewals by an admin | Engine with consent record, 7-day grace, retries 0/1/3/5 |
| Invoices / credit notes, gapless numbers | None | Immutable snapshots, counter table |
| Refunds with workflow | None | Customer request -> admin decision -> provider -> credit note |
| Entitlement delivery that survives crashes | Admin action only | Transactional outbox + repair job |
| Audit of money events | General audit log | Append-only payment audit table (DB trigger) |
| Admin: dashboard, transactions, providers, webhooks, reports | Only the request queue | New back office; no mark-paid |
| Roles Admin / Finance Admin / Read-only | Admin only | **Gap kept:** policies exist, roles not split |
| Multilingual notices | Plan/fee notices | 9 payment notification types |
| UI: pricing, checkout, result states, history, invoice, subscription, refund status | Pricing + manual checkout | All built; admin pages built |
| Store policy | Not analysed | Analysed; app purchases blocked until store billing exists |

## Risks identified up front and how they were handled

1. *Syria-registered receiver vs provider eligibility and sanctions:* not solvable in code; documented and made a blocker, adapters left empty, no real provider can be enabled without a recorded approval.
2. *Two payment paths at once (manual and gateway):* gateway is off by default and the old flow is untouched; the pricing page switches only when the server says payments are enabled.
3. *Money state vs benefit state diverging:* outbox + repair + explicit `Failed` entitlement with automatic refund.
4. *Currency:* `Currencies.Code` is `CHAR(5)` (space padded); the pricing service trims. SYP amounts follow the platform's existing scale conventions; **an accountant must confirm the SYP price list before use** because the exchange rate source is the platform's pinned rates.
5. *Existing tests and gates:* migration risk gate, architecture allow-lists, job-lock tests, rate-limit allow-lists were all extended, not bypassed.
