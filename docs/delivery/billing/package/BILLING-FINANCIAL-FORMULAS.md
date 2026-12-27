# Financial calculations
Use decimal arithmetic and integer provider-compatible minor units; explicit currency metadata and rounding. Actual provider invoice preview and verified transaction records override estimates. Validate all currencies including zero-decimal and special provider representations.

## Catalogue
Legacy offline model: raw = base AUD × fixed exchange rate × affordability multiplier. Future default multiplier = 1.00; no automatic affordability service. Imported final prices authoritative, never recalculate on runtime FX. Preserve AUD annual overrides. Nearest rounding with increment I and offset O: R(x)=round((x+O)/I)×I−O; positive midpoint ties upward in legacy calculator. Validate positive paid prices, annual saving = 1−annual/(12×monthly). Legacy artefacts retain illustrative rates/multipliers; explicit review before publication.

## Proration and refunds
Illustrative same-interval upgrade estimate = (new−old) × remaining duration / total duration. Example Plus→Premium half-month: AUD 3.50 before adjustments. Provider preview controls actual credit, tax, discount, anchor changes and amount due. Upgrade only after verified payment.

Suggested unused-period refund = eligible actual payment × remaining duration / total duration; clamp to [0, remaining refundable balance], account for prior refunds, credits, tax and discounts. Use actual period timestamps (leap years and partial days), not fixed 30/365 assumptions. AUD149.99 × 275/365 = AUD113.01 rounded, independent approval required. Refund original currency/method; no over-refund; override with reason and approval. Refund-only distinct from termination. Exact eligible tax/credit handling and partial failure entitlement timing must be validated.

## Founding discounts
50% of eligible Plus price as monetary discount toward Premium, not 50% of Premium. No stacking: choose most beneficial eligible discount, preserve future founder eligibility. Fixed 12-month eligibility window; annual invoice spanning boundary and interval changes require validated policy/provider handling; do not silently extend benefit.

## Reporting
MRR = sum of recurring amounts after applicable discounts, ex tax, monthly equivalent (annual/12); exclude complimentary sources. Report gross and net measures separately with documented definitions. Net proceeds = collections minus applicable refunds, fees and tax (settlement adjustments separately reconciled); not profit. Distinguish cash collected, recognised revenue, settled amounts and estimates. Consolidate AUD using recorded settlement FX where available; retain original currency/rate/settlement. Refund approval uses settlement FX else approved catalogue rate; cumulative threshold anti-splitting scope needs explicit decision. No fabricated transactions.
