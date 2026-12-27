# Web purchase pricing

Added 1 December 2026 (owner). Reference data for paid tiers bought on the **web UI** (Stripe). Not yet wired into the application; it will be factored in later. Apple/Google store pricing is separate and not covered here.

| File | What it is |
| --- | --- |
| [`swoovr-regional-pricing.schema.json`](swoovr-regional-pricing.schema.json) | JSON Schema (draft 2020-12) for the regional pricing catalogue. Pins `schemaVersion` 1, base currency AUD, the allowed currency codes and each currency's Stripe minor-unit factor. |
| [`swoovr-pricing-all-currencies.json`](swoovr-pricing-all-currencies.json) | Current web pricing: Plus and Premium, monthly and yearly, in 45 currencies, with the Stripe amounts to charge. |

## Catalogue shape

Each entry under `currencies` records how its prices were derived and the result:

- Inputs: `basePlusMonthly` / `basePremiumMonthly` (AUD 7.99 / 14.99), `exchangeRate` from AUD, `affordabilityMultiplier` (regional adjustment), `roundingIncrement` and `roundingOffset` (price endings such as .99 or 4,990), `annualFreeMonths` (2: yearly = 10 × monthly), and `approvedAudAnnualOverride` (true only for AUD).
- Prices: `plusMonthly`, `premiumMonthly`, `plusYearly`, `premiumYearly` in major units.
- Stripe: `stripeMinorUnitFactor` (100, or 1 for zero-decimal currencies such as JPY) and `stripeAmounts` = price × factor.

AUD matches CONFIRMED D63 (Plus 7.99/month, 79.99/year; Premium 14.99/month, 149.99/year). Examples: USD 4.99 / 9.99 / 49.99 / 99.99; GBP 3.99 / 7.99 / 39.99 / 79.99; JPY 800 / 1,500 / 8,000 / 15,000.

Checked 1 December 2026: every `stripeAmounts` value equals price × factor, and the schema and catalogue list the same 45 currencies. Not checked: full schema validation (no validator installed).

## OPEN before use

Tax treatment, how Stripe prices/products map to internal offers (see [commerce §6](../05-VENUES-VOUCHERS-AND-COMMERCE.md#6-entitlements-and-subscriptions)), how the member's currency is chosen, and how founding-member discounts (D63) apply.

See the [billing audit](../../delivery/billing/AUDIT-2026-12-27.md) (27 December 2026): 29 currencies still carry an affordability multiplier below 1, which B019 rules out (Q240: they stay unpublished drafts until recalculated, D562).
