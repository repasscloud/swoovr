# Legal approval — 2 November 2026

Status: **CONFIRMED D288**, owner statement in this session: “Legal has approved this ready to go.” Approval applies to the owner-supplied revisions listed below. This records the owner’s confirmation, not an independent legal opinion or a security/app-store audit.

The approved wording includes terms/community guidelines, privacy notice Draft 0.17, retention, internal evidence protection, police disclosure, breach response and the Code/register revisions. Existing draft filenames and runtime draft status are retained in this commit: publication, effective-version selection and acceptance activation require a separate implementation change. Older pending-review labels in the supplied documents describe their preparation state; this dated approval record supersedes that legal-review prerequisite for these exact revisions.

Legal approval does not establish deployed behavior, statutory or Code compliance, signatory status, appointed staff, real reporting/monitoring, hosting location, processor arrangements or completed security/app-store review. Newly described obligations and architecture must be reconciled against actual implementation before release. In particular, Sydney processing/regional storage replicas and mandatory statutory controls are approved policy requirements, not evidence that infrastructure or controls are deployed.

## Approved source snapshot

SHA-256 identifies the owner-supplied text before this approval record was added. The shared public-policy source hash remains checked by the existing suite.

| Source | SHA-256 |
| --- | --- |
| [docs/delivery/BREACH-RESPONSE-RUNBOOK.md](../../docs/delivery/BREACH-RESPONSE-RUNBOOK.md) | `016d7485c2b04945dc56ff303fb8db705b7c4f882b5c5ecd2adb062a9103a09b` |
| [docs/delivery/CODE-COMPLIANCE-REGISTER.md](../../docs/delivery/CODE-COMPLIANCE-REGISTER.md) | `0437008bc6955598ea12ba8bc1dbe57613d14b1b8dc4a0d3fa4e49ed7593ba21` |
| [docs/delivery/INTERNAL-TRUST-SAFETY-EVIDENCE-PROTECTION-POLICY.md](../../docs/delivery/INTERNAL-TRUST-SAFETY-EVIDENCE-PROTECTION-POLICY.md) | `6e6a4c2f5931457be6721a198e33bc4f4f40320c978904c602f59336a46c63aa` |
| [docs/delivery/ONLINE-DATING-CODE.md](../../docs/delivery/ONLINE-DATING-CODE.md) | `3840787196161384a636d228d0c58f13027917b9f2bd29c710e61b39c6fb5a21` |
| [docs/delivery/POLICE-CONTACT-PROCEDURE.md](../../docs/delivery/POLICE-CONTACT-PROCEDURE.md) | `c23d7a592692ec5071459588a8b6bc6f4c09449f3d1dc88b4845cf71e65890c3` |
| [docs/delivery/RETENTION-SCHEDULE.md](../../docs/delivery/RETENTION-SCHEDULE.md) | `7a41fddbb8647ba816951b07e7ef5c23df1fe0bae8238dd6e1eb3487a900b456` |
| [docs/delivery/TERMS-AND-COMMUNITY-GUIDELINES.md](../../docs/delivery/TERMS-AND-COMMUNITY-GUIDELINES.md) | `8c2a55247543aa711d239e21d200dbbe9dd0020afeb1964f8a1d787523b4a1e9` |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `26cc0891fabfda0377643010979248d7a5ec5282a0276ae2ad6fcafe5108d948` |
| [src/Swoovr.Contracts/PublicPolicies.cs](../../src/Swoovr.Contracts/PublicPolicies.cs) (was `src/Swoovr.Client/PublicPolicyDrafts.cs`) | `6e8a47462524e920144ada03822c9848dc5c31dbd1a140ab2da2a91f2cbe470a` |

## Issue mapping

- #57: legal/privacy document approval recorded; application-security and app-store-policy acceptance remain separate.
- #22, #99: founder-token, identity, ban matching and retention disclosures updated; operational checks are not certified here.
- #83–#92: revised internal policy and retention obligations inform each policy implementation issue; implementation and launch evidence remain independent.
- #55, #113, #118, #119, #120, #121: revised Code gap analysis/register, terms, retention and policy notices. Existing closed issues are not reopened; organisational work and actual publication remain separate.

