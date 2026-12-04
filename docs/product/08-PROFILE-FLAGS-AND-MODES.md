# Profile flags, badges and modes (planned)

Status: **PLANNED**, owner direction 23 October 2026. Nothing here is implemented beyond the badge visuals listed under [Current state](#current-state). The profile itself is still being defined; this document records what is decided so far and what is open, so profile work starts from it. Update it on `main` as the profile and modes are settled.

What each badge means, who earns it, what removes it and where it shows, as built: [Badges](BADGES.md) (#451 audit, 29 November 2026).

## Who versus what

CONFIRMED, owner 23 October 2026 (D55):

- **Keycloak answers "who".** It authenticates people, keeps authentication data to a minimum and manages identity: credentials, linked Apple/Google identities, sessions, MFA, passkeys and email verification. It is also the first place we catch the 18+ rule: registration requires the "I'm 18 or over" confirmation (D40, D43).
- **The Swoovr database and API answer "what".** What someone can do, how their profile appears and which flags they carry are application records, keyed by the account's `(issuer, subject)` (see [Keycloak integration design](../architecture/KEYCLOAK-INTEGRATION-DESIGN.md)).
- **Profile flags live on the profile in the application**, never in Keycloak: not as realm roles, groups, user attributes or token claims.
- **The API decides which badges a viewer sees.** Opening someone's profile returns the badges to show; web and mobile only draw what the API returns and never work a badge out from a token, email domain, linked identity or client input.

## Flags

| Flag | Meaning (working) | Set by | Badge (UI-STYLE.md, brand-colours.json) | Status |
| --- | --- | --- | --- | --- |
| Founding member | One of the first 1,000 founding members, activated after onboarding and Photo and/or ID verification; permanent even without a paid subscription (Q08, D63) | The application, from the founding programme | Gold bird `#D4AF37` ("Founding member", D475) | CONFIRMED (D63) |
| Photo verified | Profile photos matched to a verification photo; does not prove age | The application, after a photo check; process OPEN | Blue `#087CFA` portrait with tick | Badge drawn; check OPEN |
| ID verified | Government ID and age checked | The application, from Didit's outcome (D126; Stripe Identity in D40 is superseded) | Teal `#00AAA0` card with tick | Built in test mode (slice P, D155); revocable by an admin (D128) |
| Admin verified | Backend only. A Swoovr admin confirms something in person, for example an employee account or someone met in person whose age was checked (CONFIRMED, D58) | A Swoovr admin, recorded and audited in the application | **No badge.** Never shows or implies ID verified, because no identity provider checked and stored ID | CONFIRMED (Q11, 24 October 2026: internal trust review, valid until revoked, never public) |
| Bot account | An automated Swoovr account (for example a guide) | The application; never self-declared | Silver bird `#C0C0C0` ("Official Swoovr Bot", D504; on the bot's profile the bird sits beside that visible text) | Badge drawn |
| Employee account | A RePass Cloud / Swoovr employee | The application, from the staff record (staff realm invitation, D31) | Ruby bird `#E0115F` ("Swoovr staff") | CONFIRMED (D57) |

Bot profiles (issue 763, D505 DEFAULT): an official bot's profile shows its photo (or the grey-bird tile when it has none), the bird
beside the visible "Official Swoovr Bot" (D504, CONFIRMED), and only what an Admin wrote in Admin → Bots → Profile: a headline
(up to 80 characters), a short bio (160), a description (1,000), the languages it answers in and what it can help with (closed
lists). Plain text only. It never shows the human-only facts: no age, distance, gender, orientation, pronouns, verification,
online status, trips, profile details or "looking for". A bot has one photo for every mode, checked like a member's photo and
shown only once it passes; Admin uploads, replaces and removes it. Display name, modes, markets and the welcome stay where they
were; mode-specific greetings are issue 761.

Rules (DEFAULT unless marked):

- Each badge describes **one** check or fact, never a general endorsement or a safety claim ("Each badge describes one check, not a general endorsement").
- A badge never grants a role or permission (CONFIRMED in [identity, trust and safety](04-IDENTITY-TRUST-AND-SAFETY.md)). An employee badge is display only; staff access still comes from the staff realm plus the application's role records.
- A verification badge shows only while its status is *verified*. Pending, needs action, rejected and expired/recheck show nothing publicly (statuses from [identity, trust and safety](04-IDENTITY-TRUST-AND-SAFETY.md)).
- Where the API provides it, the profile shows when each check happened ("Checked 17 Oct", reference screen 10).
- Badges sit right after the name, 16 px on tiles and lists and larger on the profile page, with the same colours in every scheme and mode (UI-STYLE.md).
- Fictional and prototype people may show badges only when labelled as simulated.
- Not every flag has a badge: admin verified is backend only (D58).

## Modes

CONFIRMED, owner 23 October 2026 (D92; full rules in [Q12 — Connection modes, discovery and Travel state](../delivery/QUESTIONS.md#q12--connection-modes-discovery-and-travel-state)). Connection modes say **why** someone wants to connect; Travel says **where** they want to be discovered. The two are independent.

### Connection modes

Swoovr has four connection modes: **Dating, Friends, Activities and Business**. No other connection modes exist.

- **Several at once.** A member may turn on any combination of modes. Turning one on or off never changes the others.
- **Independent per mode.** Each mode keeps its own discovery preferences, filters, compatibility criteria and profile visibility, and has its own intention chips. Discovery respects the selected mode and the preferences of both members.
- **Intention chips are configured per mode.** CONFIRMED, owner 24 October 2026 ([Q16](../delivery/QUESTIONS.md#q16--mode-specific-intention-chips-and-selection-limits), D106): ten chips per mode, forty in all, up to five per mode. Chips never exclude anyone from discovery on their own. A chip retired after a member picked it stays stored and hidden and never blocks a save (D113, DEFAULT).
- **One identity.** Every mode runs on the same account and core profile. No separate accounts or duplicated profiles per mode, and switching mode never bypasses a block.
- **Data-driven.** Modes have stable internal identifiers, separate from their display labels. Labels, order, availability and presentation are configuration, not code.
- **Segmented control.** The primary segmented control shows the four modes: Dating, Friends, Activities, Business. Travel never appears in it.

### Travel

Travel is an optional, independent **discovery state**, not a fifth mode. It changes where a member can be discovered, across whichever modes they have on, without changing their modes, profile, compatibility criteria or preferences. It lets a member be discovered in a destination before arriving.

- **14-day limit.** Travel for a single destination can be switched on or scheduled up to 14 days before the planned arrival. It never gives open-ended visibility somewhere else.
- **Multi-city itineraries.** A member may plan several destinations. Later destinations in the same itinerary may fall beyond the 14-day limit. Each destination records its location, arrival date, departure date and discovery period, and can be managed on its own. Contradictory or unlimited destinations are refused.
- **Cancel any time.** A member can turn Travel off, cancel an itinerary or remove one destination at any time.
- **Arrival and expiry.** On arrival, discovery moves to the member's actual location, within their location permissions and privacy settings. When a destination's period ends, remote discovery there stops automatically unless another valid destination applies.
- **Shown as travelling.** A profile found through Travel says the member is travelling or planning to visit, never that they are already there. Exact dates and precise locations are shown only as far as the member's privacy settings allow.
- **No bypass.** Travel never overrides blocks, account restrictions, moderation, age or verification requirements, mode eligibility or any other discovery safeguard. Pre-arrival messaging follows D60: locals may start conversations; travellers may reply but not start one before arrival.
- **Own interface.** Travel has its own screen for choosing destinations, managing the itinerary, scheduling and cancelling, separate from the segmented control.
- **Server-side.** Itinerary checks, the 14-day limit and its multi-city exception, activation and expiry are enforced by the application, not the client.

### Travel as built (slice M, 24 October 2026)

Q17 and the follow-up answers (D107, D109–D111) are built as described in D120–D122: GeoNames city search, a private home city, unlimited trips with a lifecycle (planned, visible, expired, cancelled), itineraries of back-to-back stops that open together, overlap refusal for visible trips, and the destination feed in which locals of an open market (only Adelaide) see visiting travellers and may send them a request. Travellers get no feed of locals.

**Home discovery is local (Q24, D125, D146; slice O, built 25 October 2026).** Explore, another member's profile and a connection request reach only people whose home city is in the viewer's own open market (Beta or Active), or official bots an admin assigned to that market (`*` for every open market). The server works out each member's home market from their home city and the market's areas and never returns it. A member with no home city gets 403 `home-city-required`; outside every open market, in a planned or suspended market, or in a mode the market doesn't offer, 403 `market-not-open` with an option to register interest (`PUT /api/me/market-interest`). A profile also opens for a pair with a pending or accepted request in any mode, and for a local looking at a traveller visiting their market; a request also goes from a local to such a traveller (the visit is attached) and between two people already connected in another mode. Everything else about another member is the same 404 as anything not available. Moving the home city into a different market waits 30 days after the last such move (403 `home-market-locked`). Admins configure markets (`GET/PUT /api/admin/markets/{id}`: name, status, areas, modes) and bot markets (`PUT /api/admin/accounts/{id}/bot-markets`) without a release. Admin → Bots creates a bot profile that can never sign in, and each account's Verification section marks or unmarks a bot and sets its modes and markets (DEFAULT, D483, #683). Before 25 October 2026 Explore was not market-scoped (D101, D122), contradicting Q07 rule 2, Q17 and D60; slice O restores the design.

**Traveller destination search: prerequisite only (Q17 rules 33–36, not built; built in slice T per Q41, D142).** A future `GET` search for locals in a destination must take the id of one of the caller's own trips, not a free city. It is allowed only while that trip is not cancelled or expired, has both dates and references the destination's GeoNames id, and its city is in an active market. It must apply the same account, mode, block and moderation rules as Explore, and it must never add its results to the normal Explore feed. Without such a trip the answer is the same 404 as for anything not available.

**Active location (D352, built 8 November 2026, #280).** A trip has two independent pre-arrival choices: "Let people there discover me before arrival" (`visible`) and "Discover people there before arrival" (`discoverBeforeArrival`, on by default). Traveller Search no longer needs a visible trip; the second switch applies only before check-in. Once checked in (D149), the most recently checked-in live trip's market is the member's active location: Explore (`ExploreResult.visiting`) lists that market's people, and its locals see the traveller in Explore as well as the visitors feed, marked `visiting`, once per feed. The active location is computed on each request and never written to the home city or home market, so it uses no home-city change, and the home city becomes active again when no checked-in trip remains. While either member is away, Explore shows no home-city band (`unknown` when both show distance) and doesn't apply the home-city distance filter. Traveller Search follows the same rule.

**Near me location store (D348, built 8 November 2026, #278).** `PUT /api/me/location` accepts one device reading while Near me is open. It must be at most two minutes old, accurate to 2 km or better, not 0,0, at most one every five minutes, and not imply moving faster than 900 km/h. It answers with the open market the member is in (`presentIn`) and when the reading stops being used. The API keeps only the latest reading: snapped to a ~500 m cell, sealed with `Location:Keys`, and never a history. It is used for exactly two hours from when it was taken, never if it was taken before the member's latest "sign out everywhere", and a five-minute purge (also `location purge`) deletes it. Turning "Appear in nearby searches" off, `DELETE /api/me/location`, a sanction and a deletion request delete it at once. The data export says only when a position was stored and until when.

**Near me discovery and presence (D346, built 8 November 2026, #279).** `GET /api/explore?mode=&scope=nearMe` needs a fresh reading (`409 location-required`) inside an open market that offers the mode (`403 market-not-open`). It lists that market's people by home city, plus members present there by GPS who have "Appear in nearby searches" on (checked at query time), under Explore's account, mode, block, sanction, reciprocity and filter rules. The distance filter applies to members appearing by GPS. GPS bands need the person appearing and showing distance and the viewer showing theirs; `nearby` needs both readings fine (250 m) and at most 15 minutes old, otherwise `unknown`; the market's locals by home city get no band in Near me. Results put the nearest visible band first. Physical presence also opens profiles and requests: both members are in the same open market by home or presence, and the person's presence counts only while they appear. There is no trip and the home city is untouched. Presence ends two hours after the reading.

Not built: arrival changing discovery to a device location (Q23), traveller search (above), any mobile app (the MAUI app was removed, D520; Flutter comes after the web).

### Location redesign (decided 8 November 2026, not built)

[#257](https://github.com/repasscloud/wanderconnect/issues/257); D345–D351. All questions are answered. Implementation: [#275](https://github.com/repasscloud/wanderconnect/issues/275), [#276](https://github.com/repasscloud/wanderconnect/issues/276), [#277](https://github.com/repasscloud/wanderconnect/issues/277), [#278](https://github.com/repasscloud/wanderconnect/issues/278), [#279](https://github.com/repasscloud/wanderconnect/issues/279), [#280](https://github.com/repasscloud/wanderconnect/issues/280), [#281](https://github.com/repasscloud/wanderconnect/issues/281), [#282](https://github.com/repasscloud/wanderconnect/issues/282), [#283](https://github.com/repasscloud/wanderconnect/issues/283), [#284](https://github.com/repasscloud/wanderconnect/issues/284) (web and API first; MAUI is #284). Release waits for Privacy Notice 0.20 ([#283](https://github.com/repasscloud/wanderconnect/issues/283)).

- **Home City.** CONFIRMED: Home City stays the registered market and is never changed by GPS.
- **Explore.** CONFIRMED: Explore gets a **Home market / Near me** control.
  - Home market is today's Explore and the default.
  - Near me needs a fresh device reading. While the reading is fresh, the member is *present* in the enabled market they are in, and can discover and contact people there without a trip (D346).
- **Location sources.** CONFIRMED: there is no manual location and no IP fallback.
- **Travel and Near me.** CONFIRMED: Near me presence never creates or confirms a trip, and D149 arrival is unchanged.
- **Privacy settings.** CONFIRMED: "Appear in nearby searches" and "Show my approximate distance" are independent and off by default.
- **Distance.** Distance bands become an enum with a GPS or Home City basis (D348). Free members get 5–50 km distance filters, and paid tiers also get 100/250/500 km (D347).
- **Area.** CONFIRMED: Area is removed from the schema, screens and contracts (D350).
- **Home City check.** CONFIRMED: about every 30 days, for members who shared GPS, sufficient evidence of mostly being outside the Home City vicinity creates an internal Zammad support item. Support may suggest updating the Home City. It is never a sanction (D349; vicinity: 25 km around the Home City, configurable).
- **Home City check (built 9 November 2026, #281; details DEFAULT D354).** Accepted device readings set a daily home, away or excluded outcome (no coordinates; 35 days). An hourly job checks each 30-day period and keeps count-only results for 12 months. A suggestion creates one internal-note item in Zammad's "Home City checks" group, which the member sees only once Support replies (closed + 6 months). Support, Trust & Safety and Admin can set "Don't suggest before" on the Account overview. The D150 three-checks flag, its admin clear route and IP evidence are retired.
- **Travel.** CONFIRMED: two independent pre-arrival choices. While a trip is active, the most recently checked-in trip's destination is the active discovery location (Explore and the visitors feed there, marked as visiting), and the Home City comes back when none is active (D352).
- **Release.** Privacy Notice 0.20 is approved (D351). Near me, stored location, GPS bands and the Home City check ship only with its publication and only when their behaviour matches the wording.

### Earlier names

**Connect**, **Friends & company** and **Travel & exploring** were the [product brief](01-PRODUCT-BRIEF.md)'s original context labels. They are legacy names, not extra connection modes. "Dating, Friends, Activities" on the reference screens was a placeholder set, now replaced by the four modes above.

Built on 23 October 2026 (slice I, D99–D105): mode records with stable ids and configurable labels, members' per-mode settings (on, visible, intentions), the shared core profile (display name, area (removed 8 November 2026, D350), about), Explore for one mode and another member's profile in shared modes, on the web in Interactive WebAssembly. Built on 24 October 2026 (slice J, D106, D113): the forty chips seeded with fixed ids, the "n of 5" picker on the web profile page, chips on Explore tiles and person pages. Built on 24 October 2026 (slices K–M): badges for others, staff and bots in discovery, connection requests and blocks, and Travel (see above). Not built: per-mode filters and compatibility criteria, traveller search (Q17 rule 36), and in the app the person pages, Connections lists, blocking, badge artwork and itinerary choice (slice N, D123, built the Profile, Explore and Travel tabs).

## Current state

- Web: `src/Swoovr.Web.Client/UI/Badge.razor` (moved from `Swoovr.Web/Components/UI` on 23 October so WebAssembly pages can use it) draws photo verified, ID verified, founding, staff and bot badges with fixed `--badge-*` colours. The fictional people preview shows a "simulated" ID badge only. Admin verified has no badge by design (D58).
- Slice K (24 October 2026, D108, D114–D116): other people's badges on Explore tiles and person pages (`BadgeRow`), several at once in the order held in `badge_definitions`; staff in discovery; bots only in admin-authorised modes with only the bot badge; admin routes for bot classification, bot modes and staff affiliation. Photo/ID verification and staff-report moderation are not built (Q04, Q20).
- MAUI (slice S, 26 October 2026, D163; the app was removed by D520): badges drawn from the same shapes as the web (`Swoovr.Client/BadgeArtwork`) in the `Badge*` colours from `Colors.xaml`, on Explore, person pages, Connections and the account screen.
- Modes (slices I, J): `connection_modes`, `mode_intentions` (forty chips, D106), `member_modes`, `member_mode_intentions`; routes `/api/modes`, `/api/me/profile`, `/api/me/modes/{id}`, `/api/me/modes/{id}/requests` (D534 pause new requests), `/api/me/modes/{id}/pause` (D535 pause a mode), `/api/explore`, `/api/profiles/{publicId}`; web pages `/me/profile`, `/explore`, `/people/{id}`. Others' badges are returned since slice K.
- API: `member_profiles` stores the flags, verification statuses and optional DOB/age (D69, D70); `BadgePolicy` returns the badges to show (D74) and `/api/me` returns the member's own. Founding status is granted by an admin route and restorable with the recovery token (D79–D81); Admins grant or remove it from the admin Verification section with a written reason (D471). Other members' profiles open through `/api/profiles/{publicId}` (slice I); bot and staff-affiliation admin routes exist (D115). No photo/ID verification integration, Admin verified review route or other flag-setting admin routes yet.

## Open questions

- **Q11.** ANSWERED, owner 24 October 2026 (D108); see [Q11](../delivery/QUESTIONS.md#q11--profile-flags-verification-badges-founding-membership-staff-affiliation-and-official-bots).
- **Q12.** ANSWERED, owner 23 October 2026 (D92): four connection modes and Travel as a separate discovery state; see [Q12 — Connection modes, discovery and Travel state](../delivery/QUESTIONS.md#q12--connection-modes-discovery-and-travel-state). The intention chips were set on 24 October 2026 (Q16, D106).

### Filters, identity and matching as built (slice R, 25 October 2026)

D137–D140 are built as described in D157: a required, never-shown date of birth with the age shown unless hidden; gender, pronouns and orientation (each optional and separate, orientation never used for matching); Dating's reciprocal "show me"; per-mode filters (age range, required chips any or all, excluded chips that work both ways, ID Verified only, Photo Verified only (D486 DEFAULT, #718: a current badge only, never one past its 12-month end), visitor visibility) and two Plus filters (distance between home cities, most in common first) answered by the entitlement service (D151). Since #276 (D348, 8 November 2026) distance bands are optional: members choose "Show my approximate distance" and "Appear in nearby searches" (`GET/PUT /api/me/location-settings`, both off by default). A band appears only when both members show their distance, and it is labelled "Home cities 10–20 km apart". Since #275 (D347, 8 November 2026) the distance filter is available to every tier: Free chooses 5, 10, 25 or 50 km, while Plus and Premium also choose 100, 250 or 500 km. A lapsed paid member's saved wider distance applies as 50 km until they upgrade. The page is **Me → Who I'd like to meet** (`/me/matching`). Owner answers on 26 October 2026: "Prefer not to say" is never a "show me" option and never hides someone by itself; "Another gender" is an inclusive "show me" category (D161); every member needs a date of birth and may hide their age while still matching age ranges (D162). Not built: height, body type, lifestyle, education, profession and the weighted compatibility algorithm (later, D140). Saved filter presets per mode (D538, #837): up to 5 private, named presets in each mode (saving one is part of Plus and Premium, D137 and Q223 CONFIRMED; saved ones stay usable after the paid plan lapses), saved from the form and applied as unsaved changes; applying checks today's filter fields and plan, narrows or leaves out what no longer applies and says so, and never broadens silently. Presets are never shared and never affect ranking.

### First sign-in onboarding (issue 389, D382, 19 November 2026)

After account setup (D342), new members (and existing accounts without the completion flag) go through six profile steps on `/welcome`: display name and home city; about me (optional, with consent to show it in every mode); up to 10 photos, or a text picture ("What would you like your picture to say?", up to 100 characters, drawn as a text tile, never an AI image); connection modes (at least one); gender, pronouns, orientation and what shows; and Dating "show me" when Dating is on. Gender adds Trans man and Trans woman ("Man" and "Woman" in "show me" include them, Q181.1 DEFAULT); pronouns are a list plus Self-describe (50 characters) with their own **Show my pronouns** switch; orientation is "Not set" by default and never used for matching. The steps are recorded by the API, so a member resumes where they left off, then lands on the first enabled mode's Explore. Q181 ([#390](https://github.com/repasscloud/wanderconnect/issues/390)) holds the open choices.

### Profile section order and accent (issue 573, D500, 1 December 2026)

In Your profile → Profile layout a member orders the cards under their profile's header with Move up and Move down buttons (keyboard operable, focus stays on the moved card; no drag-only control) and can Reset to the default order. The cards are Prompts, Appearance, Intimate characteristics, Relationships & dating, Family & home, Lifestyle, Personality & social, Interests, Identity & background, Education & work, Communication, Availability & travel, More details and Here for (the modes card), in that default order. The hero (photos, name, badges, facts, the Message or Connect action, the favourite star and the ⋯ menu with Report and Block, About me, key facts and Looking for) never moves. Ordering never shows a card: each card still appears only when it has something this viewer may see.

The member may also pick a header accent: None (the default) or one of the eight colour schemes from `docs/design/themes.json`. Other members see it as a band above that profile's header, in the scheme's accent for the viewer's own light or dark mode. It is a decoration only (never text), never changes the viewer's scheme or any global token, and isn't a brand colour (AGENTS.md). `PUT /api/me/profile-layout` with `{sectionOrder, accent}` replaces both (only known card keys, each once, missing keys follow in the default order; null resets; only a themes.json scheme id); `/api/me/profile` and `/api/profiles/{publicId}` return them (the full order or null, so the order never says which cards are filled in). Stored as nullable `member_profiles.section_order` and `profile_accent` (migration `ProfileLayoutPrefs`), in the data export and deleted with the account. Video introduction, profile translation and profile sharing remain deferred in #573.

### "Available for…" (Q210 A, D526, 3 December 2026; part of #59)

In Your profile → Available for… a member says they're free to meet: for **2 hours**, **until midnight** or **this weekend** (ends Sunday 23:59 local; on a weekday it means the coming weekend and shows at once). They tick the modes it shows in (none preselected, so never Dating unless they pick it) and can **End now**. The server works out the end in the member's time zone: an active checked-in trip's destination, otherwise the Home city, otherwise UTC (`GET/PUT/DELETE /api/me/availability`).

Others see it only in a picked mode and only where the member is already shown: a small "Available" pill on the Explore card (and Traveller Search tile), and a line on the profile ("Available until 9:30 pm", in the reader's own time). Explore's filters have **Available now** on every plan (viewer-only). An ended status is never shown or matched; a 15-minute sweep deletes it. It is deleted with the account, included in the member's export, and not kept in profile versions. Only this part of #59 is built: open invitations, shared planning, travel and professional introductions are not.

### Hide people I've declined (issue 834, D536, 3 December 2026; part of #829)

A member can tick **Hide people I've declined** under *Not for me* (Who I'd like to meet and the Explore filters dialog), separately in each mode. It is off by default. When on, Explore in that mode leaves out people who sent the member a request in that mode that the member declined. Only declines count: withdrawn, cancelled, ended and disconnected requests do not, and nothing ever shows whether someone declined the member. A newer pending or accepted request between the two in that mode shows the person again. The filter changes who is listed, never the order; the hidden person still sees the member; blocks still apply. Unticking it and saving shows everyone again. If a declined request is deleted (with either account), the person shows again.

### Profile freshness and review reminders (issue 835, D542, 4 December 2026; part of #829)

A person's profile shows one coarse line about when they last changed what the viewer can see there: **Profile updated in the last month**, **in the last 3 months**, **in the last 6 months** or **more than 6 months ago**. It replaces D436's exact "Profile updated {date}"; the API returns only the band (`PersonProfile.Updated`: `month`, `3-months`, `6-months` or `older`), never a date or time. Its tooltip says it doesn't say when any photo was taken. Only the member's own meaningful edits count, and only what that viewer can see in the modes shown to them: saves that change nothing, edits to a hidden mode or another mode, settings nobody sees, staff moderation, an Admin's edit and the system's own changes (screening, preservation) never move it. Each profile version records who made it (`profile_versions.origin`: member, staff or system). The band has no effect on Explore, ranking, filters or visibility. Official bots show no band.

The member's own private stamp (`member_profiles.public_content_updated_at`) moves on the same meaningful edits in any visible mode, and on gender, pronouns, age or orientation as shown. Your profile shows their own band. Once nothing has changed for 180 days (`Profiles:Freshness:ReminderDays`; 0 turns reminders off), the notification sweep writes one private reminder ("It's been a while since you updated your profile. Check that your photos and About still feel like you."), opening Your profile; push and email follow the member's switches and quiet hours, and the new **Profile review reminders** switch (Me → Notifications, on by default) stops them altogether. One reminder per stale update: the next comes only 180 days after a later update. Updating marks an unread reminder read and drops it from the centre. The stamp and the switch are in the data export and deleted with the account.
