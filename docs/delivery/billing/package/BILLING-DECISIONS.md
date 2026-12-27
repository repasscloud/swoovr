# Billing decision register

Owner approvals: 1 December 2026. The numbered policies below consolidate the seven submitted selections (recommendation markers omitted). These identifiers are package-local; reconcile with canonical repository decision numbering, not replacements for D-numbers.

## Round 1 — Subscription lifecycle and financial policies

### B001 — Failed subscription payments

7-day grace period with payment retries. Retain membership during this period.

### B002 — Account suspension

Existing billing continues. Allow cancellation through an accessible billing page.

### B003 — Permanent account ban

Immediately stop recurring billing. Assess refunds individually according to policy and legal obligations.

### B004 — Voluntary account deletion

Warn about remaining paid access, cancel future billing and allow deletion. Support handles refund requests.

### B005 — Discount stacking

Only one discount at a time. Apply the most beneficial eligible discount without losing future founding eligibility.

### B006 — Founding membership billing frequency

Allow monthly or annual subscriptions. Preserve the fixed 12-month benefit window and disclose eligibility for each invoice.

### B007 — Founding member upgrades

Apply the monetary value of the Plus discount towards Premium.

### B008 — Subscription price increases

Grandfather existing subscriptions until an explicitly approved migration with appropriate notice.

### B009 — Refund permissions

Billing-authorised staff can refund up to a configurable threshold; larger refunds require approval.

### B010 — Payment disputes and chargebacks

Suspend the disputed paid entitlement, stop future renewal and create a billing review case. Do not automatically ban the account.

## Round 2 — Regional pricing, taxation and billing country

### B011 — Billing country determination

Use the declared billing country, validated against available payment-provider country information. Never use GPS or Travel Mode.

### B012 — Changing billing country

Allow a verified billing country change. Existing subscriptions retain their price until expiry, then require migration to the new regional price.

### B013 — Regional pricing abuse

Validate billing country against available payment information. Flag material inconsistencies for review rather than automatically banning members.

### B014 — Countries sharing a currency

Support country-specific prices even when countries share the same currency.

### B015 — Tax-inclusive pricing

Display tax-inclusive prices wherever supported and appropriate, adding tax separately only where local requirements or conventions warrant it. Always disclose the final total before payment.

### B016 — Tax calculation and compliance

Use Stripe Tax for web billing, with tax registrations and market-specific obligations reviewed before launch.

### B017 — Exchange-rate provider

Administrators manually import exchange-rate data.

### B018 — Exchange-rate calculation window

Use manually approved fixed exchange rates.

### B019 — Regional affordability

Use exchange rates only, without regional affordability discounts.

### B020 — Minimum viable subscription price

Configure minimum viable net revenue per tier and provider. Flag prices below this threshold for approval before publication.

### B021 — Pricing review frequency

Quarterly standard review, monthly for volatile currencies, and flag suggested changes exceeding 10%.

### B022 — Price publication

Require explicit administrator approval before creating or publishing new provider prices. Preserve previous price versions.

### B023 — Unsupported local currency

Offer USD as the fallback, with clear currency and conversion-fee disclosure.

### B024 — Market activation

Separate market availability, currency availability and payment availability. Require explicit approval before enabling paid memberships in each market.

### B025 — Regional pricing overrides

Allow country, tier, billing interval and provider-specific overrides, with mandatory reasons and version history.

**Owner clarification:** Import the previously generated JSON as the market pricing catalogue; prices change only through approved updates. Prefer stable prices for long periods, normally annual changes; quarterly Admin review reminder. No daily FX or automated affordability engine. Historical illustrative catalogue amounts may be retained as submitted but require explicit publication approval.

## Round 3 — Apple and Google in-app purchases

### B026 — Mobile implementation scope

Design the shared billing architecture now, implement Stripe first, and implement native in-app purchases during Flutter development.

### B027 — Mobile subscription pricing

Maintain independently configurable provider prices. Initially aim for consistent consumer pricing where commercially viable.

### B028 — Cross-platform membership

Membership benefits are identical across platforms regardless of where the subscription was purchased.

