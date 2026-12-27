# Billing decision traceability

One row for each approved billing decision (B001–B147). Full wording: [decision register](package/BILLING-DECISIONS.md). Minimum tests: [acceptance tests](package/BILLING-ACCEPTANCE-TESTS.md), row AT-*nnn* for B*nnn*. State is as found in the code on 27 December 2026 by the [audit](AUDIT-2026-12-27.md). Each billing PR updates the rows it changes and adds its PR and test names to **Evidence**.

| State | Meaning | Rows |
| --- | --- | ---: |
| Built | Already true in the code | 23 |
| Partial | Something reusable exists, but not the decision itself | 30 |
| Not built | Nothing exists | 72 |
| Conflict | Current code, data or published wording disagrees | 3 |
| Process | A way of working or an approval gate, not a feature | 9 |
| Deferred | Waits for the Flutter apps | 10 |

| ID | Decision | Issues | State | Note | Evidence |
| --- | --- | --- | --- | --- | --- |
| B001 | Failed subscription payments | #794 | Partial | Seven days of grace after a failed renewal (D571); member messages follow (#800) | `PaidAccessPersistenceChecks` |
| B002 | Account suspension | #799 | Partial | Suspended accounts are refused except on listed routes; billing must be added | — |
| B003 | Permanent account ban | #798, #799, #807 | Not built |  | — |
| B004 | Voluntary account deletion | #799, #807 | Conflict | Answered (D562); D343 promises automatic refunds. Deleting an account now turns renewal off (D572); no warning about paid time yet | `CheckoutPersistenceChecks` |
| B005 | Discount stacking | #795, #796 | Not built |  | — |
| B006 | Founding membership billing frequency | #795, #796 | Not built | Answered: Q236 (D562) | — |
| B007 | Founding member upgrades | #795, #796 | Not built | Answered: Q236 (D562) | — |
| B008 | Subscription price increases | #794, #806 | Not built |  | — |
| B009 | Refund permissions | #797, #798 | Not built | Answered: Q237 (D562) | — |
| B010 | Payment disputes and chargebacks | #798 | Partial | A dispute ends the paid plan and the renewal, not the account (D571); no review case yet | `PaidAccessPersistenceChecks` |
| B011 | Billing country determination | #791 | Not built |  | — |
| B012 | Changing billing country | #791 | Not built |  | — |
| B013 | Regional pricing abuse | #791 | Not built |  | — |
| B014 | Countries sharing a currency | #791 | Partial | The catalogue holds one price per currency, not per country or provider | — |
| B015 | Tax-inclusive pricing | #791, #807 | Not built |  | — |
| B016 | Tax calculation and compliance | #791, #807 | Not built |  | — |
| B017 | Exchange-rate provider | #791 | Not built |  | — |
| B018 | Exchange-rate calculation window | #791 | Not built |  | — |
| B019 | Regional affordability | #791 | Conflict | Answered (D562); 29 currencies carry an affordability discount | — |
| B020 | Minimum viable subscription price | #791 | Not built |  | — |
| B021 | Pricing review frequency | #791 | Not built |  | — |
| B022 | Price publication | #791, #806 | Not built |  | — |
| B023 | Unsupported local currency | #791 | Not built |  | — |
| B024 | Market activation | #791, #806 | Not built |  | — |
| B025 | Regional pricing overrides | #791 | Partial | The catalogue holds one price per currency, not per country or provider | — |
| B026 | Mobile implementation scope | #810, #811 | Deferred | Flutter in-app purchases | — |
| B027 | Mobile subscription pricing | #792, #810, #811 | Not built |  | — |
| B028 | Cross-platform membership | #795, #810, #811 | Not built |  | — |
| B029 | Duplicate recurring subscriptions | #792, #794, #810, #811 | Partial | A second subscription is blocked and the first shown, on Stripe (D572); other providers come later | `CheckoutPersistenceChecks` |
| B030 | Changing payment providers | #794, #810, #811 | Not built |  | — |
| B031 | Mobile subscription management | #810, #811 | Deferred | Flutter in-app purchases | — |
| B032 | Mobile refund requests | #810, #811 | Deferred | Flutter in-app purchases | — |
| B033 | Purchase restoration | #810, #811 | Deferred | Flutter in-app purchases | — |
| B034 | Purchase ownership and account linking | #810, #811 | Deferred | Flutter in-app purchases | — |
| B035 | Family sharing | #810, #811 | Deferred | Flutter in-app purchases | — |
| B036 | Mobile promotional discounts | #796, #810, #811 | Not built |  | — |
| B037 | Founding member discounts on mobile | #796, #810, #811 | Not built |  | — |
| B038 | Internal Swoovr coupons on mobile | #795, #810, #811 | Not built |  | — |
| B039 | Mobile grace periods | #810, #811 | Deferred | Flutter in-app purchases | — |
| B040 | Pending and unverified purchases | #792, #810, #811 | Built | A finished checkout waits until the payment is confirmed (D571, D572) | `CheckoutPersistenceChecks` |
| B041 | Mobile upgrades and downgrades | #794, #810, #811 | Not built |  | — |
| B042 | Mobile billing country | #810, #811 | Deferred | Flutter in-app purchases | — |
| B043 | Provider catalogue synchronisation | #810, #811 | Deferred | Flutter in-app purchases | — |
| B044 | Membership comparison page | #800 | Not built |  | — |
| B045 | Membership management navigation | #800 | Not built |  | — |
| B046 | Annual versus monthly default | #800 | Not built |  | — |
| B047 | Upgrade prompts | #800 | Not built |  | — |
| B048 | Checkout presentation | #792, #800 | Built | Own page with order summary and Stripe's embedded form (D572) | `CheckoutPersistenceChecks`, `HostingProxyChecks` |
| B049 | Checkout disclosures | #792, #800 | Partial | Plan, currency, due today, renewal amount and date, cancelling and terms (D572); tax and discounts follow (#807, #796) | `CheckoutPersistenceChecks` |
| B050 | Purchase confirmation | #800, #802 | Partial | Confirmation in the app and invoices at Stripe (D572); email follows (#800) | `CheckoutPersistenceChecks` |
| B051 | Upcoming monthly renewals | #802 | Not built |  | — |
| B052 | Upcoming annual renewals | #802 | Not built |  | — |
| B053 | Complimentary entitlement expiry | #802 | Partial | Founding Plus notices 7 days and 1 day before (D563); admin grants have none | — |
| B054 | Founding discount expiry | #802 | Not built |  | — |
| B055 | Failed payment notifications | #802 | Not built |  | — |
| B056 | Cancellation confirmation | #800, #802 | Not built |  | — |
| B057 | Scheduled membership changes | #794, #800 | Not built |  | — |
| B058 | Cancellation feedback | #800 | Not built |  | — |
| B059 | Retention offers | #800 | Not built |  | — |
| B060 | Refund visibility | #798, #802 | Not built |  | — |
| B061 | Billing history | #800 | Not built |  | — |
| B062 | Features after membership expiry | #801 | Partial | Saved filters and distances are kept after a downgrade; other paid features are not built | — |
| B063 | Paid feature settings after downgrade | #801 | Partial | Saved filters and distances are kept after a downgrade; other paid features are not built | — |
| B064 | Transactional notification preferences | #800, #802 | Partial | Notification preferences exist (D554); no billing kinds | — |
| B065 | Cross-device membership updates | #800, #801 | Not built |  | — |
| B066 | Billing administration navigation | #803 | Not built |  | — |
| B067 | Member account billing tab | #803 | Partial | Admin has a Membership tab for grants; no financial actions | — |
| B068 | Billing staff roles | #797 | Built | Billing role with separate permissions, root admin only (D567) | `BillingAccessChecks`, `BillingAccessPersistenceChecks` |
| B069 | Sensitive financial actions | #797 | Partial | Permission changes (D567) and refund requests and decisions (D568) need a recent sign-in, MFA, a reason and confirmation; other money actions follow | `BillingAccessPersistenceChecks`, `RefundRequestPersistenceChecks` |
| B070 | Refund approval threshold | #797, #798 | Built | AUD 100 in a rolling 30 days, another person approves, owner's exception recorded (Q237, D568) | `RefundPolicyChecks`, `RefundRequestPersistenceChecks` |
| B071 | Refund threshold conversion | #797, #798 | Partial | Settlement rate, rounded up and kept; no rate means approval (D568). Catalogue rate not connected (#791) | `RefundPolicyChecks`, `RefundRequestPersistenceChecks` |
| B072 | Refund calculation interface | #797, #798, #803 | Not built |  | — |
| B073 | Support ticket association | #797, #798 | Partial | Every refund request needs a support case number (D568); it is not looked up in the helpdesk | `RefundRequestPersistenceChecks` |
| B074 | Financial action audit history | #797, #798 | Partial | Separate permanent audit for refund requests and decisions (D568); other financial actions follow | `RefundRequestPersistenceChecks` |
| B075 | Financial dashboard | #803, #804 | Not built |  | — |
| B076 | Revenue reporting currency | #804 | Not built |  | — |
| B077 | Monthly recurring revenue calculation | #804 | Not built |  | — |
| B078 | Financial reporting periods | #804 | Not built |  | — |
| B079 | Accounting exports | #804 | Not built |  | — |
| B080 | Payment reconciliation | #805 | Not built |  | — |
| B081 | Stripe payout visibility | #805 | Not built |  | — |
| B082 | Subscription search and filtering | #803 | Not built |  | — |
| B083 | Complimentary membership reporting | #804 | Partial | Grants record source, tier and dates; no report | — |
| B084 | Promotion campaign reporting | #796, #804 | Not built |  | — |
| B085 | Bulk subscription operations | #806 | Not built |  | — |
| B086 | Manual payment records | #806 | Partial | Grants are the only staff route; no way to mark a plan as paid | — |
| B087 | Payment method visibility | #797, #803 | Not built |  | — |
| B088 | Financial incident controls | #803, #806 | Not built |  | — |
| B089 | Billing communications history | #802 | Not built |  | — |
| B090 | Application architecture | #790 | Built | Isolated `Billing` folders in the existing projects (D564–D566) | — |
| B091 | Payment provider abstraction | #790 | Built | Provider contract with capabilities (D565) and Stripe's implementation (D570) | `StripeChecks` |
| B092 | Billing data storage | #790 | Built | Three billing tables in PostgreSQL (D564) | — |
| B093 | Financial transaction records | #790, #805 | Built | Append-only ledger, enforced by the database (D564) | — |
| B094 | Stripe customer creation | #790, #792 | Built | One customer per member, made safely (D565), in Stripe with the account id only (D570) | `StripeChecks`, `BillingOperationPersistenceChecks` |
| B095 | Financial operation idempotency | #790, #793 | Built | Saved operations with one key and checked retries (D565) | — |
| B096 | Webhook authentication | #790, #793 | Built | Only verified events are accepted (D566), with Stripe's signature check (D571) | `PaidAccessPersistenceChecks`, `BillingJobPersistenceChecks` |
| B097 | Webhook processing | #790, #793 | Built | Inbox with duplicates, retries and a failed list (D566), public address and worker (D571) | `PaidAccessPersistenceChecks` |
| B098 | Out-of-order webhook events | #790, #793 | Built | Handlers read Stripe's current state under the account lock (D566, D571) | `PaidAccessPersistenceChecks` |
| B099 | Background job infrastructure | #790, #793 | Built | PostgreSQL jobs with leases (D566); worker starts with #793 | — |
| B100 | Transactional outbox | #790, #793 | Built | Follow-up jobs saved with their change (D566) | — |
| B101 | Subscription state model | #790, #794 | Built | Provider state, our state, renewal, paid-through and plan kept apart (D564, D571) | `PaidAccessPersistenceChecks` |
| B102 | Entitlement enforcement | #795, #801 | Partial | Paid plans join the entitlement service (D571); feature checks follow (#801) | `PaidAccessPersistenceChecks` |
| B103 | Entitlement caching | #795, #801 | Not built |  | — |
| B104 | Provider outages | #793, #805 | Built | Paid plans survive an outage; missed changes are read again (D571) | `PaidAccessPersistenceChecks` |
| B105 | Concurrent membership operations | #790 | Built | One unfinished operation per account, enforced by lock and index (D565) | — |
| B106 | Subscription scheduling | #794 | Not built |  | — |
| B107 | Deferred paid membership after a complimentary grant | #794 | Partial | No charge beside an equal complimentary plan, clear agreement for a higher one (D572); later starts follow (#794) | `CheckoutPersistenceChecks` |
| B108 | Cancellation and refund orchestration | #798 | Not built |  | — |
| B109 | Stripe monetary amounts | #790 | Built | Minor units with currency, decimal arithmetic (D564) | — |
| B110 | Pricing catalogue validation | #791 | Partial | JSON Schema and checked amounts exist; nothing reads them | — |
| B111 | Pricing import and publication | #791 | Not built |  | — |
| B112 | Secrets and credentials | #790 | Partial | Test keys from the environment only, never printed; hosted apps refuse billing (D566, D570). Rotation and hosted secrets follow | `StripeChecks` |
| B113 | Environment isolation | #790 | Partial | Records separated by environment (D564); only test keys accepted (D570); webhook endpoints follow | `StripeChecks` |
| B114 | Payment data and PCI scope | #792 | Built | Card details stay in Stripe's form (D572); the formal review is before launch | `CheckoutPersistenceChecks`, `HostingProxyChecks` |
| B115 | Financial data retention | #799, #807 | Conflict | Audit records expire after 24 months (D262); the ledger needs its own store | — |
| B116 | Account deletion orchestration | #799 | Partial | Renewal is turned off and retried when an account is deleted (D572); no hold on final deletion yet | `CheckoutPersistenceChecks` |
| B117 | API and authorisation boundaries | #790, #797 | Partial | Separate APIs; billing permissions enforced on the server (D567) and used by the refund request routes (D568) | `BillingAccessChecks`, `RefundRequestPersistenceChecks` |
| B118 | Operational observability | #793, #805 | Not built |  | — |
| B119 | Provider API versioning | #793 | Not built |  | — |
| B120 | Implementation sequencing | #790 | Process | Applies to every billing PR | — |
| B121 | Existing functionality preservation | #789 | Process | Applies to every billing PR | — |
| B122 | Database migrations | #790 | Process | Applies to every billing PR | — |
| B123 | Stripe account approval | #792, #807 | Not built | Answered: Q239 (D562); the owner asks Stripe | — |
| B124 | Local development | #790, #808 | Built | Predictable fake provider for tests (D565) and a separate run against Stripe test mode (D570) | `StripeChecks` |
| B125 | UAT financial environment | #792, #808 | Not built |  | — |
| B126 | Initial billing market | #791, #809 | Not built |  | — |
| B127 | Production billing activation | #792, #806, #809 | Partial | Environment secrets and `HostingPolicy` exist; no Stripe keys | — |
| B128 | Founding membership migration | #789, #795 | Partial | Free Plus now ends after three months, with notices (D563); discount window not built | — |
| B129 | Existing complimentary grants | #789, #795 | Built | Grants are preserved; the new compatibility rules are still to add | — |
| B130 | Membership availability during beta | #809 | Built | No checkout exists; grants and founding benefits work | — |
| B131 | Automated test coverage | #808 | Not built |  | — |
| B132 | Financial calculation testing | #808 | Not built |  | — |
| B133 | Subscription lifecycle testing | #794, #808 | Not built |  | — |
| B134 | Financial failure testing | #793, #798, #808 | Not built |  | — |
| B135 | Entitlement compatibility testing | #795, #808 | Not built |  | — |
| B136 | Security and permission testing | #797, #808 | Partial | Negative permission, sign-in and approval tests (D567, D568); webhooks follow | `BillingAccessChecks`, `RefundRequestPersistenceChecks` |
| B137 | Member UI acceptance testing | #800, #808 | Not built |  | — |
| B138 | Admin UI acceptance testing | #808 | Not built |  | — |
| B139 | Tax and consumer compliance | #799, #807 | Process | Legal and accounting review (#807) | — |
| B140 | Terms and privacy documentation | #799, #807 | Partial | Terms section 7 and the deletion page cover paid plans in part | — |
| B141 | Controlled live payment testing | #809 | Process | Owner approval gates | — |
| B142 | Progressive production rollout | #809 | Process | Owner approval gates | — |
| B143 | Rollback and incident recovery | #806, #809 | Not built |  | — |
| B144 | Release evidence | #789, #808, #809 | Process | This table; test and PR columns are filled as work lands | — |
| B145 | Pull request review | #789, #808, #809 | Process | Applies to every billing PR | — |
| B146 | Production go-live authority | #809 | Process | Owner approval gates | — |
| B147 | Mobile production readiness | #810, #811 | Deferred | Flutter in-app purchases | — |
