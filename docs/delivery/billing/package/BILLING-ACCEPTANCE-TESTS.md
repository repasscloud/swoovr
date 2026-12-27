# Acceptance and traceability
These are proposed test requirements, not executed results. Every B decision must map to concrete test IDs, PRs, CI results and UAT evidence. The table maps each decision to issue owners and a minimum acceptance assertion; expand into positive/negative, boundary and failure scenarios, not just one assertion per decision.

## Critical cross-cutting scenarios
| Test | Expected |
|---|---|
| FIN-01 all 45 currencies | integer amounts, zero/special decimals, rounding boundaries, AUD overrides and annual savings validated |
| FIN-02 refund | discounted actual paid amount, leap period, prior refunds, cap, threshold, independent approval and no duplicate |
| FIN-03 upgrade | provider preview, failed payment no upgrade, confirmed payment immediate; scheduled next actual renewal |
| LIFE-01 | purchase→renew→failure→7-day grace→recover/expire; cancel retains paid period; restore only eligible |
| LIFE-02 | grant blocked while recurring/retrying, allowed after cancel, highest tier and expiry fallback; founder flag unchanged |
| LIFE-03 | scheduled paid start after grant, explicit consent, no charge during grant, concurrent grant/purchase serialized |
| FAIL-01 | concurrent first checkout creates one customer; timeout/retry no double charge or refund |
| FAIL-02 | forged webhook rejected; duplicate/out-of-order event does not regress state; crash after inbox/outbox recovers |
| FAIL-03 | partial cancel/refund step failure recoverable; reconcile unknown provider state before retry |
| FAIL-04 | partial catalogue sync no incomplete activation; provider outage retains verified valid access |
| SEC-01 | cross-account access rejected; staff role separation, recent auth, no self-approval, threshold anti-splitting |
| SEC-02 | no PAN/CVV/secrets in API/logs/exports; local/UAT cannot reach production credentials |
| PRIV-01 | downgrade preserves private albums/settings safely, no silent exposure, safety unaffected |
| DEL-01 | suspension cancellation accessible; permanent ban stops renewal; deletion workflow handles outage and preserves lawful records only |
| UI-01 | member comparison, checkout, history, cancellation, upgrade, coupon, accessibility and cross-device refresh |
| UI-02 | Admin refund/approval, catalogue, discount, reports, reconciliation, emergency flags; negative permissions |
| REL-01 | existing founder/grants regression, migration backup/upgrade/recovery, disabled production flags, sandbox evidence |

## Decision-level matrix
Status for every row: not verified. Acceptance column repeats approved policy as an assertion; convert to runnable scenarios in repository.