### B029 — Duplicate recurring subscriptions

Block additional recurring subscriptions wherever possible. Show the existing subscription provider and management instructions.

### B030 — Changing payment providers

Cancel renewal with the existing provider, serve out the paid period, then purchase through the new provider.

### B031 — Mobile subscription management

Show subscription details within Swoovr and provide access to the originating provider's subscription management experience. Use native management capabilities wherever available.

### B032 — Mobile refund requests

Provide a unified support workflow, but process refunds only through supported provider mechanisms. Refer Apple refund requests to Apple where necessary.

### B033 — Purchase restoration

Automatically reconcile verified purchases with the member account and provide an explicit Restore Purchases action.

### B034 — Purchase ownership and account linking

Bind verified purchases to one Swoovr account using provider-supported account identifiers. Block duplicate entitlement claims and refer ownership conflicts to support.

### B035 — Family sharing

Disable subscription family sharing. Each Swoovr member requires their own entitlement.

### B036 — Mobile promotional discounts

Use provider-native promotional offers for mobile subscriptions. Keep Stripe discount codes exclusive to web checkout.

### B037 — Founding member discounts on mobile

Implement equivalent provider-native founding offers where supported. Validate eligibility server-side and never silently extend the benefit window.

### B038 — Internal Swoovr coupons on mobile

Keep coupons provider-independent. Allow native app redemption only after store-policy validation; otherwise reflect legitimately granted server-side entitlements.

### B039 — Mobile grace periods

Aim for the approved seven-day grace policy where supported, but honour authoritative provider states and supported durations.

### B040 — Pending and unverified purchases

Do not grant new paid access until verified. Show a pending payment status and reconcile automatically when the provider confirms.

### B041 — Mobile upgrades and downgrades

Offer the previously approved upgrade and downgrade choices wherever supported. Disclose provider-specific timing and financial consequences before purchase.

### B042 — Mobile billing country

Use the originating store's verified storefront and transaction information for mobile pricing. Do not override store prices using GPS or Stripe billing country.

### B043 — Provider catalogue synchronisation

Maintain provider-specific product mappings and actual published prices. Show discrepancies in Admin and require explicit publication approval.

## Round 4 — Member experience and billing notifications

### B044 — Membership comparison page

Display all three tiers in a clear comparison, with monthly/annual selection, current membership identification and regional pricing.

### B045 — Membership management navigation

Create a dedicated Membership and Billing section under the member's account settings, including coupons, invoices and payment management.

### B046 — Annual versus monthly default

Default to monthly. Clearly display annual savings and allow members to select annual.

### B047 — Upgrade prompts

Show a contextual explanation of the required membership and an optional upgrade action. No repeated intrusive advertising.

### B048 — Checkout presentation

Use a dedicated Swoovr page with Stripe Embedded Checkout, a clear order summary and return navigation.

### B049 — Checkout disclosures

Show tier, currency, taxes, discounts, amount due now, recurring amount, renewal date, cancellation policy and applicable terms.

### B050 — Purchase confirmation

Show an in-app confirmation, send a transactional email and provide access to the receipt or invoice.

### B051 — Upcoming monthly renewals

Show the next renewal date in Membership and Billing. Send advance reminders only where required or when the member opts in.

### B052 — Upcoming annual renewals

Send reminders 30 days and 7 days before renewal, subject to applicable legal requirements.

### B053 — Complimentary entitlement expiry

Notify the member 7 days and 1 day before expiry. Explain the resulting tier and available membership options.

### B054 — Founding discount expiry

Notify the member 30 days and 7 days before expiry, showing the future renewal price and cancellation options.

### B055 — Failed payment notifications

Notify immediately, remind midway through the grace period and notify before expiry. Include a secure payment management action.

### B056 — Cancellation confirmation

Immediately confirm cancellation in-app and by email. Show the exact access expiry date and offer a restore-renewal action where eligible.

### B057 — Scheduled membership changes

Show the pending change, effective date and next payment amount. Allow modification or cancellation before it takes effect.

### B058 — Cancellation feedback

Offer an optional cancellation reason without obstructing or delaying cancellation.

