# Payment: Blockers and Decisions for the Owner

## Blocked (cannot be solved by engineering)

| # | Blocker | Why | Unblocks |
|---|---|---|---|
| B1 | No eligible provider confirmed for a Syria-registered receiver | Stripe's own page lists Syria as prohibited; Mollie / PayTabs / ecash not verified | Written eligibility from a provider, or a different receiving entity |
| B2 | Sanctions/legal clearance | OFAC/EU/UK rules apply to the company and its payment partners; not a code matter | Lawyer's written opinion |
| B3 | Real-money test | Legal and commercial approval required first | B1 + B2 |
| B4 | Store billing for in-app purchases | Apple 3.1.1 / Google Play billing policy; not implemented | Decision D1 |

## Requires a business decision

| # | Decision | Default in code | My recommendation |
|---|---|---|---|
| D1 | Sell inside the iOS/Android app? | No: web only, app shows "use the website" | Launch web-only; revisit after revenue exists |
| D2 | Refund policy | 14-day request window, admin decides | Keep, but write it in the terms; EU consumer withdrawal rules for digital services need legal wording |
| D3 | Tax per country, prices incl./excl. tax | 0%, no tax invented | Accountant decides before invoices are issued |
| D4 | Yearly discount | 0% | Pick one (e.g. 2 months free = 16.7%) |
| D5 | Upgrade proration | None (new order) | Acceptable at launch |
| D6 | Currencies offered | USD, EUR, SYP (platform rates) | USD + EUR first; SYP only with a reliable local provider |
| D7 | Receiving entity and seller details on invoices | Empty (boot fails if enabled and incomplete) | Fill after B1/B2 |
| D8 | Finance Admin / Read-only roles | Same as Admin | Split before hiring an accountant |
| D9 | Webhook body retention | Unlimited | 13 months |
| D10 | German gapless invoice rules | Implemented | Accountant review |

## Pending technical work (not blockers)

Browser E2E on staging; admin page component tests; load test of the webhook route; store billing if D1 changes; service-marketplace payments; provider adapters once B1-B3 are cleared.
