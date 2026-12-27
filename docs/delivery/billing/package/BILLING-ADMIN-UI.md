# Admin design and operational acceptance
Visual guidance only. References: [refunds and entitlements](https://github.com/repasscloud/swoovr/blob/docs/billing-ui-guidelines-788/docs/design/billing-guidelines/admin-refunds-entitlements.html), [overview and pricing](https://github.com/repasscloud/swoovr/blob/docs/billing-ui-guidelines-788/docs/design/billing-guidelines/admin-overview-pricing.html). Reuse existing design system; prototypes fictional, not fully browser-tested. #791 #797 #798 #803–#806.

| Screen | Required behaviour |
|---|---|
| Overview | active subscribers, MRR, gross/net, tax/fees/refunds, failed payments/disputes, separate complimentary totals, attention queues |
| Member Billing & Entitlements | provider/customer/subscription IDs, effective tier separate from paid state, grants, paid-through, masked methods, audit, support case |
| Customers/Subscriptions | search member ID/email/provider IDs, filters tier/provider/status/currency/country/renewal, authorized lifecycle actions |
| Transactions/Refunds | original eligible amount, consumed/remaining time, suggested refund, override, currency, prior refunds, resulting tier, case/reason, independent approval; separate refund-only/termination |
| Disputes | provider status/evidence, review case, suspend disputed source and stop renewal; no automatic ban |
| Regional pricing | import JSON draft, schema/semantic errors, price diff, minimum net warning, >10% warning, overrides/reasons, review reminders, approve/staged sync/version history |
| Products/Discounts | provider mappings, Stripe coupons and promotion codes, eligibility/duration/redemptions, internal coupon independence |
| Reconciliation/Payouts | daily discrepancies, audited repair, settlement dates, fees, adjustments, failures |
| Reports | configurable periods including Australian financial year, AUD consolidation and originals, CSV/JSON exports, campaign conversion and retention |
| Controls | independent incident flags, controlled price migrations, cancellation remains accessible |
| Communications | event, recipient, delivery, timestamp, template version, authorized resend |

Sensitive actions require recent authentication, reason, confirmation, granular permissions, Zammad case when required. AUD100 equivalent cumulative threshold with independent approval, no self-approval or splitting. No full card details. Do not fabricate paid records; use existing grant path. No bulk refunds or cancellations initially. Test negative permissions and partial failures in browser workflows.
