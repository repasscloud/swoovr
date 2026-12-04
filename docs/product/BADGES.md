# Badges: what each one means, who earns it and where it shows

Audit for [#451](https://github.com/repasscloud/swoovr/issues/451) (epic [#444](https://github.com/repasscloud/swoovr/issues/444)), taken from the code on `main` at v1.3.15 (29 November 2026). It describes what is built. It decides nothing new: the rules come from the decisions cited. [Profile flags and modes](08-PROFILE-FLAGS-AND-MODES.md) is the earlier planning record and still holds the D55 "who versus what" boundary. Where the two differ about what is built, this page is the current one.

## How a badge reaches a screen

- **The server decides (D55, Q11/D108).** A badge comes only from application records on `member_profiles`, never from Keycloak, a token, an email domain or client input. `BadgePolicy.For` (`src/Swoovr.Domain/Accounts/MemberProfile.cs:145`) is the only place a badge is worked out. `ProfileEndpoints.Badges` (`src/Swoovr.Api/Profiles/ProfileEndpoints.cs:821`) turns its answer into `BadgeView(badge, checkedAt)`. Every member-facing response uses that pair: `ProfileCard` (Explore, Near me and Traveller Search), `PersonProfile` (`/api/profiles/{id}`), `PersonSummary` (requests, connections, chats, favourites), `VisitorCard` (Who's visiting) and `MemberAccount` (the member's own account).
- **Order.** The configured order is the `badge_definitions` table (`ProfileEndpoints.BadgeOrderAsync`, line 814; seeded founder, photo, ID, staff, bot, D74/D108). Explore cards reorder to ID, Photo, Founding, Staff, Bot (D406, `AccountText.CardBadges`). Ordering never adds or removes a badge.
- **Clients only draw.** Web components (`UI/Badge.razor`, `UI/BadgeRow.razor`, `UI/CardBadges.razor`, `Profiles/ProfileBadges.razor`) draw the `BadgeView` list they're given. Shapes and colours come from `BadgeArtwork` (D141). There is no member setting that hides a badge (Q11 rules 34, 47), and no client-side or server-side cache of badge answers: each page load asks the API again.
- **Never shown:** Admin verified (D58, `AdminVerified`), verification evidence, roles, the manual/provider distinction, and the date of birth check.
- **Official bots:** a bot gets the bot badge and nothing else, whatever its other flags say (`MemberProfile.cs:155`; Q11 rules 54, 59).

## The five badges

### Photo verified

| | |
| --- | --- |
| Meaning | Swoovr staff compared a photo of the member holding a one-time code with their public profile photos (D424). It doesn't prove ID, legal identity or age. |
| Award | **Photo check:** staff approve a Photo Identified request (`POST /api/admin/photo-verification/{id}/decision`, `src/Swoovr.Api/Verification/PhotoVerificationEndpoints.cs:161`, Support or Admin, D427). An approval is refused if the profile photos changed since the member sent the request. It sets `PhotoStatus = Verified`, `PhotoVerifiedUntil = now + 12 months` and `PhotoManual = false`, and records the matched photos (line 199). The feature is switched by `Verification:PhotoVerified:Enabled` (D452/D453). **Manual:** an Admin override (`POST /api/admin/accounts/{id}/verification-override`, `src/Swoovr.Api/Accounts/AccountControlEndpoints.cs:151`) needs a recent sign-in and a listed reason. It is audited, sets `PhotoManual = true`, and has no matched photos and no end date. |
| Expiry / removal | A matched public photo changes (removed, replaced, taken out of every mode, taken down): `InvalidateAsync` (line 274), called from `ProfilePrivacy.CaptureAsync` on every profile and photo change. Twelve months after approval: the retention run's `RetainAsync` (line 292). Admin revoke through the same override endpoint, which also clears the matches. Staff-requested reverification (D546, #836): if the member neither verifies again nor appeals within 14 days, the daily retention run ends it. A manual award is never touched by the photo-change or 12-month rules. |
| Where shown | Explore cards, the profile header and the badges dialog, chat list and chat header, requests and connections, favourites, Who's visiting and Traveller Search. Also on the member's own **Your badges**, with a check date. In the photo viewer, each matched photo says how long ago it was matched as a band ("Photo verified 1 to 3 months ago"), only while a non-manual Photo Verified stands (D546, #836; `MediaEndpoints.PhotosAsync`). |
| Label / explanation | "Photo verified" — "A person at Swoovr compared their profile photos with a photo of them. It shows when that check was done, not when the photos were taken, and it isn't a safety guarantee." Since D546 (#836) the dialog adds a band of how long ago it was awarded ("Verified less than a month ago", "1 to 3", "3 to 6" or "6 to 12 months ago"); other members never get the date (`BadgeView.Age`; `CheckedAt` only in the member's own view). |
| Verified: what the code guarantees | The badge shows only while `PhotoStatus == Verified`. A photo-check award can't be approved against changed photos, and loses the badge on the next profile or photo change if a matched photo is no longer public. It never implies ID Verified. **Not guaranteed:** that it disappears the moment the 12 months end, or when a plan lapse hides a matched photo (Findings 1). |

### ID verified

| | |
| --- | --- |
| Meaning | An approved Didit check of a government photo ID, selfie and liveness (D126, D127). Optional and free. |
| Award | **Didit:** `VerificationEndpoints.ApplyAsync` (`src/Swoovr.Api/Verification/VerificationEndpoints.cs:512`) moves the attempt forward from Didit's reported status (webhook or re-read; states never move backward). Only `Approved` maps to `Verified` (`IdVerificationPolicy.StatusFor`, `src/Swoovr.Domain/Verification/IdVerification.cs:167`). An attempt made against an old registered name never restores the badge. An under-18 result sets `Rejected` and locks the account. **Manual:** the Admin override above (`IdManual = true`). It never claims a Didit result and never verifies the date of birth (D323). |
| Expiry / removal | No automatic expiry in the beta (D129). The document expiry date kept under D191 doesn't end the badge. It's removed by an Admin revoke (`/verification/revoke`, line 435), the override revoke, a "mismatch" outcome of a registered-name review (line 406, D317/D429), or an under-18 result. |
| Where shown | The same surfaces as Photo verified, without the per-photo line. |
| Label / explanation | "ID verified" — "Their ID document was checked." The member's verification page says: "The ID Verified badge says your ID was checked; it doesn't say your profile photos show you." |
| Verified: what the code guarantees | It shows only while `IdStatus == Verified`. Pending, in review, declined, expired and abandoned show nothing. Admin verified never stands in for it (D58). A bot can't start a check (`IdVerification.cs:150`) and never shows it. |

### Founding member

| | |
| --- | --- |
| Meaning | One of the 1,000 founding places (D63, D130). |
| Award | The daily `founders allocate` job (`Founders.AllocateAsync`, `src/Swoovr.Api/Accounts/Founders.cs:94`) runs in eligibility order and needs ID **or** Photo verified at the time eligibility is stamped. An Admin exception (`POST /api/admin/accounts/{id}/founder`, `src/Swoovr.Api/Accounts/AdminEndpoints.cs:161`) needs the same verification. Both go through `GrantAsync` (line 54) under a table lock, with the 1,000 limit and one place per member. A returning founder can restore their own place with the emailed recovery code (`founder.restored`, `src/Swoovr.Api/Accounts/AccountEndpoints.cs:196`, D65). |
| Expiry / removal | Permanent by design (Q11 rule 15, D63). It doesn't depend on a paid plan or on keeping Photo/ID verified. It ends only when the account is deleted. |
| Where shown | All the surfaces above. |
| Label / explanation | "Founding member" — "One of Swoovr's founding members." The same name everywhere, including the member's own **Your badges** and the admin profile tab (D475, #658). |
| Verified: what the code guarantees | It shows only when `FoundingMember` is set, which only the grant or restore paths do. A bot never shows it. |

### Swoovr staff

| | |
| --- | --- |
| Meaning | The member works at Swoovr (D57, D134). It grants no permission and no discovery advantage. |
| Award | Only an Admin, through `PUT /api/admin/accounts/{id}/staff-affiliation` (`src/Swoovr.Api/Accounts/AdminEndpoints.cs:385`), with a listed reason and an audit record. It's refused for a bot. |
| Expiry / removal | The same endpoint turns it off. Classifying the account as a bot clears it (line 335). There is no automatic link to the staff realm or to employment records: leaving Swoovr removes it only when HR asks an Admin to do so (D134). |
| Where shown | All the surfaces above. It can't be hidden while it's on (Q11 rule 34). |
| Label / explanation | "Swoovr staff" — "Works at Swoovr." |
| Verified: what the code guarantees | It shows only while `Employee` is set and the account isn't a bot. **Process, not code:** whether it is still true depends on the HR → Admin step (Findings 4). |

### Official Swoovr Bot

| | |
| --- | --- |
| Meaning | An official Swoovr automated account, not a person (D108). |
| Award | Only an Admin, through `PUT /api/admin/accounts/{id}/bot` (`src/Swoovr.Api/Accounts/AdminEndpoints.cs:324`). It's never self-declared. A bot appears only in modes an Admin authorised for it. |
| Expiry / removal | Declassifying it, which also removes its mode and market authorisations. |
| Where shown | All the surfaces above, as the account's only badge. |
| Label / explanation | "Official Swoovr Bot" — "An official Swoovr bot, not a person." (D504, CONFIRMED, owner 1 December 2026; it was "Swoovr guide (bot)". Same grey bird, `--badge-bot`.) |
| On the bot's own profile | The grey bird sits immediately beside the visible text "Official Swoovr Bot" (`Profiles/BotOfficial.razor`, issue 763). The text names the control and the bird is decorative (`aria-hidden`), so a screen reader hears it once; it opens the same **What badges mean** dialog and replaces the badge button, so there is no second badge. |
| Verified: what the code guarantees | A bot shows exactly one badge, this one, and never Photo, ID, Founding or Staff (`MemberProfile.cs:155`). **Client gap:** an unrecognised badge value would also be drawn as this badge (Findings 3). |

## Where badges appear and what a viewer is told

| Surface | Component | What the viewer sees |
| --- | --- | --- |
| Explore cards | `UI/CardBadges.razor` | One button with the badges in D406 order. Hover, focus or tap lists each label with its meaning. |
| Bot profile header (issue 763) | `Profiles/BotOfficial.razor` | The grey bird beside the visible text "Official Swoovr Bot"; selecting it opens **What badges mean**. |
| Member profile header | `Profiles/ProfileBadges.razor` (D436, replacing D417's top-right placement) | Larger badges beside the name, each with its label on hover. Selecting them opens **What badges mean**: theirs first with "Checked {date}", then "Other badges on Swoovr", so a missing badge is explained too. |
| Photo viewer | `Profiles/PersonPhotoViewer.razor` | "Photo verified {band}" on each matched photo, for example "Photo verified 1 to 3 months ago" (D546; was "Photo verified: {date}"). |
| Chats, conversation header, requests and connections, favourites, Who's visiting, Traveller Search | `UI/BadgeRow.razor` | 16px badges after the name. Each SVG carries its label as the accessible name. There is no meaning text on these lists (see the profile dialog). |
| Own account → Verification → **Your badges** | `Account/VerificationPanel.razor` | Each badge with "checked {date}", or "No badges yet. Each badge shows one check, such as a photo or ID check." |
| Admin account → Profiles | `Admin/Components/AccountDetail/AccountProfiles.razor` | The labels the member's cards show, for staff. |
| Safety advice | `SafetyAdvice.cs` | "A badge describes one check; it does not guarantee someone's identity, intentions or your safety." |

Prototype and gallery pages (`/prototype/*`, the component gallery) draw fictional badges, always marked "(simulated in this preview)" (`Badge.razor`'s `Simulated`). They never use API data.

## Private profile completeness

What exists (D458, #448 slice 2):

- `/me/profile` → **More about you** (`src/Swoovr.Web.Client/Profiles/ProfileDetailsEditor.razor`) has one folding row per category. Each row shows "n of m answered" once at least one detail is answered. The count is worked out in the member's own browser from their own values and is never sent to anyone else.
- Every detail is optional and saves as **shown to nobody** until the member ticks modes in **Show in**. Nothing blocks using Swoovr if the profile is incomplete (#448 §2).
- Other members see only the details returned for the modes they view, in **More about me**. Empty categories are hidden and nothing shows "Not specified" (D436, D458). The response carries no total, percentage or completeness signal. Explore and discovery don't use completeness.

What is deliberately not built:

- No percentage, score, prompt, penalty, discovery effect or incentive (D458, #448 §2: "Do not introduce public profile completeness percentages, visibility penalties, discovery penalties or incentives").
- **Gentle suggestions are not built.** #448 §8 allows them ("Profile owners may see private completion suggestions, but these must never be exposed to other members"), and #451 asks for them. D458 shipped counts only. This is the one part of #451 still open.

## Findings

1. **Photo verified can show after it has ended** ([#656](https://github.com/repasscloud/swoovr/issues/656), bug). `BadgePolicy.For` checks `PhotoStatus` only, not `PhotoVerifiedUntil`. The 12-month end is applied by the hourly retention run, step 38 of a chain that returns early when an earlier step fails closed, and that is off by default in Development. So the badge can stay up to an hour past its end in normal running, and indefinitely while retention is blocked. A plan lapse that hides a matched photo also doesn't end it until the member's next profile change. The same applies to the per-photo date and the member's own status. Issue #656 also asks the owner to confirm that a manual Photo Verified never expires, and that the shared override reasons (for example "Identity confirmed by staff from an approved document") are fine for the photo badge.
2. **Two names for the founding badge** ([#658](https://github.com/repasscloud/swoovr/issues/658)). **Fixed (D475):** "Founding member" everywhere; `AccountText.BadgeLabel` now reads `BadgeArtwork.Label`, and an unknown badge value is dropped instead of being drawn as the bot.
3. **An unknown badge value is drawn as the bot badge** (#658). `AccountText.BadgeKind`, `BadgeMeaning` and `BadgeLabel` map anything unrecognised to the bot. The API sends only the five known values, so no member sees this today. It is a latent fabricated claim.
4. **The staff badge depends on a manual step** (no issue: D134 is CONFIRMED). Nothing ties it to the staff realm or employment. It stays until an Admin removes it.
5. **ID verified has no expiry** (no issue: D129 CONFIRMED "no automatic expiry in the beta"). Revisit when the beta ends. The document expiry date (D191) is already stored.
6. **No path shows a badge that was never earned.** Every badge comes from a server record that only a provider result, a staff decision with audit, or the founder allocation sets. Clients add nothing. Bots carry only the bot badge. Admin verified never shows. The gaps above are about removal timing and wording, not about awards.

## Test coverage

- `tests/Swoovr.Checks/AccountPolicyChecks.cs` (around line 45): no profile, admin verified, every non-verified status, staff alone, configured and partial order, and the bot carrying only the bot badge.
- `tests/Swoovr.Checks/VerificationChecks.cs`: a pending ID check shows no badge.
- `tests/profiles/badges.browser.cjs`: card order, the explanation tooltip, and the profile badges dialog.
- Not covered: an expired `PhotoVerifiedUntil` (#656) and unknown badge values (#658).
