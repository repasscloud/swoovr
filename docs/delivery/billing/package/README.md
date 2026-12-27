# Swoovr consolidated billing implementation package
1 December 2026 | Epic [#788](https://github.com/repasscloud/swoovr/issues/788) | Owner-approved planning; live billing not authorised.

## Reading order
1. BILLING-DECISIONS.md — all 147 numbered approvals plus foundational rules (authoritative within package).
2. BILLING-SPECIFICATION.md — functional scope.
3. BILLING-IMPLEMENTATION-PLAN.md — 23 workstreams and dependency map.
4. BILLING-ARCHITECTURE.md, BILLING-API.md, BILLING-ENTITLEMENT-MATRIX.md, BILLING-FINANCIAL-FORMULAS.md, BILLING-SECURITY.md — implementation guidance and constraints.
5. BILLING-MEMBER-UI.md, BILLING-ADMIN-UI.md, BILLING-NOTIFICATIONS.md — member/staff experience.
6. BILLING-ACCEPTANCE-TESTS.md — 147 decision-level traceability rows and cross-cutting scenarios.
7. BILLING-RELEASE-READINESS.md, BILLING-MOBILE-DEFERRED.md — compliance and activation gates.
8. CLAUDE-IMPLEMENTATION-PROMPT.md — paste into Claude Code Plan Mode.

## Source priority and limitations
Derived from the seven approved decision rounds and foundational discussion, and the issue creation results #788–#811. Not a fresh repository/code or provider-policy audit. Exact proposed routes/schema and UI layouts are non-binding. Reconcile repository D-numbers; B identifiers are local to this package. Existing #259/D343 automatic annual/quarterly deletion refund terms conflict with later approved support-managed policy; legal/owner resolution required before changing published terms. Tests are specifications, not execution evidence. No live activation authorised.

## Pricing inputs
Original four pricing artefacts included unchanged under `pricing-inputs/`. They contain illustrative exchange rates and affordability multipliers from the earlier model. Round 2 supersedes automated affordability/FX calculations: final imported values authoritative after review/approval, future default multiplier 1.00, no automatic publication. Preserve historical input files; extend schema compatibly for country/provider overrides. Do not treat historical illustrative prices as production-approved.

## UI prototypes
Three existing HTML examples are linked in UI documents and available on [documentation branch](https://github.com/repasscloud/swoovr/tree/docs/billing-ui-guidelines-788/docs/design/billing-guidelines). These are non-binding, fictional-data examples, not hard decisions or verified production implementations. They are linked rather than bundled here; original pricing HTML is included locally.