### B059 — Retention offers

Do not introduce automated retention offers initially. Support may independently offer eligible complimentary access after renewal is disabled.

### B060 — Refund visibility

Display the refund amount, currency, processing status and associated transaction. Send a confirmation email and explain expected provider processing.

### B061 — Billing history

Display transactions, renewals, discounts, refunds, payment failures and available downloadable invoices or receipts, including provider identification.

### B062 — Features after membership expiry

Preserve existing data. Restrict paid functionality and excess-capacity actions until membership is restored or the member voluntarily reduces usage.

### B063 — Paid feature settings after downgrade

Preserve saved settings where safe, deactivate paid-only functionality and restore eligible settings upon upgrading. Clearly disclose privacy-related changes.

### B064 — Transactional notification preferences

Keep essential billing, security and legally required transactional notifications independent of marketing preferences. Make optional billing reminders configurable.

### B065 — Cross-device membership updates

Refresh membership and feature eligibility automatically across active sessions, with server-side enforcement as the authority.

## Round 5 — Administration, permissions and financial reporting

### B066 — Billing administration navigation

Create a dedicated Billing section containing Overview, Subscriptions, Customers, Transactions, Refunds, Disputes, Regional Pricing, Products, Discounts and Reconciliation.

### B067 — Member account billing tab

Add a Billing and Entitlements tab to the existing member administration page, with direct access to authorised financial actions.

### B068 — Billing staff roles

Introduce granular billing permissions and a dedicated Billing role. Grant access independently of ordinary support or moderation roles.

### B069 — Sensitive financial actions

Require recent authentication for sensitive financial actions, with confirmation and a mandatory reason.

### B070 — Refund approval threshold

Initially allow authorised staff to refund up to AUD 100 equivalent per operation. Larger refunds and cumulative amounts exceeding the threshold require independent approval.

### B071 — Refund threshold conversion

Use the recorded provider settlement exchange rate where available, otherwise the approved pricing catalogue exchange rate. Record the conversion used.

### B072 — Refund calculation interface

Use the previously proposed interactive refund interface with actual payment amount, consumed period, remaining period, suggested refund, permitted override and resulting entitlement.

### B073 — Support ticket association

Require an associated support case for discretionary refunds and exceptional entitlement adjustments. Integrate with the existing Zammad workflow.

### B074 — Financial action audit history

Maintain an append-only audit history with actor, timestamp, reason, previous state, resulting state, amount, currency, approval and provider references.

### B075 — Financial dashboard

Show active subscribers, recurring revenue, gross sales, refunds, fees, taxes, net revenue, failed payments, disputes and complimentary memberships.

### B076 — Revenue reporting currency

Use AUD as the consolidated reporting currency while retaining every transaction's original currency, conversion rate and settlement amount.

### B077 — Monthly recurring revenue calculation

Calculate recurring revenue after applicable discounts, excluding tax and complimentary memberships. Normalise annual subscriptions over 12 months and report gross and net measures separately.

### B078 — Financial reporting periods

Support daily, weekly, monthly, quarterly, annual, Australian financial year and custom date ranges.

### B079 — Accounting exports

Provide downloadable CSV and JSON exports for transactions, refunds, fees, taxes, payouts and reconciliation records. Defer direct accounting integrations.

### B080 — Payment reconciliation

Run daily automated reconciliation against provider records and provide an Admin discrepancy queue with manual resolution and audit history.

### B081 — Stripe payout visibility

Display Stripe payouts, settlement dates, associated transactions, fees, adjustments and payout failures within Swoovr Admin.

### B082 — Subscription search and filtering

Search by member identifier, email, provider customer ID, subscription ID and transaction ID. Filter by tier, provider, status, currency, country and renewal date.

### B083 — Complimentary membership reporting

Report complimentary memberships separately, including source, tier, duration, expiry and estimated catalogue value. Never count them as actual revenue.

### B084 — Promotion campaign reporting

Report campaign redemptions, eligible members, discount value, conversion to paid membership and subsequent retention, keeping internal grants separate from Stripe discounts.

### B085 — Bulk subscription operations

