# Payment Testing

## What exists

| Suite | Count | Covers |
|---|---|---|
| `Integration.Tests/Payments` | 47 | Full HTTP + PostgreSQL: purchase, idempotency, server price, failures, expiry, late success, concurrency (5 parallel settlements), outbox + repair, reconciliation, renewal, grace, consent, refunds (full, partial, rejected), listing fees, webhook signature/replay/mismatch/oversize, IDOR, auth on every endpoint, admin separation, no mark-paid, audit immutability, no secrets/card data, payments-off default |
| `Application.Tests/Payments` | 16 | `PaymentOrder` state machine, refund arithmetic, over-refund, terminal states, invalid orders, consent rule, USD freeze |
| `Infrastructure.Tests/Payments` | 5 | Sandbox refused in Production, signature valid/forged/tampered/stale, random secret |
| `Architecture.Tests` | 3 new | No mark-paid action, admin endpoints all need `Payments.*`, only the webhook controller is anonymous; `PublicEndpointPolicyTests` allow-list updated |
| App Karma | about 35 new (full app suite 1676/1676) | API services (routes, no amount sent, no mark-paid), checkout (quote shown, providers per currency, consent, idempotency key reuse, hand-off, non-https ignored, native blocked, unavailable), order page (never trusts the return URL, polling, delivery states), formatting, pricing CTA with payments on/off |

## How to run (needs PostgreSQL and Redis, see `docs/development`)

```
# API
source ci-env.sh   # connection strings, test secrets
dotnet test tests/HudhudNestApi.Integration.Tests --filter "Feature=Payments"
dotnet test tests/HudhudNestApi.Application.Tests --filter "Feature=Payments"
dotnet test tests/HudhudNestApi.Infrastructure.Tests --filter "Feature=Payments"
dotnet test tests/HudhudNestApi.Architecture.Tests
# App
npm run test:ci -- --include='src/app/features/payments/**/*.spec.ts'
npm run check:i18n && npm run typecheck && npm run build:prod
```

## Not covered yet (honest list)

1. **No real provider has ever been called.** Everything real-world about a provider (signature scheme, timeouts, 3-D Secure, declined-card codes) is untested by definition.
2. **No browser E2E** of the checkout. The app logic is unit-tested and the API is integration-tested; a Playwright run against a deployed staging with the sandbox provider is the next step (`e2e/` exists in the app repo).
3. No load test of the webhook route.
4. German invoice requirements and tax rates: accountant review, not a test.
5. Admin pages have no component tests yet (the API behind them does).
6. CI on GitHub could not be run: the Actions budget is blocked; results above are local.

## Manual test script on staging (sandbox provider, `Payments__AllowTestProvider=true`)

1. Sign in, open /pricing, choose a paid plan -> checkout shows the server price. 2. Pick "Sandbox", tick renewal -> continue -> sandbox page -> "Simulate success" -> order page shows paid + invoice. 3. /payments shows the subscription; cancel renewal; resume. 4. Request a refund from the order page; as admin approve; the plan ends and a credit note appears. 5. Repeat with "Simulate failure" and "Simulate cancel". 6. Close the tab on the sandbox page, reopen the order: still "waiting", never "paid". 7. As another user open the first user's order URL: not found.
