# Payment Provider Comparison

**Rule used:** only statements from the provider's own official pages count. Anything not verified is marked **Unverified** and no API is assumed. No adapter for any real provider is written; four documented empty adapters (`stripe`, `mollie`, `paytabs`, `ecash`) exist so the admin can see the candidate and why it cannot be switched on. A sandbox provider (`test`) exists for development and is refused in Production by environment name.

Context: the entity receiving the money is a company registered in Syria; markets are Syria, Germany, rest of world; one-time and recurring charges.

## Verified facts

| Topic | Fact | Source |
|---|---|---|
| Stripe and Syria | Stripe's restricted-businesses page lists jurisdictions it has determined to be prohibited, "including, Cuba, Iran, North Korea, and Syria" (plus Crimea, Donetsk and Luhansk), and bars dealings with persons on US/UK/EU/UN restricted lists. | https://stripe.com/us/restricted-businesses/ |
| Apple | 3.1.1: unlocking features or functionality (subscriptions, premium content) must use in-app purchase; apps may not use their own mechanisms. 3.1.1(a) link-out entitlements exist and vary by region; the US storefront has no such restriction. 3.1.3(b): multiplatform services may give access to what was acquired elsewhere if also available as in-app purchase. | https://developer.apple.com/app-store/review/guidelines/ |
| Google Play | Apps that charge for in-app features/services must use Play's billing system, unless an exemption applies (physical goods and services, peer-to-peer payments, donations...) or an alternative-billing programme applies in an eligible country. | https://support.google.com/googleplay/android-developer/answer/9858738 |

## Not verified from an official source (do not rely on)

| Provider | Status | What we could not confirm |
|---|---|---|
| Mollie | **Unverified.** The official help page could not be fetched in this environment. | Whether a Syrian-registered merchant can be onboarded; sanctioned-country list. Ask Mollie in writing. |
| PayTabs | **Unverified.** Its published merchant regions were not confirmed to include Syria; we found no official page listing Syria. | Eligibility, settlement country, recurring/tokenisation scope. Ask PayTabs in writing. |
| ecash (local wallet) | **Unverified.** No official public API documentation found. | Everything. A signed merchant agreement and the provider's own integration documents are required before any adapter is written. |
| Local Syrian banks / wallets | Not researched beyond the above; they are licensed, bilateral integrations. | Needs the company to open the conversation. |

Third-party blog posts that came up in searches were **not** used as evidence.

## Capability matrix (what each adapter would have to provide)

| Capability | `test` (built) | Stripe | Mollie | PayTabs | ecash |
|---|---|---|---|---|---|
| Adapter in this repo | Implemented (sandbox only) | Empty stub | Empty stub | Empty stub | Empty stub |
| Hosted checkout | Yes | Official feature, adapter not written | Unverified | Unverified | Unverified |
| Signed webhooks | Yes (HMAC-SHA256, 5 min tolerance) | Official feature, adapter not written | Unverified | Unverified | Unverified |
| Recurring | Yes (simulated) | Unverified for our model | Unverified | Unverified | Unverified |
| Refunds | Yes | Unverified for our model | Unverified | Unverified | Unverified |
| Allowed for a Syria-registered receiver | n/a (no money) | **No**, per Stripe's own page | Unverified | Unverified | Unverified |

## What this means

1. **No real provider can be switched on today.** Not for technical reasons: for eligibility reasons that need answers from the providers and from a lawyer.
2. Stripe is only conceivable if a *different legal entity in a supported country* receives the money (for example a German company). That is a corporate and tax structure decision with sanctions implications, not a code change.
3. Sanctions compliance (OFAC/EU/UK) applies to the company and to its payment partners. Nothing in this repository is legal advice; a lawyer must clear the structure before any real provider contract.
4. Before writing an adapter, obtain: signed merchant agreement, sandbox credentials, official API + webhook-signature documentation, the settlement currency/country, refund and recurring terms. The adapter is then one class implementing `IPaymentProvider` (`IRecurringPaymentProvider` for renewals); the engine does not change.