Disable bulk refunds and bulk cancellations initially. Allow controlled bulk price migrations only through a preview, approval and audited execution workflow.

### B086 — Manual payment records

Do not allow staff to fabricate paid transactions or mark subscriptions paid manually. Use the independent administrative grant mechanism when appropriate.

### B087 — Payment method visibility

Display only provider-supplied masked card details, payment method type, expiry and status. Never expose full card details or allow staff to enter card details on a member's behalf.

### B088 — Financial incident controls

Provide independent emergency controls for new purchases, upgrades, coupon redemption and price publication. Preserve existing valid entitlements and make clear that stopping provider renewals requires separate action.

### B089 — Billing communications history

Show billing notification history with event type, recipient, delivery status, timestamp and template version. Allow authorised staff to resend eligible communications.

## Round 6 — Technical architecture, reliability and security

### B090 — Application architecture

Implement billing as an isolated module within the existing API and solution. Maintain clear domain, application, persistence and provider boundaries without introducing another deployed service.

### B091 — Payment provider abstraction

Define shared provider contracts for subscriptions, purchases, refunds and reconciliation, with capability flags for provider-specific differences. Implement Stripe first.

### B092 — Billing data storage

Use the existing PostgreSQL database with dedicated billing tables or schema, foreign keys, unique constraints and transactional integrity.

### B093 — Financial transaction records

Maintain append-only financial transaction records. Represent refunds, reversals and corrections as separate linked records, with mutable operational projections where needed.

### B094 — Stripe customer creation

Create customers on first Stripe checkout using persistent creation-operation records, database uniqueness, provider idempotency keys and recovery reconciliation.

### B095 — Financial operation idempotency

Assign persistent operation IDs and provider idempotency keys to financial mutations. Retry the same operation safely rather than creating a new transaction.

### B096 — Webhook authentication

Verify provider signatures or signed payloads before processing. Reject unauthenticated events and keep secrets environment-specific.

### B097 — Webhook processing

Persist verified events into a durable inbox, acknowledge receipt promptly, then process asynchronously with deduplication, retries and failure tracking.

### B098 — Out-of-order webhook events

Do not assume event delivery order. Use provider versions or timestamps where reliable and retrieve authoritative provider state when necessary.

### B099 — Background job infrastructure

Use durable PostgreSQL-backed jobs and the existing Swoovr background processing architecture where suitable. Avoid introducing Redis or another infrastructure dependency unnecessarily.

### B100 — Transactional outbox

Use a transactional outbox or equivalent durable mechanism so committed billing changes cannot silently lose their follow-up actions.

### B101 — Subscription state model

Maintain independent provider subscription state, normalised billing state, renewal intent, paid-through date and effective entitlement state.

### B102 — Entitlement enforcement

Extend the existing server-side entitlement engine. Derive the highest eligible valid tier and enforce feature access in the API, not just the UI.

### B103 — Entitlement caching

Use locally verified entitlement records with short-lived caching and invalidation on membership changes. Never depend on a live provider request for ordinary feature access.

### B104 — Provider outages

Preserve previously verified valid entitlements. Disable or queue affected financial operations safely and reconcile after recovery. Do not invent new paid entitlements.

### B105 — Concurrent membership operations

Serialise incompatible financial and entitlement operations per account using database concurrency controls and persistent operation states.

### B106 — Subscription scheduling

Use provider-native subscription scheduling wherever supported. Maintain local scheduled-change records for visibility, verification and reconciliation.

### B107 — Deferred paid membership after a complimentary grant

Use supported provider scheduling with explicit consent, securely collected payment details and a disclosed future charge date. If unavailable, offer a reminder rather than an unverified automatic charge.

### B108 — Cancellation and refund orchestration

Track cancellation and refund as separate steps within one persistent administrative operation. Handle partial failures explicitly, reconcile provider state and prevent duplicate refunds.

### B109 — Stripe monetary amounts

Store financial amounts as integer provider-compatible minor units with currency codes. Use decimal arithmetic for calculations and explicit currency metadata for conversions.

### B110 — Pricing catalogue validation

