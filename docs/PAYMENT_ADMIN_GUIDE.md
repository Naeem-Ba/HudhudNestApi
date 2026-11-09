# Payment Admin Guide

Where: web app -> admin menu -> **Payments (online)** (`/admin/payments`). Requires the Admin role. The older **Payment requests** page (bank-transfer queue) stays and is independent.

## The golden rule

An order is paid only when the **provider** says so. You cannot mark an order paid, and nobody can ask you to. If a customer says "I paid" and the order is still open, use **Re-check with provider**; if the provider does not know the payment, it did not happen.

## Tabs

| Tab | Use it to |
|---|---|
| Dashboard | Revenue (USD and per currency), order counts, active/past-due subscriptions, and the **Needs attention** tiles: failed webhooks, stale pending orders, paid-but-not-delivered orders, open refund requests, past-due subscriptions. Button: reconcile pending payments with providers |
| Transactions | Search by order number, filter by status. Open a row for the full story: provider transactions, audit trail, correlation id (quote it to the provider), notes, **Re-check with provider**, **Refund via provider** |
| Subscriptions | See plan, status (Active / PastDue / Cancelled / Expired), period end, auto-renew, attempts |
| Refunds | Approve or reject customer requests; retry a failed or approved refund. Approve calls the provider; the order only becomes Refunded when the provider confirms |
| Providers | See each adapter: implemented? allowed here? enabled? currencies, capabilities. Enabling a real provider needs a **business approval note** (who approved, on what basis) |
| Webhooks | Monitor inbox state, attempts and last error. **Reprocess** failed or dead-lettered events |
| Reports | Revenue grouped by day / month / provider / product / currency (USD equivalents use the rate frozen on each order) |

## Daily routine

1. Dashboard -> clear every red tile.
2. Webhooks -> any `Failed`/`DeadLetter`? Read the error, fix the cause, Reprocess.
3. Refunds -> decide open requests (target: 2 working days).
4. A "paid, not delivered" order means the customer paid and the benefit failed (e.g. listing sold). The system already raised a refund; confirm it and write to the customer.

## What you can not do (by design)

Edit amounts, mark paid/succeeded/delivered, delete audit rows, enable a provider whose adapter is not implemented, enable the sandbox provider in Production.

## Roles

Today every payment admin has full access. Planned (one-line change): a Read-only role for accountants and a Finance Admin role that alone may decide refunds and providers. Until then, grant the Admin role sparingly.
