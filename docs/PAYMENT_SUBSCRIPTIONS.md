# Payment Subscriptions

## Model

One live subscription per user (database-enforced). The benefit itself is the existing `UserAccount` plan (tier, status, expiry); the subscription row adds billing facts: interval, current period, cancel-at-period-end, consent, renewal attempts, grace end, pending downgrade.

## First payment

The customer chooses plan + interval (Monthly / Yearly, yearly discount percent configurable, default 0) + currency + provider. Auto-renew is **opt-in**: a separate checkbox, unticked by default, with text that states the amount, the interval and that it renews until cancelled, and a link to the terms. Ticking stores the consent: time, terms version, amount, currency, provider and payment-method reference. Without it the purchase is one period only and nothing is charged again. A provider that cannot renew (`Recurring=false`) never shows the box.

## Renewal

- Due at `CurrentPeriodEnd`. The engine creates a renewal order **only if** auto-renew is authorised, the subscription is not cancelled, and the renewal price does not exceed the consented amount (otherwise the customer gets a "needs your approval" notice and nothing is charged).
- The charge goes through the same settlement code as a first payment.
- Success: new period, `Active`, notice, invoice.
- Failure: `PastDue`, benefits continue during the **grace period (7 days)**, retries on days 0, 1, 3, 5 after the period end, notice on each failure. When grace ends: `Expired`, the paid plan ends, notice.

## Customer actions

- Cancel: stops renewal; access stays to the end of the paid period (status Active with `cancelAtPeriodEnd`, becomes `Cancelled` at the end).
- Resume: allowed until the period ends.
- Downgrade: scheduled for the period end (`pendingPlanTier`). Upgrade: a new order (no proration; difference is not credited. Business decision pending).
- Refund: within the refund window; a refund of the current period ends the plan now (`EndPaidPlanNow`) and issues a credit note.

## Edge cases covered by tests

Cancelled subscription is not renewed and ends as `Cancelled`; declined renewal keeps benefits through grace then `Expired`; no consent means no automatic charge; consent requires the current terms version; renewal above consent is refused; two simultaneous first payments cannot create two subscriptions.

## Not covered

Proration, pausing, coupons beyond a fixed discount field, metered billing, dunning emails beyond the in-app/mail notices, provider-side subscriptions (renewals are driven by our engine charging a stored payment-method reference; a provider that only supports its own recurring objects would need an adapter-level design change).
