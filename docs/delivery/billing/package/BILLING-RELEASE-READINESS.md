# Release readiness — not approved for live payments
All items unverified unless repository evidence establishes otherwise. #807 #808 #809. Implement and sandbox test without waiting for external live approval; no real payments until explicit authorization.

## Development gates
- [ ] Existing code/decisions/issues/PRs audited; #259/D343 conflict recorded; regression baseline captured.
- [ ] Incremental migrations, backups, upgrade tests and recovery; founder dates/flags and grants preserved.
- [ ] 45-currency catalogue validated; approved pricing versions and provider mapping verified.
- [ ] Deterministic test doubles plus isolated Stripe sandbox with realistic products/customers/test methods/webhooks and accelerated lifecycle where supported.
- [ ] All 147 decisions traceable to implementation, tests, PRs, CI and UAT evidence; negative/failure/concurrency and accessibility testing.
- [ ] Codex review per PR, resolve/repeat, owner final approval.

## Before controlled live verification
- [ ] Documented Stripe confirmation covering actual dating/social-discovery model and controlled explicit-media functionality; no assumed acceptance.
- [ ] Legal/accounting review: refund/deletion commitments, consumer rights, tax/GST, registrations, PCI and retention; terms/privacy/conditions/support updates through existing approval/version process.
- [ ] Production secrets, webhook/config isolation, approved Australia-only market and catalogue, tax configuration, monitoring and incident controls verified.
- [ ] Owner explicitly authorises designated live test participants, amount and scope; deploy disabled by default, beta checkout off.

## Before pilot and general availability
- [ ] Controlled transaction, invoice, refund and actual bank settlement/reconciliation evidence.
- [ ] Explicit owner pilot approval; acceptance evidence and incident readiness.
- [ ] Separate owner general availability approval for eligible Australian members only.

## Recovery
Disable affected purchase/upgrade/coupon/publication controls; preserve cancellation, valid access and records. Reconcile external actions, forward recover database state, never blindly roll back payments. Document incident owner, observed effects and remediation.

## Open policy/validation items
Existing #259/D343 annual/quarterly automatic refund commitments conflict with latest support-managed policy; reconcile with legal/owner before policy publication/live. Determine exact annual founding discount handling at eligibility boundary, cumulative refund threshold scope, incognito expiry privacy-safe behavior, financial tax/credit handling, deletion timing with outage/30-day window, provider schedule and portal capabilities, current legal/PCI retention requirements. Do not silently resolve business ambiguities. Mobile gates deferred separately.