Validate against a versioned JSON Schema plus server-side semantic checks. Reject invalid currency representations, duplicate mappings, inconsistent amounts and unsupported provider configurations.

### B111 — Pricing import and publication

Use immutable catalogue versions, draft imports, change previews and staged provider synchronisation. Activate prices only after required provider operations have succeeded.

### B112 — Secrets and credentials

Use the existing environment-specific secret management approach. Keep credentials outside source code, restrict permissions and support rotation without exposing secrets in Admin.

### B113 — Environment isolation

Use separate provider environments, credentials, webhook endpoints, product mappings and customer identifiers. Prevent test operations against production.

### B114 — Payment data and PCI scope

Use Stripe-hosted secure payment components. Never transmit or store full card numbers or CVVs through Swoovr services. Validate applicable PCI obligations before launch.

### B115 — Financial data retention

Retain required financial records under a separate approved retention policy, initially targeting the applicable seven-year requirements. Minimise or pseudonymise associated member information where legally permitted.

### B116 — Account deletion orchestration

Persist cancellation and deletion operations. Ensure Stripe renewal is disabled before final account removal, retry failed cancellation operations and clearly explain provider-managed mobile cancellation requirements.

### B117 — API and authorisation boundaries

Maintain separate member and staff API contracts. Enforce account ownership, granular billing permissions, recent authentication and approval requirements server-side.

### B118 — Operational observability

Introduce structured logs, correlation IDs, metrics and alerts for failed operations, webhook backlog, reconciliation discrepancies and provider connectivity. Redact financial and personal secrets.

### B119 — Provider API versioning

Pin supported provider API and SDK versions, version webhook contracts where applicable and require regression testing before upgrades.

## Round 7 — Testing, rollout and production readiness

### B120 — Implementation sequencing

Implement incrementally: billing foundation, regional pricing, Stripe integration, membership lifecycle, Admin operations, reporting and production readiness.

### B121 — Existing functionality preservation

Require regression tests for existing functionality before extending it. Preserve existing data, behaviour and approved decisions unless explicitly superseded.

### B122 — Database migrations

Use incremental, reviewed migrations with backup, upgrade testing and rollback or forward-recovery procedures. Avoid destructive changes wherever possible.

### B123 — Stripe account approval

Require documented Stripe approval or confirmation covering Swoovr's actual dating and social-discovery functionality before enabling live payments.

### B124 — Local development

Use deterministic provider test doubles for automated tests and Stripe test-mode integration for realistic development workflows.

### B125 — UAT financial environment

Use isolated Stripe test-mode or sandbox resources, realistic products, test customers, webhooks, test payment methods and accelerated subscription lifecycle testing.

### B126 — Initial billing market

Import and validate the entire catalogue, but enable production billing only for approved Australian markets initially.

### B127 — Production billing activation

Deploy billing disabled behind server-side feature flags. Require explicit owner approval and completed readiness checks before accepting real payments.

### B128 — Founding membership migration

Validate and preserve every existing founding flag, allocation, entitlement start, expiry and discount window. Do not restart or silently extend benefits during migration.

### B129 — Existing complimentary grants

Preserve all valid existing entitlements. Apply the new recurring-billing compatibility rules when members attempt future purchases or grants.

### B130 — Membership availability during beta

Keep paid checkout disabled during beta until explicitly approved. Continue permitted internal grants and founding benefits independently.

### B131 — Automated test coverage

Require comprehensive unit, integration, contract, database concurrency and end-to-end tests for critical billing behaviour. Measure scenario coverage rather than relying solely on a global percentage.

### B132 — Financial calculation testing

Require deterministic tests across all configured currencies, including zero-decimal currencies, special Stripe representations, rounding boundaries, leap years, discounts and tax scenarios.

### B133 — Subscription lifecycle testing

Require end-to-end testing of every approved lifecycle transition, including immediate and scheduled changes, grace periods, refunds and deferred subscriptions.

### B134 — Financial failure testing

Inject failures and test duplicate requests, duplicate and out-of-order webhooks, concurrent actions, database failures, provider outages and partial refund/cancellation operations.

### B135 — Entitlement compatibility testing

