# API requirements (illustrative route families)
Use existing routing conventions (no mandatory /v1). Names below are proposed, not approved exact contracts. All operations server-authorised; do not trust user-supplied provider IDs, amounts, currency, tier or eligibility. Return stable operation IDs, explicit pending/succeeded/failed/approval-required states and machine-readable validation errors. Repeated requests must not cause duplicate charges/refunds.

| Audience | Proposed route family | Required behaviour |
|---|---|---|
| Member | GET /me/membership, /me/billing | effective tier, source, recurring state, paid-through, grants, scheduled changes, provider |
| Member | GET /me/billing/prices | approved market/provider price options, tax disclosure and comparison |
| Member | POST /me/billing/checkout | server-selected price, verified ownership, eligibility, stable operation, embedded session |
| Member | POST /me/billing/portal | authenticated provider session, allowlisted return destination |
| Member | POST /me/billing/change/preview | provider invoice preview, timing, credits/tax/discount, due and next amount |
| Member | POST /me/billing/change | confirmed preview, revalidate version/eligibility, immediate or scheduled |
| Member | POST /me/billing/cancel, /restore | no cancellation friction; exact expiry, grant compatibility |
| Member | GET /me/billing/history | scoped transactions, invoices, refunds, failures and provider references |
| Member | POST /me/coupons/redeem | existing internal coupon flow with compatibility checks |
| Staff | /admin/billing/customers, /subscriptions, /transactions | granular read permissions, search/filter/page |
| Staff | /admin/billing/refunds/preview, /request, /approve | cap and suggested amount, reason/case, independent approval, durable operation |
| Staff | /admin/billing/pricing/import, /preview, /publish | versioned schema/semantic validation, staged sync, approval |
| Staff | /admin/billing/discounts, /promotions | provider coupon administration, eligibility, audit |
| Staff | /admin/billing/disputes, /reconciliation, /payouts | scoped provider evidence and audited resolution |
| Staff | /admin/billing/reports, /exports, /controls | date ranges, AUD and original values, restricted export and incident switches |
| Provider | POST /billing/webhooks/stripe | raw signature verification, durable inbox, prompt acknowledgement |

For every mutation: ownership/role, recent authentication if sensitive, explicit confirmation, reason and case where required, idempotency, concurrency/version check, persistent operation, provider verification, audit and notification outbox. No raw card data. Staff cannot fabricate paid transactions. Member can cancel even during purchase incident or suspension.
