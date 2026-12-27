# Entitlement matrix
Approved policy: highest eligible valid tier wins. Effective tier is independent of renewal intent, provider state and founder flag. Existing valid grants preserved on migration. Matrix is a minimum test set, not replacement for current feature entitlement matrix.

| Scenario | Paid entitlement | Complimentary action | Effective result |
|---|---|---|---|
| Free | none | eligible Plus grant | Plus until expiry then Free |
| Active Plus recurring | Plus | new Premium grant blocked | Plus |
| Active Premium recurring | Premium | new Plus grant blocked | Premium |
| Failed payment, retries outstanding | previous tier during approved grace | blocked | retain tier until grace expiry/verified recovery |
| Cancelled Plus, paid period valid | Plus | eligible Premium grant | Premium immediately |
| Grant expires before paid period | Plus valid | grant expires | Plus until paid expiry |
| Paid period expires before grant | expired | grant remains | Premium until grant expiry then Free |
| Early termination/refund | removed on confirmed termination workflow | valid independent grant remains | recalculate highest eligible |
| Refund-only | unchanged absent separate termination/dispute | normal compatibility | unchanged |
| Disputed payment | disputed paid entitlement suspended | independent valid sources evaluated | highest remaining valid tier |
| Complimentary Plus, wants same paid tier | none | schedule start at grant expiry if supported | no charge during grant |
| Complimentary Plus, wants Premium now | none | explicitly end/resolve grant before verified paid start | Premium after confirmed payment; do not lose access on failed purchase without approved recovery |
| Cancelled paid period plus grant, wants renewal restored | paid period valid | resolve incompatible grant first | no overlapping recurring billing |
| Pending/unverified payment | no new verified entitlement | existing valid sources unchanged | existing effective tier |
| Provider outage | preserve previously verified valid access | enforce existing rules | no invented new entitlement |
| Suspended account | billing continues | cancellation available | membership state separate from access restriction |
| Permanent ban | stop renewal | evaluate refunds individually | no account access; retain lawful financial records |
| Founding status restored | no financial identity restoration | use existing coupon workflow | permanent flag independent of tier |

Test all source pairs (Paid, AdminGrant, Promotion, Founding), time boundaries, UTC expiry, cache invalidation, duplicate/concurrent mutations, cross-device refresh. Privacy downgrade: private albums/content remain private; restrict excess actions, preserve saved safe settings, no silent exposure on incognito expiry; verify exact feature behaviour with owner if ambiguous. No deletion of paid content or safety/verification loss merely for downgrade.