Require a complete entitlement conflict matrix covering paid, complimentary, cancelled, expired, disputed and grace-period states.

### B136 — Security and permission testing

Require negative permission tests, cross-account access tests, recent-authentication checks, refund approval tests, webhook forgery tests and secret-leakage checks.

### B137 — Member UI acceptance testing

Require automated browser tests and manual acceptance for membership comparison, embedded checkout, cancellation, upgrade previews, coupons, billing history and accessibility.

### B138 — Admin UI acceptance testing

Require end-to-end Admin workflows for subscriptions, refunds, independent approvals, pricing imports, discounts, reporting, reconciliation and emergency controls.

### B139 — Tax and consumer compliance

Require documented legal and accounting review of applicable billing policies, tax configuration, consumer disclosures and financial retention before production payments.

### B140 — Terms and privacy documentation

Update applicable terms, privacy notices, subscription conditions, refund policies and support documentation. Follow the existing legal approval and policy-versioning workflow.

### B141 — Controlled live payment testing

After approval, permit a small owner-authorised live verification involving designated test participants, controlled transactions, refunds, invoices and settlement reconciliation.

### B142 — Progressive production rollout

Enable billing initially for designated accounts, then an explicitly approved pilot cohort, and finally all eligible members after successful acceptance.

### B143 — Rollback and incident recovery

Disable affected financial operations through feature flags while preserving cancellation, existing entitlements and financial records. Reconcile completed provider actions instead of attempting blind database rollback.

### B144 — Release evidence

Require a traceable decision-to-implementation-to-test matrix, with PR references, test results, UAT evidence, known limitations and outstanding blockers.

### B145 — Pull request review

Use focused pull requests, run CI and request Codex review on each PR. Resolve findings, rerun reviews and leave final approval to the owner.

### B146 — Production go-live authority

Require explicit owner approval after all mandatory readiness gates are satisfied. Implementation approval, PR merge and UAT approval do not themselves authorise live billing.

### B147 — Mobile production readiness

Create separate deferred implementation workstreams and release gates for Apple and Google, including store-policy checks, native purchase tests and provider reconciliation.

## Foundational decisions preceding Round 1
- Free, Plus AUD 7.99/month or 79.99/year; Premium AUD 14.99/month or 149.99/year (D63 baseline). Monthly and annual only for new offers; free checkout disabled in beta. Safety and verification remain free.
- 1,000 founding allocations; permanent founding flag/badge independent of payment; three months complimentary Plus, then 50% off Plus eligibility for 12 months. Existing same-email restoration coupon workflow remains independent of financial identity.
- Existing internal coupons and administrative grants remain separate from Stripe discounts and promotion codes. Internal grants prohibited during active recurring billing or retries; allowed after cancellation while paid period remains. Highest eligible valid entitlement wins. A higher complimentary tier can overlap a lower paid tier after renewal disabled; when grant expires, recalculate remaining valid access.
- Starting paid membership during a grant: same-tier start deferred where supported; higher paid tier may begin immediately only with explicit resolution/end of grant; otherwise remind at expiry. Do not restore recurring renewal while incompatible grant remains. No automatic charge without explicit consent.
- One Stripe customer per member/environment, created on first checkout; no email-based financial identity restoration. Member can cancel within Swoovr and manage payment details/invoices via Stripe portal. Stripe Embedded Checkout initially; Elements future option. Mobile native IAP later.
- Normal cancellation retains paid period and disables renewal without automatic refund. Support-managed early termination/refund monthly or annual: calculate unused portion from actual paid amount; refund and immediately end paid access, recompute other entitlements. Separate refund-only from termination. Immediate upgrades prorated, effective after verified payment; scheduled upgrades/downgrades next actual billing cycle (annual means annual renewal). Frequency changes may alter billing anchor; preview explicitly.
- Stripe discounts administered through Swoovr Admin; percentage offers can apply to monthly or annual, duration separate from interval. No stacking; most beneficial eligible offer. Staff routine operations in Admin; provider dashboard remains available for exceptional account/compliance work.
- Design references are guidelines, not binding visual decisions. Preserve existing design system.
