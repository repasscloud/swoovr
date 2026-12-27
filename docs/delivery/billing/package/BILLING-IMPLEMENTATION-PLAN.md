# Implementation plan
Epic [#788](https://github.com/repasscloud/swoovr/issues/788). Start with audit; coordinate contract work concurrently where safe. These are issue-level sequencing recommendations, not native GitHub dependency relations. #807 can progress in parallel; its external approvals block live processing, not sandbox work. #808 tests run incrementally; do not wait for all features to begin tests. #810/#811 deferred and not Stripe release blockers.

| Issue | Workstream | Dependencies | Decision coverage |
|---|---|---|---|
| [#789](https://github.com/repasscloud/swoovr/issues/789) | Audit and decision reconciliation | Start here | B121 B128 B129 B144 B145 |
| [#790](https://github.com/repasscloud/swoovr/issues/790) | Foundation | #789 | B090–B101 B105 B109 B112 B113 B117 B120 B122 B124 |
| [#791](https://github.com/repasscloud/swoovr/issues/791) | Regional pricing | #789, #790 | B011–B025 B110 B111 B126 |
| [#792](https://github.com/repasscloud/swoovr/issues/792) | Stripe checkout and customer portal | #790, #791 | B027 B029 B040 B048 B049 B094 B114 B123 B125 B127 |
| [#793](https://github.com/repasscloud/swoovr/issues/793) | Webhooks and resilience | #790, #792 | B095–B100 B104 B118 B119 B134 |
| [#794](https://github.com/repasscloud/swoovr/issues/794) | Lifecycle | #790, #792, #793 | B001 B008 B029 B030 B041 B057 B101 B106 B107 B133 |
| [#795](https://github.com/repasscloud/swoovr/issues/795) | Entitlements and founding | #789, #790, #794 | B005–B007 B028 B038 B102 B103 B128 B129 B135 |
| [#796](https://github.com/repasscloud/swoovr/issues/796) | Discounts | #791, #792, #795 | B005–B007 B036 B037 B084 |
| [#797](https://github.com/repasscloud/swoovr/issues/797) | Permissions and audit | #789, #790 | B009 B068–B074 B087 B117 B136 |
| [#798](https://github.com/repasscloud/swoovr/issues/798) | Refunds and disputes | #793, #794, #795, #797 | B003 B009 B010 B060 B070–B074 B108 B134 |
| [#799](https://github.com/repasscloud/swoovr/issues/799) | Account standing and deletion | #794, #798 | B002–B004 B115 B116 B139 B140 |
| [#800](https://github.com/repasscloud/swoovr/issues/800) | Member web | #791, #792, #794, #795, #796 | B044–B050 B056–B059 B061 B064 B065 B137 |
| [#801](https://github.com/repasscloud/swoovr/issues/801) | Downgrade privacy | #795 | B062 B063 B065 B102 B103 |
| [#802](https://github.com/repasscloud/swoovr/issues/802) | Notifications | #793, #794, #795, #798, #800 | B050–B056 B060 B064 B089 |
| [#803](https://github.com/repasscloud/swoovr/issues/803) | Admin console | #791, #795, #796, #797, #798 | B066 B067 B072 B075 B082 B087 B088 |
| [#804](https://github.com/repasscloud/swoovr/issues/804) | Reporting | #797, #803, #805 | B075–B079 B083 B084 |
| [#805](https://github.com/repasscloud/swoovr/issues/805) | Reconciliation and payouts | #793, #797 | B080 B081 B093 B104 B118 |
| [#806](https://github.com/repasscloud/swoovr/issues/806) | Incident controls and migration | #791, #794, #797, #803 | B008 B022 B024 B085 B086 B088 B127 B143 |
| [#807](https://github.com/repasscloud/swoovr/issues/807) | Compliance and Stripe approval | #789 | B003 B004 B015 B016 B115 B123 B139 B140 |
| [#808](https://github.com/repasscloud/swoovr/issues/808) | Acceptance and UAT | #790, #791, #792, #793, #794, #795, #796, #797, #798, #799, #800, #801, #802, #803, #804, #805, #806, #807 | B124 B125 B131–B138 B144 B145 |
| [#809](https://github.com/repasscloud/swoovr/issues/809) | Production readiness | #807, #808 | B126 B127 B130 B141–B146 |
| [#810](https://github.com/repasscloud/swoovr/issues/810) | Apple deferred | #790, #794, #795 | B026–B043 B147 |
| [#811](https://github.com/repasscloud/swoovr/issues/811) | Google deferred | #790, #794, #795 | B026–B043 B147 |

## Execution protocol
Audit existing code, open PRs, canonical decisions, tests, migrations, support and UI conventions. Reconcile #56 and #259; retain #52 broader venue scope. Do not create duplicate tickets. Record superseded decisions and legal conflicts explicitly. Break into focused PRs, link issue and B IDs, run CI, request `@codex review`, fix findings and rerun until clear; leave merge/final approval to owner. No production activation. Report commands, expected/observed results, test evidence, limitations and recoverable migrations. Never use live financial credentials in local/UAT.
