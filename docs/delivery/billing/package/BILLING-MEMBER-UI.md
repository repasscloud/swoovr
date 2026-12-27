# Member Web design and acceptance
Design direction only; no mandatory visual layout. Existing Blazor conventions, responsive/accessibility. Reference [member-billing.html](https://github.com/repasscloud/swoovr/blob/docs/billing-ui-guidelines-788/docs/design/billing-guidelines/member-billing.html). #800, #794, #801.

| Screen | Requirements |
|---|---|
| Comparison | Free/Plus/Premium, current tier, monthly default, annual savings, approved regional price; actual entitlement matrix |
| Membership & Billing | effective tier and source distinct from recurring billing, provider, paid-through/expiry, next payment, grant dates, scheduled changes |
| Checkout | dedicated Embedded Checkout page; tier/currency/tax/discount/due now/recurring/renewal/terms/cancellation; no card fields in Swoovr |
| Upgrade/downgrade | preview now versus next renewal, provider-confirmed amounts, effective date; amend/cancel schedule |
| Cancel | direct accessible action, optional feedback only, retain paid access, immediate confirmation, restore when compatible |
| Payment management | originating provider portal/native management; masked details only |
| Coupons | separate internal coupon redemption and web Stripe promotions, explain eligibility |
| History | all payment events, failures, refunds, statuses, available invoices/receipts, provider |
| Support | billing case creation and refund request; preserve existing support workflow |

States: Free, active, grace, pending, cancelled but paid, scheduled, complimentary, expired, disputed, provider outage. Avoid intrusive upsell; contextual explanation only. Cross-device refresh; server authoritative. Prevent accidental disclosure on downgrade; preserve private content. Browser tests including keyboard navigation, accessible labels, mobile viewport, loading/error/empty states and cancel while suspended.