No issue is closed solely by this approval record. No deployment, migration, acceptance activation or merge is performed.

## Privacy notice 0.19 approved — 6 November 2026 (D334)

Owner, [#208](https://github.com/repasscloud/wanderconnect/issues/208), wording supplied in the issue and approval date confirmed 6 November 2026. Version 0.19 adds the helpdesk disclosures that follow [#207](https://github.com/repasscloud/wanderconnect/issues/207) (D333): support information collected, self-hosted Zammad, support retention periods, customer retirement after final deletion, 35-day helpdesk backups kept separate from the other backup schedules, and 90-day helpdesk logs. Serious incidents now follow the five-year Trust & Safety schedule. `PrivacyNotice` reads "approved 6 November 2026", version "0.19, 6 November 2026", on web and mobile. The retention and retirement mechanics themselves are not built yet (Q136, [#224](https://github.com/repasscloud/wanderconnect/issues/224)).

## Privacy notice 0.18 approved — 4 November 2026 (D319)

Owner, [#186](https://github.com/repasscloud/wanderconnect/issues/186): "Legal approved." Version 0.18 adds the owner-supplied "device" and "collect" wording for the remembered Safety & Support country (up to 12 months; not location, residence or advertising). `PrivacyNotice` now reads "approved 4 November 2026", version "0.18, 4 November 2026", on web and mobile.

## In force, no draft status anywhere — D310 (4 November 2026)

Owner, 4 November 2026: the policies are not drafts; they are the policies. The approved documents keep their approved wording, but every remaining draft label, filename and status line is removed: `TERMS-AND-COMMUNITY-GUIDELINES-DRAFT.md` → `TERMS-AND-COMMUNITY-GUIDELINES.md`, `CODE-COMPLIANCE-REGISTER-DRAFT.md` → `CODE-COMPLIANCE-REGISTER.md`, `Swoovr.Client.PublicPolicyDrafts` → `Swoovr.Contracts.PublicPolicies` (moved so the API can serve it). Status headers now say approved, so the hashes in the table above identify the 2 November approved snapshot, not the current files; the member-facing terms/guidelines wording is unchanged and its current file hash is checked by `PublicPolicyChecks`. The API catalogue now holds version 2026-11-02-0.2 as approved and effective from 2 November 2026. Requiring members to record acceptance (`Policies:RequiredVersion`) is still a separate configuration step.

## Operative reader activation — D290

The owner subsequently confirmed 141.2 Yes and directed removal of pre-approval reader labels. D290 activates the public readers separately from this historical approval snapshot. Runtime metadata and obsolete statements that the terms are not in force or the approved schedule still awaits legal review are updated; obligations and retention periods are retained. Reading/sign-in still does not record consent, and no required-acceptance catalogue or notification campaign is silently enabled. The SHA table above remains the historical owner-supplied snapshot, not the hashes of later implementation files.

## Privacy notice 0.20 approved — 17 November 2026 (D377)

Owner, [#359](https://github.com/repasscloud/wanderconnect/issues/359) (Q179 **A**, effective 17 November 2026). Swoovr email now goes through Postmark (D368). Version 0.20 names "Postmark (email)" among service providers instead of MailerSend, and lists it with the providers that process information in the United States (MailerSend in the European Union is removed). Nothing else changes. `PrivacyNotice` reads "approved 17 November 2026", version "0.20, 17 November 2026", on web and mobile. The location wording approved in D351 (#271, publication #283) will be published as 0.21.

## Privacy notice 0.21 — effective 26 November 2026 (D432, D433)

Owner: wording approved on [#271](https://github.com/repasscloud/swoovr/issues/271) (location, D351, 8 November 2026), [#513](https://github.com/repasscloud/swoovr/issues/513) (staff viewing an ID, Q188, D413, 25 November 2026) and [#525](https://github.com/repasscloud/swoovr/issues/525) (online status, Q189, D422, 26 November 2026); effective date 26 November 2026 (in chat, D432). Each paragraph is applied word for word (curly quotes set straight, as in the rest of the notice); `PrivacyNotice021Checks` compares all 33 against the owner's sources. `PrivacyNotice` reads "approved 26 November 2026", version "0.21, 26 November 2026". With 0.21 in force, D413's release gate for staff viewing ID images opens. The iOS and Android permission texts (§10, §11) wait for the Flutter apps; the web permission and settings texts (§12–§14) ship with #282.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `8ec47f25c43af08eb9fa4e04fb650f7bbc5f0fcd8967a55f1d59fd450061ae87` |

## Privacy notice 0.22 — effective 28 November 2026 (D453)

Owner: wording approved on [#609](https://github.com/repasscloud/swoovr/issues/609) ("Approved", 28 November 2026): Photo Verified (#530, D427) in "Your photos" and sharing a location in chat (#544, D431) in the messages section. Both paragraphs are applied word for word; `PrivacyNotice022Checks` compares them with #609. Nothing else changes.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `463a2c99756ff53bc09e87e4c79bd1ebc0d54f4adbea35eef153399c246b80ca` |

## Privacy notice 0.27 — effective 6 December 2026: report images, photos in a bot request, meet-up feedback, recent activity, reminders while away and Photo Verified reverification (D553)

Owner: answered Q217 A ([#851](https://github.com/repasscloud/swoovr/issues/851), report images), Q224 A ([#896](https://github.com/repasscloud/swoovr/issues/896), photos in a bot request; 224.2 is the notice wording), Q226 A ([#913](https://github.com/repasscloud/swoovr/issues/913), post-meet-up safety feedback), Q227 A ([#915](https://github.com/repasscloud/swoovr/issues/915), recent activity and activity filters), Q228 A ([#917](https://github.com/repasscloud/swoovr/issues/917), reminders while away) and Q229 A ([#919](https://github.com/repasscloud/swoovr/issues/919), Photo Verified reverification) on 6 December 2026. In session that day the owner confirmed the wording as approved and set 0.27 effective 6 December 2026 (D553, CONFIRMED). The approved wording is applied word for word: the report-images sentence follows the reported-conversation sentence in "messages"; the bot request mode and retention sentences name photos; the session feedback sentence is narrowed and the meet-up feedback sentence follows it in "meeting-safety"; the recent activity sentence follows online status in "collect" and the sharing sentence names the recent activity band; the away reminders sentence closes "Why we collect and use it"; the reverification sentences close the Photo Verified paragraph. Q228.2 A adds no notice text (the retention schedule's 365-day row covers it). Version `0.27, 6 December 2026`, status `Privacy notice — approved 6 December 2026.` (D310: never shown as pending). `PrivacyNotice027Checks` holds the sentences, version, status, acknowledgement key (`privacy-0.27`), hash and gates. Members acknowledge 0.27 once; 0.26's text stays in history under its own hash (`1086d923…f707`). `Reports:Attachments:Enabled`, `Meetups:Feedback:Enabled`, `Explore:Activity:Enabled`, `Notifications:Inactivity:Enabled` and `Verification:PhotoVerified:Reverification:Enabled` are on in local and UAT; other hosted environments refuse them before 0.27 is in force there (`HostingPolicy`). The approvals recorded here are the owner's answers on those issues and in session; no separate legal opinion document is held in this repository.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `74e67e358798153fe0e06135371d12717e16158df7e136f0c8edbddf55cc7108` |
| [src/Swoovr.Contracts/PrivacyNoticeVersion.cs](../../src/Swoovr.Contracts/PrivacyNoticeVersion.cs) | `7a542e0b943cdced285afcaeaa7ec92b1d3c2f4af261ed45fcbe2305449f9e1e` |
| Notice text members acknowledge (`PrivacyNoticeText.Hash`) | `98a276c89b00e63e7b5a2caa7ae95ae01078cd2f6a32caa6012a8f4191cd19d3` |

## Privacy notice 0.26 — effective 3 December 2026: voice introductions, bot request conversations, request introductions and social links (D540)

Owner: answered Q219.1 A ([#867](https://github.com/repasscloud/swoovr/issues/867), voice introductions), Q220.1 A ([#865](https://github.com/repasscloud/swoovr/issues/865), a bot request as a conversation with the team; "Legal approved" recorded on #865), Q221.1 A ([#873](https://github.com/repasscloud/swoovr/issues/873), introductions sent with connection requests) and Q222.1 A ([#883](https://github.com/repasscloud/swoovr/issues/883), social links and websites) on 3 December 2026, and set 0.26 effective 3 December 2026 (D540, CONFIRMED). The approved wording is applied word for word: the voice sentence closes "Your photos"; the 0.25 bot mode and retention sentences are replaced by the Q220.1 A ones; the inspection and removal paragraphs name request introductions; the social links sentence closes "Your modes and who sees what". Version `0.26, 3 December 2026`, status `Privacy notice — approved 3 December 2026.` (D310: never shown as pending). `PrivacyNotice026Checks` holds the sentences, version, status, acknowledgement key (`privacy-0.26`), hash and gates. Members acknowledge 0.26 once; 0.25's text stays in history under its own hash (`7c51158d…4217`). `Profiles:Voice:Enabled`, `Bots:Handoff:Conversation:Enabled` and `Profiles:SocialLinks:Enabled` are on in local and UAT; other hosted environments refuse them before 0.26 is in force there (`HostingPolicy`). The report-images sentence (Q217, [#851](https://github.com/repasscloud/swoovr/issues/851)) is still open and is not part of 0.26; report images wait for 0.27. The approvals recorded here are the owner's answers on those issues; no separate legal opinion document is held in this repository.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `f670920b336529176248df70724655862efe3717f93e14f2a26a497cf9394eb0` |
| [src/Swoovr.Contracts/PrivacyNoticeVersion.cs](../../src/Swoovr.Contracts/PrivacyNoticeVersion.cs) | `e01c89fa752677375f302375ace3a1cf788c48ce75a0a5b0d99bdbd402da76f9` |
| Notice text members acknowledge (`PrivacyNoticeText.Hash`) | `1086d9239b2fd8a6c976a4d036ce1fad8483b9191f4a54def8d33d6081ddf707` |

## Privacy notice 0.25 — effective 2 December 2026: bot handoff sharing and retention (#775, Q214, D512)

Owner: answered Q214 with 214.1 A and 214.2 A and supplied the wording patch on [#775](https://github.com/repasscloud/swoovr/issues/775); the owner then recorded "[Legal approved.](https://github.com/repasscloud/swoovr/issues/775#issuecomment-7333925200)" on #775 and set the effective date of 2 December 2026 in session (D512, CONFIRMED). The patch is applied word for word: two sentences in the messages section, straight after the chat location paragraph, and one retention sentence straight after the support records paragraph. Version `0.25, 2 December 2026`, status `Privacy notice — approved 2 December 2026.` (D310: never shown as pending). `PrivacyNotice025Checks` holds the sentences, version, status, acknowledgement key (`privacy-0.25`), hash and gate. Members acknowledge 0.25 once, as with 0.24; 0.24's text is unchanged in history under its own hash (`fed35344…e856`). `Bots:Handoff:Enabled` is on in local and UAT; other hosted environments refuse it before 0.25 is in force there (`HostingPolicy`). The approval recorded here is the owner's statement on #775; no separate legal opinion document is held in this repository.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `b4fc2650e2ccb7396fc10b4ce1a3ad61830bf5b8fcbf1f0e540bf5c9afac8d8c` |

## Privacy notice 0.24 — effective 30 November 2026: staff viewing the name in a name-only review (#705, Q203, D485)

Owner: answered Q203 with option A in session on 30 November 2026 (D485, CONFIRMED). One sentence is added to "ID verification and your identity record", straight after the date-of-birth review paragraph, word for word as option A gave it: "If the name on your Swoovr account doesn't match the name on your ID, a Swoovr administrator may view the name from your ID check result, to complete your verification. The same safeguards apply." Version `0.24, 30 November 2026`, status `Privacy notice — approved 30 November 2026.` (D310: never shown as pending). `PrivacyNotice024Checks` holds the sentence, version, status, acknowledgement key (`privacy-0.24`) and hash. Members acknowledge 0.24 once, as with 0.23. `Verification:NameReviewIdCheck:Enabled` is on in local and UAT; other hosted environments refuse it before 0.24 is in force there (`HostingPolicy`). This records the owner's direction only: no independent legal opinion is recorded here, and none is implied.

## Privacy notice 0.23 — effective 29 November 2026: expanded profile attributes (#663, Q197, D474)

Owner: publication direction on [#663](https://github.com/repasscloud/swoovr/issues/663#issuecomment-7254651203) (29 November 2026, D474): apply the substantive 0.23 wording from the owner's patch, as version `0.23, 29 November 2026` with the status `Privacy notice — approved 29 November 2026.`; the patch's pending-publication metadata does not override D310. The wording is applied word for word, except "(where available)" after the lead-in of the three new collection paragraphs (appearance, intimate physical, identity and background), which the same direction asked for so the notice describes the new features conditionally. `PrivacyNotice023Checks` holds every paragraph to it. This records the owner's direction only: no independent legal opinion is recorded here, and none is implied. Members acknowledge 0.23 once (a setup step); that acknowledgement is not consent to collecting any sensitive detail (D473). If the actual publication date differs from 29 November 2026, the effective date is reconciled with the owner before publication.

| Source | SHA-256 |
| --- | --- |
| [src/Swoovr.Client/PrivacyNotice.cs](../../src/Swoovr.Client/PrivacyNotice.cs) | `438b751b915eb9494b23f7b98240fca823dab51a0717d4eadfdc4b5856114cfd` |
| [src/Swoovr.Contracts/PrivacyNoticeVersion.cs](../../src/Swoovr.Contracts/PrivacyNoticeVersion.cs) | `b073e209f15fefe0b94fea9a40005e85e20a6541ccefe8d61904ea2b62ba36d4` |
| Notice text members acknowledge (`PrivacyNoticeText.Hash`) | `cf4eb238662d38bd80b7953b29c8e64fe72ac71bc336a17aeb8104db6e799e65` |

### Required release evidence

- Document necessity and proportionality for each optional attribute, including intimate measurements, income and sensitive identity fields; omit or defer any field lacking a justified purpose. Consent alone does not establish necessity under APP 3.
- Verify granular, informed, freely given and recorded consent before collection; separate publication choice, viewer opt-in and withdrawal, including existing members. Confirm that refusing or withdrawing consent does not disadvantage ordinary access. No reliance on blanket policy acceptance as sensitive-data consent.
- Verify Dating-only intimate publication, both parties ID Verified, viewer opt-in, per-field and connections-only controls, blocked-member and cross-mode tests, data minimisation, encryption and restricted audited staff access; no sensitive values in discovery filters, compatibility, ranking, telemetry or unauthorised API responses.
- Reconcile deletion, caches, profile revisions, consent-record retention (proposed maximum 24 months, subject to necessity), evidence exceptions, backup restoration and export with the retention schedule; prove the controls before making these commitments live.
- Confirm collection notices, actual recipients and overseas processing, applicable transfer safeguards, and jurisdiction-specific obligations including EU/UK GDPR Articles 5–7, 9, 13, 17, 25, 32 and 35 where applicable, California CCPA/CPRA and applicable US state sensitive-data consent and rights. Assess whether a DPIA, state data-protection assessment, representatives or further local notices are required. Check the California preceding-12-month disclosures against actual collection/disclosure at publication. Review applicable app-store disclosures and online dating safety requirements.
- Update privacy notice version/acceptance tests and configuration; enforce a separate server-side release gate for real-data collection and display. Existing ID and Photo Verified gates must continue to function. Do not silently activate new collection merely because a version string changes.
- Obtain final owner/legal approval, record approver, date, decision reference, confirmed effective date and SHA-256 of the final PrivacyNotice.cs (and version source if required). Update StatusLabel and Current to the approved wording/date. Do not overwrite historical hashes. Record actual implementation evidence separately.

Reference guidance: [OAIC APP guidelines](https://www.oaic.gov.au/privacy/australian-privacy-principles/australian-privacy-principles-guidelines), [GDPR](https://eur-lex.europa.eu/eli/reg/2016/679/oj), [California Privacy Protection Agency](https://cppa.ca.gov/faq.html). This entry is a review checklist, not a certification of legal compliance.
