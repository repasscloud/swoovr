# Development report — 29 November 2026 (evening)

The working log for the 29 November evening session. The owner approved the plan on 29 November 2026. It is updated as work completes. The day session is in [development-report-2026-11-29.md](development-report-2026-11-29.md).

## Starting state (evidence)

- `main` at `c06fe2e` "updating to v1.3.16" = tag **v1.3.16**. The UAT deploy for v1.3.16 succeeded (run 46240835599, 29 November 08:04 UTC).
- **All 19 PRs from the day session are merged** and each merge commit is on `main`. Merge order: #645, #648, #652, #649, #650, #655, #661, #667, #672, #662, #651, #660, #671, #673, #674, #675, #659, #646, #647. No review thread is left without a reply.
- **Migrations on `main`, in order:** TextScreeningSources → ReturningMatchSignals → ProfilePromptRemoval → MemberUnits → AlbumChatPhotos → AlbumShares. `dotnet ef migrations has-pending-model-changes`: "No changes have been made to the model since the last migration."
- **Worktrees:** the 21 `../swoovr-*` worktrees were clean and their work is on `main`; all removed without force.
- 95 open issues, including 18 new UAT issues (#676–#693) with no milestone. Next IDs: **D472**, **Q203**.

## Owner answers (29 November 2026, CONFIRMED)

| Q | Answer | Decision |
|---|---|---|
| Q196 #657, #682 | "As #682, viewer-only": filters use saved answers even when hidden; Must have and Must not have; unanswered never excludes; never sensitive, intimate or restricted details; no hidden values or match reasons returned; deterministic; editor line only | D472 |
| Q197 #663 | "Implement the complete scope of #663 now", with consent, withdrawal and the intimate safeguards; a server flag on in local and UAT only | D473 |
| Privacy Notice 0.23 | Apply the patch wording as `0.23, 29 November 2026`, "approved 29 November 2026"; record the direction and SHA-256; members acknowledge it | D474 |
| Q198 #658 | "Founding member" everywhere; gold founding, crimson staff, silver bot | D475 |
| Q199 #656 | "Follow recomendations": manual Photo Verified expires after 12 months; photo-specific staff reasons | D476 |
| Q200 #376 | Accept the in-container freshclam loop | D477 |
| Q201 #653 | Recipient's switch only (D428 stands) | D478 |
| Q202 #569 | Ask to see albums, Share an album or Not now, one per pair per 30 days, explicit gate unchanged | D479 |
| #693 | ID Verified isn't shown until a name or date-of-birth review is resolved | D480 |
| #691 | Recent sign-in: 2 h Admin, Legal, Trust & Safety; 4 h Support | D481 |
| #679, #680 | Relationship status and style lists | D482 |
| #683 | Bot accounts in Admin (DEFAULT) | D483 |

- **D463's notice note** ("Your profile" doesn't name optional details or captions): 0.23 now describes the optional details. Photo captions are still not named; flagged in the notice PR for the owner, wording unchanged.
- **#693 Didit photos in Admin** ("Swoovr isn't set up to accept Didit's image host yet"): configuration, not code. `Didit:IdImages:Hosts` is empty on UAT. **Owner action:** set the GitHub Environment variable `UAT_DIDIT_IMAGE_HOSTS` to the host named in the API log line "Didit image host not allowed: {Host}."

## Plan and dependency order

