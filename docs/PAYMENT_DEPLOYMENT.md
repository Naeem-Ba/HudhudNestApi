# Payment Deployment

Nothing here is done by the code change itself. Every step is manual and in this order. **Default after deploy: payments OFF** (`Payments:Enabled=false`): the catalog is empty, purchases answer 503, the old bank-transfer flow is unchanged.

## 1. Ship the code (safe, payments stay off)

1. Merge the API PR, then the app PR (main -> release for Netlify).
2. Run the **Migrator** for `AddPaymentSystem` (additive: new tables + audit trigger; no existing table changes). Take a backup/branch first as for every migration; rollback = restore, or leave the unused tables.
3. Deploy the API on Render. Check `/health/ready`.
4. Publish the app on Netlify.
5. Verify: `GET /api/payments/catalog` -> `{"enabled":false,...}`; /pricing behaves as before; /admin/payments loads for an admin.

## 2. Staging with the sandbox (no money)

Staging only: `Payments__Enabled=true`, `Payments__AllowTestProvider=true`, `Payments__ReturnBaseUrl=https://<staging app origin>`, `Payments__Providers__test__WebhookSecret=<random>`. In admin -> Providers enable "Sandbox". Run the manual script in `PAYMENT_TESTING.md`. **Production refuses to boot with `AllowTestProvider=true`.**

## 3. Before ANY real provider in Production (all must be true)

- [ ] A legal entity and structure cleared by a lawyer for sanctions (see `PAYMENT_PROVIDER_COMPARISON.md`); a provider that accepted that entity in writing.
- [ ] Signed merchant agreement, live + sandbox credentials, official integration docs.
- [ ] Adapter written against those docs, reviewed, and tested in the provider's sandbox end to end (checkout, webhook signature, refund, recurring if used).
- [ ] Terms of service, privacy policy (payment data, provider named), refund policy, imprint (seller identity) published. `Payments__Seller__Name/Address/Country/TaxId` complete. Production boot fails if Enabled with an incomplete seller or a non-https `ReturnBaseUrl`.
- [ ] Tax decision per market in `Payments__Tax__*` from an accountant (default 0: no tax invented). Gapless invoice numbering confirmed for Germany.
- [ ] Store policy decision (web-only vs StoreKit/Play Billing).
- [ ] Webhook URL registered at the provider: `https://api.hudhudnest.com/api/payments/webhooks/<code>`; signing secret in Render env only.
- [ ] Alerts configured (runbook), on-call owner named.
- [ ] A real-money test of the smallest amount, by the company, with a real refund, documented. Only then enable the provider in admin with the approval note, then `Payments__Enabled=true`.

## Configuration reference

| Setting | Default | Meaning |
|---|---|---|
| `Payments__Enabled` | false | Master switch |
| `Payments__AllowTestProvider` | false | Sandbox provider; forbidden in Production |
| `Payments__OrderTtlMinutes` | 60 | Unpaid order lifetime |
| `Payments__ReturnBaseUrl` | empty | Web app origin used in provider return URLs |
| `Payments__YearlyDiscountPercent` | 0 | Yearly vs 12 months |
| `Payments__TermsVersion` | 2026-11-08 | Stored with every renewal consent; bump when terms change |
| `Payments__RefundRequestWindowDays` | 14 | Customer refund window |
| `Payments__Tax__DefaultRatePercent`, `__PricesIncludeTax`, `__RatesByCountry__DE` | 0 / false / none | Tax |
| `Payments__Seller__Name/Address/TaxId/Country` | empty | Printed on every invoice |
| `Payments__Providers__<code>__*` | none | Provider credentials: environment only, never in git |

## Rollback

Disable in admin (provider) or `Payments__Enabled=false`: new purchases stop immediately; existing subscriptions keep their access; open orders expire. Webhooks for already-created orders keep being accepted so no payment is lost. Code rollback does not require a migration rollback (tables are additive).