| Test ID | Decision | Issue(s) | Acceptance assertion |
|---|---|---|---|
| AT-001 | B001 Failed subscription payments | #794 | 7-day grace period with payment retries. Retain membership during this period. |
| AT-002 | B002 Account suspension | #799 | Existing billing continues. Allow cancellation through an accessible billing page. |
| AT-003 | B003 Permanent account ban | #798, #799, #807 | Immediately stop recurring billing. Assess refunds individually according to policy and legal obligations. |
| AT-004 | B004 Voluntary account deletion | #799, #807 | Warn about remaining paid access, cancel future billing and allow deletion. Support handles refund requests. |
| AT-005 | B005 Discount stacking | #795, #796 | Only one discount at a time. Apply the most beneficial eligible discount without losing future founding eligibility. |
| AT-006 | B006 Founding membership billing frequency | #795, #796 | Allow monthly or annual subscriptions. Preserve the fixed 12-month benefit window and disclose eligibility for each invoice. |
| AT-007 | B007 Founding member upgrades | #795, #796 | Apply the monetary value of the Plus discount towards Premium. |
| AT-008 | B008 Subscription price increases | #794, #806 | Grandfather existing subscriptions until an explicitly approved migration with appropriate notice. |
| AT-009 | B009 Refund permissions | #797, #798 | Billing-authorised staff can refund up to a configurable threshold; larger refunds require approval. |
| AT-010 | B010 Payment disputes and chargebacks | #798 | Suspend the disputed paid entitlement, stop future renewal and create a billing review case. Do not automatically ban the account. |
| AT-011 | B011 Billing country determination | #791 | Use the declared billing country, validated against available payment-provider country information. Never use GPS or Travel Mode. |
| AT-012 | B012 Changing billing country | #791 | Allow a verified billing country change. Existing subscriptions retain their price until expiry, then require migration to the new regional price. |
| AT-013 | B013 Regional pricing abuse | #791 | Validate billing country against available payment information. Flag material inconsistencies for review rather than automatically banning members. |
| AT-014 | B014 Countries sharing a currency | #791 | Support country-specific prices even when countries share the same currency. |
| AT-015 | B015 Tax-inclusive pricing | #791, #807 | Display tax-inclusive prices wherever supported and appropriate, adding tax separately only where local requirements or conventions warrant it. Always disclose the final total before payment. |
| AT-016 | B016 Tax calculation and compliance | #791, #807 | Use Stripe Tax for web billing, with tax registrations and market-specific obligations reviewed before launch. |
| AT-017 | B017 Exchange-rate provider | #791 | Administrators manually import exchange-rate data. |
| AT-018 | B018 Exchange-rate calculation window | #791 | Use manually approved fixed exchange rates. |
| AT-019 | B019 Regional affordability | #791 | Use exchange rates only, without regional affordability discounts. |
| AT-020 | B020 Minimum viable subscription price | #791 | Configure minimum viable net revenue per tier and provider. Flag prices below this threshold for approval before publication. |
| AT-021 | B021 Pricing review frequency | #791 | Quarterly standard review, monthly for volatile currencies, and flag suggested changes exceeding 10%. |
| AT-022 | B022 Price publication | #791, #806 | Require explicit administrator approval before creating or publishing new provider prices. Preserve previous price versions. |
| AT-023 | B023 Unsupported local currency | #791 | Offer USD as the fallback, with clear currency and conversion-fee disclosure. |
| AT-024 | B024 Market activation | #791, #806 | Separate market availability, currency availability and payment availability. Require explicit approval before enabling paid memberships in each market. |
| AT-025 | B025 Regional pricing overrides | #791 | Allow country, tier, billing interval and provider-specific overrides, with mandatory reasons and version history. |
| AT-026 | B026 Mobile implementation scope | #810, #811 | Design the shared billing architecture now, implement Stripe first, and implement native in-app purchases during Flutter development. |
| AT-027 | B027 Mobile subscription pricing | #792, #810, #811 | Maintain independently configurable provider prices. Initially aim for consistent consumer pricing where commercially viable. |
| AT-028 | B028 Cross-platform membership | #795, #810, #811 | Membership benefits are identical across platforms regardless of where the subscription was purchased. |
| AT-029 | B029 Duplicate recurring subscriptions | #792, #794, #810, #811 | Block additional recurring subscriptions wherever possible. Show the existing subscription provider and management instructions. |
| AT-030 | B030 Changing payment providers | #794, #810, #811 | Cancel renewal with the existing provider, serve out the paid period, then purchase through the new provider. |
| AT-031 | B031 Mobile subscription management | #810, #811 | Show subscription details within Swoovr and provide access to the originating provider's subscription management experience. Use native management capabilities wherever available. |
| AT-032 | B032 Mobile refund requests | #810, #811 | Provide a unified support workflow, but process refunds only through supported provider mechanisms. Refer Apple refund requests to Apple where necessary. |
| AT-033 | B033 Purchase restoration | #810, #811 | Automatically reconcile verified purchases with the member account and provide an explicit Restore Purchases action. |
| AT-034 | B034 Purchase ownership and account linking | #810, #811 | Bind verified purchases to one Swoovr account using provider-supported account identifiers. Block duplicate entitlement claims and refer ownership conflicts to support. |
| AT-035 | B035 Family sharing | #810, #811 | Disable subscription family sharing. Each Swoovr member requires their own entitlement. |
| AT-036 | B036 Mobile promotional discounts | #796, #810, #811 | Use provider-native promotional offers for mobile subscriptions. Keep Stripe discount codes exclusive to web checkout. |
| AT-037 | B037 Founding member discounts on mobile | #796, #810, #811 | Implement equivalent provider-native founding offers where supported. Validate eligibility server-side and never silently extend the benefit window. |
| AT-038 | B038 Internal Swoovr coupons on mobile | #795, #810, #811 | Keep coupons provider-independent. Allow native app redemption only after store-policy validation; otherwise reflect legitimately granted server-side entitlements. |
| AT-039 | B039 Mobile grace periods | #810, #811 | Aim for the approved seven-day grace policy where supported, but honour authoritative provider states and supported durations. |
| AT-040 | B040 Pending and unverified purchases | #792, #810, #811 | Do not grant new paid access until verified. Show a pending payment status and reconcile automatically when the provider confirms. |
| AT-041 | B041 Mobile upgrades and downgrades | #794, #810, #811 | Offer the previously approved upgrade and downgrade choices wherever supported. Disclose provider-specific timing and financial consequences before purchase. |
| AT-042 | B042 Mobile billing country | #810, #811 | Use the originating store's verified storefront and transaction information for mobile pricing. Do not override store prices using GPS or Stripe billing country. |
| AT-043 | B043 Provider catalogue synchronisation | #810, #811 | Maintain provider-specific product mappings and actual published prices. Show discrepancies in Admin and require explicit publication approval. |
| AT-044 | B044 Membership comparison page | #800 | Display all three tiers in a clear comparison, with monthly/annual selection, current membership identification and regional pricing. |
| AT-045 | B045 Membership management navigation | #800 | Create a dedicated Membership and Billing section under the member's account settings, including coupons, invoices and payment management. |
| AT-046 | B046 Annual versus monthly default | #800 | Default to monthly. Clearly display annual savings and allow members to select annual. |
| AT-047 | B047 Upgrade prompts | #800 | Show a contextual explanation of the required membership and an optional upgrade action. No repeated intrusive advertising. |
| AT-048 | B048 Checkout presentation | #792, #800 | Use a dedicated Swoovr page with Stripe Embedded Checkout, a clear order summary and return navigation. |
| AT-049 | B049 Checkout disclosures | #792, #800 | Show tier, currency, taxes, discounts, amount due now, recurring amount, renewal date, cancellation policy and applicable terms. |
| AT-050 | B050 Purchase confirmation | #800, #802 | Show an in-app confirmation, send a transactional email and provide access to the receipt or invoice. |
| AT-051 | B051 Upcoming monthly renewals | #802 | Show the next renewal date in Membership and Billing. Send advance reminders only where required or when the member opts in. |
| AT-052 | B052 Upcoming annual renewals | #802 | Send reminders 30 days and 7 days before renewal, subject to applicable legal requirements. |
| AT-053 | B053 Complimentary entitlement expiry | #802 | Notify the member 7 days and 1 day before expiry. Explain the resulting tier and available membership options. |
| AT-054 | B054 Founding discount expiry | #802 | Notify the member 30 days and 7 days before expiry, showing the future renewal price and cancellation options. |
| AT-055 | B055 Failed payment notifications | #802 | Notify immediately, remind midway through the grace period and notify before expiry. Include a secure payment management action. |
| AT-056 | B056 Cancellation confirmation | #800, #802 | Immediately confirm cancellation in-app and by email. Show the exact access expiry date and offer a restore-renewal action where eligible. |
| AT-057 | B057 Scheduled membership changes | #794, #800 | Show the pending change, effective date and next payment amount. Allow modification or cancellation before it takes effect. |
| AT-058 | B058 Cancellation feedback | #800 | Offer an optional cancellation reason without obstructing or delaying cancellation. |
| AT-059 | B059 Retention offers | #800 | Do not introduce automated retention offers initially. Support may independently offer eligible complimentary access after renewal is disabled. |
| AT-060 | B060 Refund visibility | #798, #802 | Display the refund amount, currency, processing status and associated transaction. Send a confirmation email and explain expected provider processing. |
| AT-061 | B061 Billing history | #800 | Display transactions, renewals, discounts, refunds, payment failures and available downloadable invoices or receipts, including provider identification. |
| AT-062 | B062 Features after membership expiry | #801 | Preserve existing data. Restrict paid functionality and excess-capacity actions until membership is restored or the member voluntarily reduces usage. |
| AT-063 | B063 Paid feature settings after downgrade | #801 | Preserve saved settings where safe, deactivate paid-only functionality and restore eligible settings upon upgrading. Clearly disclose privacy-related changes. |
| AT-064 | B064 Transactional notification preferences | #800, #802 | Keep essential billing, security and legally required transactional notifications independent of marketing preferences. Make optional billing reminders configurable. |
| AT-065 | B065 Cross-device membership updates | #800, #801 | Refresh membership and feature eligibility automatically across active sessions, with server-side enforcement as the authority. |
| AT-066 | B066 Billing administration navigation | #803 | Create a dedicated Billing section containing Overview, Subscriptions, Customers, Transactions, Refunds, Disputes, Regional Pricing, Products, Discounts and Reconciliation. |
| AT-067 | B067 Member account billing tab | #803 | Add a Billing and Entitlements tab to the existing member administration page, with direct access to authorised financial actions. |
| AT-068 | B068 Billing staff roles | #797 | Introduce granular billing permissions and a dedicated Billing role. Grant access independently of ordinary support or moderation roles. |
| AT-069 | B069 Sensitive financial actions | #797 | Require recent authentication for sensitive financial actions, with confirmation and a mandatory reason. |
| AT-070 | B070 Refund approval threshold | #797, #798 | Initially allow authorised staff to refund up to AUD 100 equivalent per operation. Larger refunds and cumulative amounts exceeding the threshold require independent approval. |
| AT-071 | B071 Refund threshold conversion | #797, #798 | Use the recorded provider settlement exchange rate where available, otherwise the approved pricing catalogue exchange rate. Record the conversion used. |
| AT-072 | B072 Refund calculation interface | #797, #798, #803 | Use the previously proposed interactive refund interface with actual payment amount, consumed period, remaining period, suggested refund, permitted override and resulting entitlement. |
| AT-073 | B073 Support ticket association | #797, #798 | Require an associated support case for discretionary refunds and exceptional entitlement adjustments. Integrate with the existing Zammad workflow. |
| AT-074 | B074 Financial action audit history | #797, #798 | Maintain an append-only audit history with actor, timestamp, reason, previous state, resulting state, amount, currency, approval and provider references. |
| AT-075 | B075 Financial dashboard | #803, #804 | Show active subscribers, recurring revenue, gross sales, refunds, fees, taxes, net revenue, failed payments, disputes and complimentary memberships. |
| AT-076 | B076 Revenue reporting currency | #804 | Use AUD as the consolidated reporting currency while retaining every transaction's original currency, conversion rate and settlement amount. |
| AT-077 | B077 Monthly recurring revenue calculation | #804 | Calculate recurring revenue after applicable discounts, excluding tax and complimentary memberships. Normalise annual subscriptions over 12 months and report gross and net measures separately. |
| AT-078 | B078 Financial reporting periods | #804 | Support daily, weekly, monthly, quarterly, annual, Australian financial year and custom date ranges. |
| AT-079 | B079 Accounting exports | #804 | Provide downloadable CSV and JSON exports for transactions, refunds, fees, taxes, payouts and reconciliation records. Defer direct accounting integrations. |
| AT-080 | B080 Payment reconciliation | #805 | Run daily automated reconciliation against provider records and provide an Admin discrepancy queue with manual resolution and audit history. |
| AT-081 | B081 Stripe payout visibility | #805 | Display Stripe payouts, settlement dates, associated transactions, fees, adjustments and payout failures within Swoovr Admin. |
| AT-082 | B082 Subscription search and filtering | #803 | Search by member identifier, email, provider customer ID, subscription ID and transaction ID. Filter by tier, provider, status, currency, country and renewal date. |
| AT-083 | B083 Complimentary membership reporting | #804 | Report complimentary memberships separately, including source, tier, duration, expiry and estimated catalogue value. Never count them as actual revenue. |
| AT-084 | B084 Promotion campaign reporting | #796, #804 | Report campaign redemptions, eligible members, discount value, conversion to paid membership and subsequent retention, keeping internal grants separate from Stripe discounts. |
| AT-085 | B085 Bulk subscription operations | #806 | Disable bulk refunds and bulk cancellations initially. Allow controlled bulk price migrations only through a preview, approval and audited execution workflow. |
| AT-086 | B086 Manual payment records | #806 | Do not allow staff to fabricate paid transactions or mark subscriptions paid manually. Use the independent administrative grant mechanism when appropriate. |
| AT-087 | B087 Payment method visibility | #797, #803 | Display only provider-supplied masked card details, payment method type, expiry and status. Never expose full card details or allow staff to enter card details on a member's behalf. |
| AT-088 | B088 Financial incident controls | #803, #806 | Provide independent emergency controls for new purchases, upgrades, coupon redemption and price publication. Preserve existing valid entitlements and make clear that stopping provider renewals requires separate action. |
| AT-089 | B089 Billing communications history | #802 | Show billing notification history with event type, recipient, delivery status, timestamp and template version. Allow authorised staff to resend eligible communications. |
| AT-090 | B090 Application architecture | #790 | Implement billing as an isolated module within the existing API and solution. Maintain clear domain, application, persistence and provider boundaries without introducing another deployed service. |
| AT-091 | B091 Payment provider abstraction | #790 | Define shared provider contracts for subscriptions, purchases, refunds and reconciliation, with capability flags for provider-specific differences. Implement Stripe first. |
| AT-092 | B092 Billing data storage | #790 | Use the existing PostgreSQL database with dedicated billing tables or schema, foreign keys, unique constraints and transactional integrity. |
| AT-093 | B093 Financial transaction records | #790, #805 | Maintain append-only financial transaction records. Represent refunds, reversals and corrections as separate linked records, with mutable operational projections where needed. |
| AT-094 | B094 Stripe customer creation | #790, #792 | Create customers on first Stripe checkout using persistent creation-operation records, database uniqueness, provider idempotency keys and recovery reconciliation. |
| AT-095 | B095 Financial operation idempotency | #790, #793 | Assign persistent operation IDs and provider idempotency keys to financial mutations. Retry the same operation safely rather than creating a new transaction. |
| AT-096 | B096 Webhook authentication | #790, #793 | Verify provider signatures or signed payloads before processing. Reject unauthenticated events and keep secrets environment-specific. |
| AT-097 | B097 Webhook processing | #790, #793 | Persist verified events into a durable inbox, acknowledge receipt promptly, then process asynchronously with deduplication, retries and failure tracking. |
| AT-098 | B098 Out-of-order webhook events | #790, #793 | Do not assume event delivery order. Use provider versions or timestamps where reliable and retrieve authoritative provider state when necessary. |
| AT-099 | B099 Background job infrastructure | #790, #793 | Use durable PostgreSQL-backed jobs and the existing Swoovr background processing architecture where suitable. Avoid introducing Redis or another infrastructure dependency unnecessarily. |
| AT-100 | B100 Transactional outbox | #790, #793 | Use a transactional outbox or equivalent durable mechanism so committed billing changes cannot silently lose their follow-up actions. |
| AT-101 | B101 Subscription state model | #790, #794 | Maintain independent provider subscription state, normalised billing state, renewal intent, paid-through date and effective entitlement state. |
| AT-102 | B102 Entitlement enforcement | #795, #801 | Extend the existing server-side entitlement engine. Derive the highest eligible valid tier and enforce feature access in the API, not just the UI. |
| AT-103 | B103 Entitlement caching | #795, #801 | Use locally verified entitlement records with short-lived caching and invalidation on membership changes. Never depend on a live provider request for ordinary feature access. |
| AT-104 | B104 Provider outages | #793, #805 | Preserve previously verified valid entitlements. Disable or queue affected financial operations safely and reconcile after recovery. Do not invent new paid entitlements. |
| AT-105 | B105 Concurrent membership operations | #790 | Serialise incompatible financial and entitlement operations per account using database concurrency controls and persistent operation states. |
| AT-106 | B106 Subscription scheduling | #794 | Use provider-native subscription scheduling wherever supported. Maintain local scheduled-change records for visibility, verification and reconciliation. |
| AT-107 | B107 Deferred paid membership after a complimentary grant | #794 | Use supported provider scheduling with explicit consent, securely collected payment details and a disclosed future charge date. If unavailable, offer a reminder rather than an unverified automatic charge. |
| AT-108 | B108 Cancellation and refund orchestration | #798 | Track cancellation and refund as separate steps within one persistent administrative operation. Handle partial failures explicitly, reconcile provider state and prevent duplicate refunds. |
| AT-109 | B109 Stripe monetary amounts | #790 | Store financial amounts as integer provider-compatible minor units with currency codes. Use decimal arithmetic for calculations and explicit currency metadata for conversions. |
| AT-110 | B110 Pricing catalogue validation | #791 | Validate against a versioned JSON Schema plus server-side semantic checks. Reject invalid currency representations, duplicate mappings, inconsistent amounts and unsupported provider configurations. |
| AT-111 | B111 Pricing import and publication | #791 | Use immutable catalogue versions, draft imports, change previews and staged provider synchronisation. Activate prices only after required provider operations have succeeded. |
| AT-112 | B112 Secrets and credentials | #790 | Use the existing environment-specific secret management approach. Keep credentials outside source code, restrict permissions and support rotation without exposing secrets in Admin. |
| AT-113 | B113 Environment isolation | #790 | Use separate provider environments, credentials, webhook endpoints, product mappings and customer identifiers. Prevent test operations against production. |
| AT-114 | B114 Payment data and PCI scope | #792 | Use Stripe-hosted secure payment components. Never transmit or store full card numbers or CVVs through Swoovr services. Validate applicable PCI obligations before launch. |
| AT-115 | B115 Financial data retention | #799, #807 | Retain required financial records under a separate approved retention policy, initially targeting the applicable seven-year requirements. Minimise or pseudonymise associated member information where legally permitted. |
| AT-116 | B116 Account deletion orchestration | #799 | Persist cancellation and deletion operations. Ensure Stripe renewal is disabled before final account removal, retry failed cancellation operations and clearly explain provider-managed mobile cancellation requirements. |
| AT-117 | B117 API and authorisation boundaries | #790, #797 | Maintain separate member and staff API contracts. Enforce account ownership, granular billing permissions, recent authentication and approval requirements server-side. |
| AT-118 | B118 Operational observability | #793, #805 | Introduce structured logs, correlation IDs, metrics and alerts for failed operations, webhook backlog, reconciliation discrepancies and provider connectivity. Redact financial and personal secrets. |
| AT-119 | B119 Provider API versioning | #793 | Pin supported provider API and SDK versions, version webhook contracts where applicable and require regression testing before upgrades. |
| AT-120 | B120 Implementation sequencing | #790, #789 | Implement incrementally: billing foundation, regional pricing, Stripe integration, membership lifecycle, Admin operations, reporting and production readiness. |
| AT-121 | B121 Existing functionality preservation | #789, #808 | Require regression tests for existing functionality before extending it. Preserve existing data, behaviour and approved decisions unless explicitly superseded. |
| AT-122 | B122 Database migrations | #790 | Use incremental, reviewed migrations with backup, upgrade testing and rollback or forward-recovery procedures. Avoid destructive changes wherever possible. |
| AT-123 | B123 Stripe account approval | #792, #807 | Require documented Stripe approval or confirmation covering Swoovr's actual dating and social-discovery functionality before enabling live payments. |
| AT-124 | B124 Local development | #790, #808 | Use deterministic provider test doubles for automated tests and Stripe test-mode integration for realistic development workflows. |
| AT-125 | B125 UAT financial environment | #792, #808 | Use isolated Stripe test-mode or sandbox resources, realistic products, test customers, webhooks, test payment methods and accelerated subscription lifecycle testing. |
| AT-126 | B126 Initial billing market | #791, #809 | Import and validate the entire catalogue, but enable production billing only for approved Australian markets initially. |
| AT-127 | B127 Production billing activation | #792, #806, #809 | Deploy billing disabled behind server-side feature flags. Require explicit owner approval and completed readiness checks before accepting real payments. |
| AT-128 | B128 Founding membership migration | #789, #795 | Validate and preserve every existing founding flag, allocation, entitlement start, expiry and discount window. Do not restart or silently extend benefits during migration. |
| AT-129 | B129 Existing complimentary grants | #789, #795 | Preserve all valid existing entitlements. Apply the new recurring-billing compatibility rules when members attempt future purchases or grants. |
| AT-130 | B130 Membership availability during beta | #809 | Keep paid checkout disabled during beta until explicitly approved. Continue permitted internal grants and founding benefits independently. |
| AT-131 | B131 Automated test coverage | #808 | Require comprehensive unit, integration, contract, database concurrency and end-to-end tests for critical billing behaviour. Measure scenario coverage rather than relying solely on a global percentage. |
| AT-132 | B132 Financial calculation testing | #808 | Require deterministic tests across all configured currencies, including zero-decimal currencies, special Stripe representations, rounding boundaries, leap years, discounts and tax scenarios. |
| AT-133 | B133 Subscription lifecycle testing | #794, #808 | Require end-to-end testing of every approved lifecycle transition, including immediate and scheduled changes, grace periods, refunds and deferred subscriptions. |
| AT-134 | B134 Financial failure testing | #793, #798, #808 | Inject failures and test duplicate requests, duplicate and out-of-order webhooks, concurrent actions, database failures, provider outages and partial refund/cancellation operations. |
| AT-135 | B135 Entitlement compatibility testing | #795, #808 | Require a complete entitlement conflict matrix covering paid, complimentary, cancelled, expired, disputed and grace-period states. |
| AT-136 | B136 Security and permission testing | #797, #808 | Require negative permission tests, cross-account access tests, recent-authentication checks, refund approval tests, webhook forgery tests and secret-leakage checks. |
| AT-137 | B137 Member UI acceptance testing | #800, #808 | Require automated browser tests and manual acceptance for membership comparison, embedded checkout, cancellation, upgrade previews, coupons, billing history and accessibility. |
| AT-138 | B138 Admin UI acceptance testing | #808 | Require end-to-end Admin workflows for subscriptions, refunds, independent approvals, pricing imports, discounts, reporting, reconciliation and emergency controls. |
| AT-139 | B139 Tax and consumer compliance | #799, #807 | Require documented legal and accounting review of applicable billing policies, tax configuration, consumer disclosures and financial retention before production payments. |
| AT-140 | B140 Terms and privacy documentation | #799, #807 | Update applicable terms, privacy notices, subscription conditions, refund policies and support documentation. Follow the existing legal approval and policy-versioning workflow. |
| AT-141 | B141 Controlled live payment testing | #809 | After approval, permit a small owner-authorised live verification involving designated test participants, controlled transactions, refunds, invoices and settlement reconciliation. |
| AT-142 | B142 Progressive production rollout | #809 | Enable billing initially for designated accounts, then an explicitly approved pilot cohort, and finally all eligible members after successful acceptance. |
| AT-143 | B143 Rollback and incident recovery | #806, #809 | Disable affected financial operations through feature flags while preserving cancellation, existing entitlements and financial records. Reconcile completed provider actions instead of attempting blind database rollback. |
| AT-144 | B144 Release evidence | #789, #808, #809 | Require a traceable decision-to-implementation-to-test matrix, with PR references, test results, UAT evidence, known limitations and outstanding blockers. |
| AT-145 | B145 Pull request review | #789, #808, #809 | Use focused pull requests, run CI and request Codex review on each PR. Resolve findings, rerun reviews and leave final approval to the owner. |
| AT-146 | B146 Production go-live authority | #809 | Require explicit owner approval after all mandatory readiness gates are satisfied. Implementation approval, PR merge and UAT approval do not themselves authorise live billing. |
| AT-147 | B147 Mobile production readiness | #810, #811 | Create separate deferred implementation workstreams and release gates for Apple and Google, including store-policy checks, native purchase tests and provider reconciliation. |

## Evidence record template
Decision / test ID; issue; PR/commit; environment; command; expected; observed; result (pass/fail/blocked/not run); evidence link; reviewer; limitation; recovery notes. Do not mark pass without actual evidence.