PR-0 (this docs PR) writes every D section, each with a build placeholder the build PR fills in. Build PRs sit on PR-0 with base `main`.
- **On PR-0, independent of each other:** PR-N (notice 0.23), PR-B (badges #658 #690 #693), PR-V (admin verification #656 #688 #689 #692), PR-S (#691), PR-Bot (#683), PR-U1 (#678 #681 #684), PR-U2 (#676 #677 #685), PR-U3 (#686 #687).
- **Chain (migrations and the profile catalogue):** PR-A #569 → PR-C #679/#680 → PR-R1 #663 → PR-R2 #663 intimate → PR-F #682.
- **Separate repository:** PR-W #595 in `repasscloud/swoovrcom-web`.

## Progress

All PRs have base `main`. "Suites" are owned browser suites (Release, run one at a time); "persistence" is `./scripts/check.sh` against the PostgreSQL test database.

| PR | Issues | Decision | Evidence |
|---|---|---|---|
| #694 (this) | Q196–Q202, Q203 asked | D472–D483 | `check.sh` 0, 971 persistence cases |
| #699 Privacy Notice 0.23, acknowledged once | #663 | D474 | `check.sh` 0, 975 cases; `onboarding`, `profile-onboarding` (27), `members` (62). `accounts` still fails at line 185 (stale on `main` before this session, listed 29 Nov) |
| #700 badges | #658, #690, #693 | D475, D480 | 971 cases; `badges` (149), `explore-cards` (104), `person-profile` (180), `founding-member` (24), `explicit-chat` (53), `didit` (382). Codex: app callers fixed |
| #704 admin verification | #656, #688, #689, #692, #693 line | D476 | 975 cases; `didit` (387), `name-check` (52), `photo-verified` (100), `review-workflows`; photo-verified flake fixed, 3/3 combined runs pass. Name-review ID check off until Q203 |
| #702 recent sign-in by role | #691 | D481 | 971 cases; `didit` (381), `founding-member` (24), `review-workflows` |
| #698 bot accounts | #683 | D483 | 971 cases; `admin-bots` (46), `badges` (136), `founding-member` (24) |
| #695 profile and settings UI | #678, #681, #684 | — | `person-profile` (184), `profile-details` (71), `button-widths` (66); screenshots checked |
| #696 connections UI | #686, #687 | — | `person-profile` (182), `connections-web` (27) |
| #697 chat photo viewer | #676, #677, #685 | — | `chat-albums` (133), `explicit-chat` (58), `chat-library` (20), `chats-web` (70); screenshots checked |
| #703 Ask to see albums | #569 | D479 | 993 cases; `chat-albums` (137), `person-profile` (180), `chats-web` (70) |
| #701 relationship options | #679, #680 | D482 | 971 cases; `profile-details` (71), `person-profile` (180) |
| #706 appearance, identity, education, work, income | #663 part 1 | D473 | 1,020 cases; `profile-details` (134), `person-profile` (182), `deletion` (126). Codex P1 fixed: removal evidence keeps the restriction |
| #708 intimate characteristics | #663 part 2 | D473 | 1,065 cases; `intimate-details` (67), `profile-details` (134), `person-profile` (182). Codex P2 fixed: saved viewing choice |
| #707 Explore detail filters | #682 | D472 | 1,078 cases; `matching` (121), `profile-details` (138), `explore-cards` (104) |
| swoovrcom-web #1 site banner | #595 | — | `npm test` 36/36, build passes; **off by default** until the production API origin is set |

### Merge order
1. #694 (docs).
2. Any order, each on #694: #699, #700, #704, #702, #698, #695, #696, #697. #702 before #698 if you want the bot routes on the 2 h window at once.
3. Chain: #703 → #701 → #706 → #708 → #707 (#706 contains #701 and #703; #708 contains #706; #707 contains #708).
4. swoovrcom-web #1 is independent (another repository).

### Migrations (in order)
1. `20261129100000_PhotoManualExpiry` (#704, data only, no snapshot change)
2. `20261129110000_AlbumRequests` (#703)
3. `20261129120000_RestrictedDetails` (#706; replaces `content_removal_guard()`)
4. `20261129130000_IntimateDetails` (#708; replaces `content_removal_guard()` again)
5. `20261129140000_DetailFilters` (#707)

`has-pending-model-changes` reports no changes at each step of the chain.

### Configuration
- `Profiles:RestrictedDetails:Enabled` and `Profiles:IntimateDetails:Enabled`: on in local and UAT compose, off by default. HostingPolicy refuses them outside UAT until notice 0.23 is in force.
- `Verification:NameReviewIdCheck:Enabled`: off everywhere until Q203.
- Owner: `UAT_DIDIT_IMAGE_HOSTS` (GitHub Environment `uat`) for #693's ID photos.

## Triage (every open issue at the start)

New issues also get the `uat` label, an issue type, Priority and Effort, and a project Status and Size.

| # | Milestone | Labels | Priority | Size | Depends on | Treatment | Clarify |
|---|---|---|---|---|---|---|---|
| #35 Groups and communities | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #36 Events, meetups and group activities | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #37 Separate personal and professional identities (mode-specific profile views and cross-mode privacy) | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #38 Connection lifecycle per mode (state machine) | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #39 In-app voice and video calls | Backlog (deferred) | enhancement,deferred,messaging | — | — | — | deferred, untouched | no |
| #41 Messaging quality and conversation management | Backlog (deferred) | enhancement,deferred,messaging | — | — | — | deferred, untouched | no |
| #42 Business accounts and organisations | Backlog (deferred) | enhancement,deferred,venue-portal | — | — | — | deferred, untouched | no |
| #44 Explainable compatibility and preference management | Backlog (deferred) | enhancement,deferred,epic | — | — | — | deferred, untouched | no |
| #45 Places and Experiences system | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #46 Recurring social interaction (event series, following organisers) | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #47 Reputation and positive conduct signals (research first) | Backlog (deferred) | deferred,trust-and-safety | — | — | — | deferred, untouched | no |
| #50 Account standing, appeals and support transparency (self-service) | Backlog (deferred) | enhancement,deferred,trust-and-safety | — | — | — | deferred, untouched | no |
| #52 Commercial operations and transaction handling | Backlog (deferred) | enhancement,deferred,billing | — | — | — | deferred, untouched | no |
| #53 Trust, safety and privacy roadmap | Backlog (deferred) | documentation,deferred,trust-and-safety,epic | — | — | — | deferred, untouched | no |
| #54 Decide the policy for private explicit albums against App Store and Google Play rules | Backlog (deferred) | deferred,trust-and-safety,image-pipeline | — | — | — | deferred, untouched | no |
| #55 Adopt the Australian Online Dating Code as a design benchmark | Backlog (deferred) | documentation,deferred,trust-and-safety | — | — | — | deferred, untouched | no |
| #56 Platform-aware subscription billing (in-app purchase vs Stripe) in one entitlement service | Backlog (deferred) | enhancement,deferred,billing | — | — | — | deferred, untouched | no |
| #57 Formal privacy, application-security and app-store-policy review before unrestricted external beta | Backlog (deferred) | deferred,trust-and-safety,owner-action,security | — | — | — | deferred, untouched | no |
| #58 Define each mode's purpose, success outcome and next improvements | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #59 New experiences: Available for…, open invitations, shared planning, travel and professional introductions | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #60 Proposed phased roadmap (Phase 0–4) for owner review | Backlog (deferred) | deferred,epic | — | — | — | deferred, untouched | no |
| #61 Architecture: logical domains and early cross-cutting decisions | Backlog (deferred) | deferred | — | — | — | deferred, untouched | no |
| #62 Product principles: what Swoovr should deliberately avoid | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #64 Codex product review (26 Oct 2026): tracking and the ten next decisions | Backlog (deferred) | deferred,epic | — | — | — | deferred, untouched | no |
| #83 Policy §2: verified identity store with field-level encryption (identity accountability after Didit deletes) | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,api,security | — | — | — | M6 policy slice; later | no |
| #84 Policy §3, §13: legal holds, evidence preservation and law-enforcement disclosure | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,admin-portal,api | — | — | — | M6 policy slice; later | no |
| #85 Policy §5: media quarantine and CSAM / nudity screening before any upload is visible | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,api,image-pipeline | — | — | — | M6 policy slice; later (blocks #86) | no |
| #86 Policy §9: Serious Safety Incident pathway and reporting after block, disconnect or deactivation | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,api | — | — | — | waits on #85 | no |
| #87 Policy §4, §8: contact-change security and ban enforcement tokens | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,api,security | — | — | — | M6 policy slice; later | no |
| #88 Policy §11, §15: staff access controls, sensitive-access audit and no impersonation | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,admin-portal,api,security | — | — | — | owner/ops | no |
| #89 Policy §12: security operations and data breach response | M6 · Launch readiness: trust, safety and privacy | trust-and-safety,security,infrastructure | — | — | — | owner/ops | no |
| #90 Policy §10: location privacy hardening | M6 · Launch readiness: trust, safety and privacy | enhancement,trust-and-safety,api,location | — | — | — | only check-ins remain (no feature yet) | no |
| #92 Policy implementation tracking: internal trust, safety and evidence protection policy (§17 launch checklist) | M6 · Launch readiness: trust, safety and privacy | trust-and-safety,legal-docs,epic | — | — | — | owner/legal tracking epic | no |
| #119 Organisational Code items: Trust and Safety Leader, team, police MOUs, forums, Safety by Design self-assessment, compliance register | M6 · Launch readiness: trust, safety and privacy | documentation,trust-and-safety,owner-action | — | — | — | owner (organisational Code items) | no |
| #127 Push acceptance gate: APNs/FCM credentials and physical-device checks (Q83/D210) | Backlog (deferred) | enhancement,deferred,owner-action,android-app,ios-app,push-notifications | — | — | — | deferred, untouched | no |
| #172 Q122: Prepare a shortlist of safety industry forums before public beta | Backlog (deferred) | question,deferred,trust-and-safety | — | — | — | deferred, untouched | no |
| #188 Q128: Zammad details for "Report to Swoovr" (from #181) | M2 · Helpdesk and email | enhancement,question,trust-and-safety,needs-verification,helpdesk,web-app,api | — | — | — | needs-verification: one Zammad run | no |
| #197 Later: restriction banner in the app and tailored wording for paused features (D325) | Backlog (deferred) | enhancement,deferred,trust-and-safety,web-app | — | — | — | deferred, untouched | no |
| #215 Photo decisions: send a push notification and add Review/Appeal actions from the notice | Backlog (deferred) | enhancement,deferred,trust-and-safety,ui-ux,android-app,ios-app,push-notifications | — | — | — | deferred, untouched | no |
| #230 Investigate ClamAV Container Vulnerabilities, Image Provenance and Production Readiness | M5 · Image pipeline (R2 + Vultr) | prod,security,image-pipeline,infrastructure | — | — | — | ops (ClamAV image provenance) | no |
| #259 Billing: account deletion must cancel the Stripe subscription and apply the refund rules (from #258) | Backlog (deferred) | enhancement,deferred,web-app,api,billing | — | — | — | deferred, untouched | no |
| #284 Location 10 — MAUI iOS/Android parity for location, Near me and Travel | Backlog (deferred) | enhancement,deferred,android-app,ios-app,location | — | — | — | deferred, untouched | no |
| #298 Q174: Provider and model hosted-use readiness | M5 · Image pipeline (R2 + Vultr) | question,owner-action,api,image-pipeline | — | — | — | owner (provider readiness) | no |
| #313 Move UAT email sender off hello@repasscloud.com once the Swoovr domain is authenticated (Twilio Email + SendGrid) | M2 · Helpdesk and email | decided,owner-action,uat,infrastructure | — | — | — | owner (email domain) | no |
| #376 ClamAV freshness: last-successful-check tracking, 24 h alert and 96 h fail-closed (Q173, D379) | M5 · Image pipeline (R2 + Vultr) | enhancement,api,security,image-pipeline,infrastructure | — | — | — | D477 recorded; 96 h gate waits for UAT observation | no |
| #396 D384 owner actions: Arachnid secrets, first screening release, stuck-photo recovery, retire old image infrastructure | M5 · Image pipeline (R2 + Vultr) | owner-action,uat,image-pipeline,infrastructure | — | — | — | owner (D384 actions); blocks Arachnid in #431 | no |
| #431 Explicit media: classify every photo, gate chat delivery on the recipient's choice, explicit albums | M5 · Image pipeline (R2 + Vultr) | enhancement,trust-and-safety,web-app,admin-portal,api,image-pipeline,messaging | — | — | — | §4–5 built (#667, #672); Arachnid check waits on #396 | no |
| #440 Where does ID verification go into admin queues? | M1 · UAT stabilisation | trust-and-safety,decided,uat,admin-portal,api | — | — | — | owner: fresh UAT date-of-birth session | no |
| #444 Member profile redesign: photo deduplication, compact actions and progressive profile details | M8 · Member profiles | enhancement,trust-and-safety,ui-ux,uat,web-app,api,image-pipeline,epic | — | — | — | epic; children #449 #569 #663 #682 remain | no |
| #448 Progressive optional profile details: attribute model, per-field visibility and edit sections | M8 · Member profiles | enhancement,trust-and-safety,decided,ui-ux,web-app,api | — | — | — | close: built (#633, #634, #649); remainder in #663 | no |
| #449 Voice introduction on member profiles | M8 · Member profiles | enhancement,trust-and-safety,web-app,api,image-pipeline | — | — | — | later (audio pipeline) | no |
| #543 Chat attachment menu: share albums, library images, device photos and camera captures | M9 · Connections and chat | enhancement,trust-and-safety,ui-ux,uat,web-app,api,image-pipeline,messaging,blocked | — | — | — | close: built (#632, #667, #672) | no |
| #569 Member profile gallery: fullscreen viewer, per-photo report, captions and album requests | M8 · Member profiles | enhancement,trust-and-safety,decided,ui-ux,web-app,api,image-pipeline | — | — | — | PR-A album requests (D479) | no |
| #570 Member profile: communication preferences and boundaries | M8 · Member profiles | enhancement,trust-and-safety,ui-ux,web-app,api,messaging | — | — | — | close: built (#633, #634, #649) | no |
| #573 Profile extras: video intro, translation, sharing, section order, accent colours | Backlog (deferred) | enhancement,deferred,web-app,api | — | — | — | deferred, untouched | no |
| #595 Website front page: show the site banner from GET /api/site-banner?placement=website (#588 part 3, swoovr-marketing) | M6 · Launch readiness: trust, safety and privacy | enhancement | — | — | — | PR-W in repasscloud/swoovrcom-web | no |
| #611 Compatibility — Product decisions: private compatibility, mode scope and discovery independence | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #612 Compatibility — Compatibility taxonomy and question authoring research | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #613 Compatibility — Compatibility scoring specification and worked examples | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #614 Compatibility — Compatibility privacy threat model and legal approval | Backlog (deferred) | deferred,trust-and-safety | — | — | — | deferred, untouched | no |
| #615 Compatibility — Compatibility catalogue schema, versioning and import pipeline | Backlog (deferred) | deferred,api | — | — | — | deferred, untouched | no |
| #616 Compatibility — Compatibility persistence and private answer lifecycle | Backlog (deferred) | deferred,api | — | — | — | deferred, untouched | no |
| #617 Compatibility — Deterministic directional and mutual compatibility engine | Backlog (deferred) | deferred,api | — | — | — | deferred, untouched | no |
| #618 Compatibility — Authorised compatibility API and performance controls | Backlog (deferred) | deferred,api | — | — | — | deferred, untouched | no |
| #619 Compatibility — Private questionnaire cards and member answer management | Backlog (deferred) | deferred,ui-ux | — | — | — | deferred, untouched | no |
| #620 Compatibility — Profile compatibility results and privacy-safe explanations | Backlog (deferred) | deferred,ui-ux | — | — | — | deferred, untouched | no |
| #621 Compatibility — Initial original compatibility question catalogue | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #622 Compatibility — Compatibility catalogue administration and operational controls | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #623 Compatibility — Compatibility release verification and operational documentation | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #624 Compatibility — Research behavioural dimensions and psychometric frameworks | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #625 Compatibility — Optional behavioural dimension and archetype modelling | Backlog (deferred) | enhancement,deferred | — | — | — | deferred, untouched | no |
| #626 Compatibility — Validate compatibility usefulness, fairness and interpretation | Backlog (deferred) | documentation,deferred | — | — | — | deferred, untouched | no |
| #643 /me/verification route | M1 · UAT stabilisation | bug,trust-and-safety,ui-ux,uat,web-app,admin-portal | — | — | — | close: built (#647, #648) | no |
| #656 Photo Verified badge can outlive its 12-month end and its matched photos | M8 · Member profiles | bug | — | — | — | PR-V (D476) | no |
| #657 Expand Who I'd like to meet section | M8 · Member profiles | enhancement,question,trust-and-safety,decision-needed,web-app,api | — | — | — | close as duplicate of #682 (Q196 recorded, D472) | no |
| #658 Badge labels: one founding label everywhere, and never draw an unknown badge as the bot | M8 · Member profiles | bug,question,decided | — | — | — | PR-B (D475) | no |
| #663 Expand member profile attributes: general and intimate appearance, identity & background, education & work | M8 · Member profiles | enhancement,question,trust-and-safety,decision-needed,legal-docs,web-app,api | — | — | — | PR-R1, PR-R2, PR-N (D473, D474) | no |
| #676 ChatUI : Shared albums | M9 | (new) | High | M | — | PR-U2: shared album opens in a dialog, photo viewer with arrows and thumbnails | no |
| #677 Manage shared albums "shared with" a bit better | M9 | (new) | Medium | S | — | PR-U2: "Shared with" dialog with rows and Stop sharing | no |
| #678 Profile UI : Duplicate gender data | M8 | (new) | Medium | XS | — | PR-U1: gender shown once, in the key facts row | no |
| #679 Profile UI: Update relationship status options | M8 | (new) | Medium | S | — | PR-C: relationship status list (D482) | no |
| #680 Profile UI: Relationship style | M8 | (new) | Medium | S | — | PR-C: relationship style list (D482) | no |
| #681 Public profile screen | M8 | (new) | Low | XS | — | PR-U1: space above interest chips | no |
| #682 Explore Filters - Update/upgrade | M8 | (new) | High | L | PR-C, PR-R1 | PR-F: detail filters (D472) | no |
| #683 Create a bot account | M1 | (new) | Medium | M | — | Answered; PR-Bot admin bot controls (D483) | no |
| #684 Why is the measurement selection box so big? | M1 | (new) | High | XS | — | PR-U1: Measurements as a compact row | no |
| #685 ChatUI: Any photo shared should be able to open to big size in modal box when received to see | M9 | (new) | High | S | — | PR-U2: chat photo opens large | no |
| #686 Connections request UI | M9 | (new) | Medium | XS | — | PR-U3: whole request row opens the profile | no |
| #687 Post connection modal text/UI | M9 | (new) | Medium | XS | — | PR-U3: post-accept dialog: Disconnect and Go to chat | no |
| #688 Hide 'Allow another attempt' button when attempt allowed | M1 | (new) | Medium | XS | — | PR-V: button disabled once an attempt is allowed | no |
| #689 Didit ID Verification - name different | M1 | (new) | High | M | — | PR-V: name-review count, centred dialog, Didit name | no |
| #690 Founding member doesn't have founding member icon | M8 | (new) | Medium | S | — | PR-B: badge order, no dates on Founding and Staff (D475) | no |
| #691 Recent sign-in happens too often | M1 | (new) | High | S | — | PR-S: recent sign-in window by role (D481) | no |
| #692 When I revoke the Didit ID verification, it tries to offer apply immediately | M1 | (new) | High | S | — | PR-V: no dialog after revoke; manual apply needs a note | no |
| #693 If ID verification goes to review, it cannot be available to the user until admin verifies it | M1 | (new) | Urgent | S | owner: UAT_DIDIT_IMAGE_HOSTS | PR-B: badge waits for review (D480); PR-V: stray line; owner sets the Didit image host | no |

## Remaining and owner items

- **Q203** (#705): Privacy Notice wording for staff viewing the ID check in a name-only review.
- **#693:** set `UAT_DIDIT_IMAGE_HOSTS` to the host in the API log line "Didit image host not allowed: {Host}.".
- **#595:** choose the production API origin for the website banner.
- **DEFAULTs to confirm** (each in its D section and PR):
  - relationship style isn't filterable;
  - the full Filterable list (it includes cannabis use and affection style);
  - intimate details are connections-only on first save and need ID Verified to add;
  - D327's 15-minute sensitive helpdesk queues are unchanged by D481.
- **0.23 release-evidence checklist:** necessity and proportionality, the ASCCEG review of the ethnicity list, and DPIA. These are owner and legal work.
- **Not done:** the plan-lapse part of #656 (needs a trigger on plan changes); #449 voice intro; the deferred Backlog; ops issues (#396, #313, #298, #230, #119, #92, #88, #89, #127, #172); #440 (your UAT session).

## Release notes (draft for v1.3.17)

- Privacy Notice 0.23: members acknowledge it once.
- Profiles:
  - new appearance, identity and background, education, work and income details, with consent for sensitive ones;
  - intimate characteristics in Dating, for ID Verified members who opt in;
  - new relationship status and style options.
- Explore: Must have and Must not have on profile details.
- Chat:
  - albums and photos open in a viewer;
  - "Shared with" opens in a dialog;
  - Ask to see albums.
- Badges:
  - "Founding member" everywhere;
  - the card's order on profiles;
  - ID Verified waits for name and date-of-birth reviews.
- Admin:
  - a manual Photo Verified lasts 12 months;
  - name-review count and a centred dialog;
  - no surprise apply dialog after a revoke;
  - "Allow another attempt" is disabled once an attempt is allowed;
  - recent sign-in lasts 2 h (Admin, Legal, Trust & Safety) or 4 h (Support);
  - bot profiles.
- UI fixes: gender shown once, interest spacing, compact Measurements, connection rows and the connected dialog.

## End of session (30 November 2026)

- **Start:** 0 open PRs, 95 open issues, v1.3.16 on UAT.
- **End:** 15 open PRs in this repository plus swoovrcom-web #1, all base `main`, none merged. Every PR has `check.sh` exit 0 and its owned suites passing. Every Codex finding is fixed and replied to.
- **Issues:**
  - closed with evidence: #643, #543, #570, #448;
  - #657 closes with #694;
  - all 18 new issues triaged.
- **Asked:** Q203 (#705).
