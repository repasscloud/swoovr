# Overnight development report, 2–3 December 2026

## Initial state

- `main` = `07e08d2a` (v1.3.22). No open PRs.
- Next free IDs: **D523** and **Q219**.
- The owner asked for every open issue to be reviewed, a large batch built overnight, and each PR taken through Codex review (fix, resolve the thread, ask again) until Codex finds nothing more.
- Nothing is merged or deployed. Every PR targets `main`.

## Result in one paragraph

20 PRs were opened overnight: #861–#864, #866, #868–#872, #874–#880, #882, #884 and #885. Together they cover:

- 3 UI fixes;
- the Places v2 epic (#820) slices #821–#826 and #828;
- yesterday's two approved but unbuilt slices: voice introductions (#449, Q208) and "Available for…" (#59, Q210);
- the bot handoff conversation (#860);
- six discovery slices from #829: #832, #833, #834, #837, #838 and #840;
- member social links (#818).

Every PR passed `./scripts/check.sh` with the PostgreSQL persistence cases and its owned browser suites before it was pushed. Codex cleared the final head of every PR, and no review thread is unresolved. Five owner questions were raised (Q219–Q223). Each is in QUESTIONS.md and has a GitHub issue.

## What tonight did not touch, and why

- **Waiting on the owner:** Q217 #851, Q218 #857, #783 (design copy), #313/#396/#298 (owner actions), #770 (deferred).
- **Need an owner policy call first** (the issue text says so): #836 (badge transition), #841 (supersede the #49 deferral), #831 (reminder cadence; depends on #832), #830 (activity-filter privacy default), #573, #827 (partner portal, backlog).
- **Backlog or deferred milestones:** billing #788–#811, compatibility #611–#626, #35–#64, #127, #215, #259, #284.
- **Large, infrastructure or owner-gated:** the M6 launch-readiness epics and the M5 infrastructure items (#230, #376).
- **Bot epic #762:** children #763–#771 are delivered; the owner may close them. Only #860 was new work.

## Pull requests

D = decision entry in DECISIONS.md. "On #872" means the branch contains #872 and its body says which PRs to merge first.

| PR | Issue | D | Summary | Migration | Codex |
|---|---|---|---|---|---|
| #861 | #774 | — | Compact Travel visitors mode switcher | — | clean |
| #862 | #815 | — | Space under the Admin Places search row | — | clean |
| #863 | #772 | — | Archived chats / Back to Chats as small right-hand buttons | — | clean |
| #864 | #822 | D524 | International address, phone and kind normalisation (libphonenumber) | — | clean (3 rounds) |
| #866 | #821 | D523 | Server-side Google Maps place provider for staff previews (off by default) | — | clean (2 rounds) |
| #868 | #860 | D527 | A bot handoff becomes a continuous conversation with the team (Release, Close request) | BotHandoffThread | clean (5 rounds) |
| #869 | #823 | D528 | Opening hours, time zone, price level, member place card (on #864) | PlaceDetails | clean (2 rounds) |
| #870 | #449 | D525 | Voice introductions (Q208 A), behind a switch until Q219 | VoiceIntroduction | clean (3 rounds) |
| #871 | #59 | D526 | "Available for…" status and "Available now" filter (Q210 A) | AvailableForStatus | clean |
| #872 | #824, #815 | D529 | Tabbed Admin Places, place page, Google Maps prefill (on #864, #866, #869) | (from #869) | clean (4 rounds) |
| #874 | #834 | D536 | Explore filter to hide people I've declined | HideDeclinedFilter | clean (2 rounds) |
| #875 | #833 | D534 | Pause new requests per mode | ModeRequestsPause | clean |
| #876 | #832 | D535 | Pause and resume a whole mode (on #875) | ModePause | clean |
| #877 | #840 | D537 | Impersonation and stolen-photo report reasons | ImpersonationReportReasons (seed) | clean |
| #878 | #838 | D533 | Optional introduction with connection requests; Q221 | RequestIntroduction | clean |
| #879 | #825 | D530 | Link places to Google by Place ID, duplicates, manual Re-run check (on #872) | PlaceProviderLinks | clean (3 rounds) |
| #880 | #837 | D538 | Saved Explore filter presets per mode; Q223 | FilterPresets | clean (2 rounds) |
| #882 | #826 | D531 | Place ownership foundation and Admin claim visibility (on #872) | PlaceOwnership | clean (2 rounds) |
| #884 | #828 | D532 | Venue cover photos, Google photo previews, staff uploads (on #872) | PlacePhotos | clean (2 rounds) |
| #885 | #818 | D539 | Member social links and websites, each approved by a person; Q222 | SocialLinks | clean (5 rounds) |

Codex findings were checked before they were fixed. Each fix has a check that would have caught it, the thread got a reply naming the fixing commit and was resolved, and Codex was asked once more. A PR Codex had cleared was never asked again unless it was pushed to afterwards.

## Final heads at the end of the night (Codex cleared each)

| PR | Head | PR | Head | PR | Head | PR | Head |
|---|---|---|---|---|---|---|---|
| #861 | ceac37cd | #866 | 6064fbc2 | #871 | 7e373ccf | #877 | 860c9aa4 |
| #862 | 5cf70d13 | #868 | 0c58ad5c | #872 | 81a6defc | #878 | a4f4f898 |
| #863 | 138a5641 | #869 | 367c90be | #874 | 6ac7a050 | #879 | b9ce67ec |
| #864 | da10c422 | #870 | dfa6dedb | #875 | 581805c6 | #880 | 71a1fba1 |
| #882 | 47d373d2 | #884 | fe291003 | #876 | de5c6caa | #885 | b6cbdcd2 |

## Merge chain (3 December 2026, after the owner's answers)

Test-merging the night's heads one after another conflicted at 16 of the 20 PRs. To fix that, every PR from #866 onwards now **contains the PR before it** in the merge order below. Each branch merged its predecessor in (merge commits, no rebase) and resolved the conflicts, keeping both sides. Each migration was regenerated with the same name and a new id, so the ids sort in merge order. The base is still `main`, and each body starts "Merge #N first".

Every link passed `./scripts/check.sh` with the persistence database (exit 0) and its owned browser suites. Replaying all 21 merges in order on `main` (`07e08d2a`) gave **21 of 21 clean merges**.

**Chain review (Step 0b, 3 December).** After the chain was built, Codex reviewed every changed head again. It raised these, each fixed at the lowest PR that had the problem and merged forward through #887:
- Add-a-place prefill kept a phone extension, and the comparison showed RegionName (#879).
- "Available now" and mode-pause filters now apply before Explore's nearest-200 cap (#874).
- Place covers: a reconsidered cover is promoted with four-eyes; a cover taken down and later reconsidered is restored (not deleted); a replaced or withdrawn photo is refused; an old cover's image is only deleted after the change has committed (#884).
- Voice: Remove shows even without audio processing; the panel no longer sticks on "Sending your clip…" after the 30-second auto-stop (#870).

Each fix passed `./scripts/check.sh` with persistence and the affected owned suites. The heads in the table below are final: Codex cleared each one and no thread is unresolved.

**Merge each PR with "Create a merge commit" (not squash or rebase), in this order:**

| # | PR | Head | Migration (new id) | Suites run on the link |
|---|---|---|---|---|
| 1 | #861 | ceac37cd | — | (unchanged) |
| 2 | #863 | 138a5641 | — | (unchanged) |
| 3 | #862 | 5cf70d13 | — | (unchanged) |
| 4 | #864 | da10c422 | — | (unchanged) |
| 5 | #866 | b6537524 | — | swoovr-places |
| 6 | #869 | 65ccc7d9 | 20261202140654_PlaceDetails | swoovr-places, meetups-web |
| 7 | #872 | f2f64553 | — | swoovr-places |
| 8 | #879 | f7bb9b11 | 20261202223231_PlaceProviderLinks | swoovr-places |
| 9 | #882 | b264ad71 | 20261202223432_PlaceOwnership | swoovr-places |
| 10 | #884 | 91d21751 | 20261202223738_PlacePhotos | swoovr-places 235, meetups-web 135 |
| 11 | #868 | a0ea5a50 | 20261202231429_BotHandoffThread | admin-bot-handoff, bot-chat-web, admin-bots |
| 12 | #870 | c1b00230 | 20261202232203_VoiceIntroduction | media-voice, person-profile |
| 13 | #871 | c7ea74e9 | 20261202232338_AvailableForStatus | explore-cards, matching, swoovr-places |
| 14 | #874 | 4c0a25df | 20261202234028_HideDeclinedFilter | matching |
| 15 | #875 | 0bb78914 | 20261202234136_ModeRequestsPause | request-pause |
| 16 | #876 | 02098f5f | 20261202234232_ModePause | request-pause, mode-pause |
| 17 | #877 | d2a45016 | 20261202234317_ImpersonationReportReasons | report-dialog |
| 18 | #878 | 42057b60 | 20261202234502_RequestIntroduction | report-dialog, connections-requests |
| 19 | #880 | 1657a3f6 | 20261202234647_FilterPresets | matching, explore-cards, connections-web |
| 20 | #885 | d2c0a35b | 20261203001931_SocialLinks | social-links, person-profile, report-dialog, media-voice |
| 21 | #887 | 0690d43e | — | social-links, media-voice, admin-bot-handoff, report-dialog; /privacy render |

What the chain combined:
- **#879, #882 and #884 now work together.** Every place status write goes through #882's row lock. #879's row version also turns an edit that races an ownership change into a 409. The member card shows #884's cover and #882's claimed mark (new `meetups-web` check).
- **The Explore filter form** keeps Available now (#871), Hide people I've declined (#874) and the Presets menu (#880). A saved preset stores and applies both new filters, with new checks.
- **The report dialog** has photo, link, voice and profile reports. `ReportSubject` keeps Voice = 7 and adds SocialLink = 8.
- Every local database needs `./scripts/local-platform.sh up --fresh --yes`, because the migration ids changed.

## Owner answers (3 December 2026)

- **Q219 (#867) 219.1 A**, applied in #870. The voice sentence is in notice 0.26 (#887).
- **Q220 (#865) 220.1 A, 220.2 A, legal approved**, applied in #868. The follow-up sentences replace the 0.25 handoff sentences in 0.26. Whether a deleted follow-up stays in the team's copy was not answered, so it stays a DEFAULT: the copy stays for the 90-day retention.
- **Q221 (#873) 221.1 A**, applied in #878. Introductions are named in the inspection and removal paragraphs of 0.26.
- **Q222 (#883) 222.1 A, 222.2 A, 222.3 A**, applied in #885:
  - `Profiles:SocialLinks:ReviewDays` is **365** (unset means 365; 0 or a negative number turns re-review off);
  - Trust & Safety or an Admin reinstates a disabled platform.
- **Q223 (#881) 223.1 A for Plus and Premium (both paid plans)**, plus 223.2 A and 223.3 A, applied in #880.
- **#887, Privacy Notice 0.26 (D540, CONFIRMED), effective 3 December 2026:**
  - It carries the sentences from Q219–Q222. The voice, handoff-conversation and social-links production guards all open at 0.26.
  - **Q217 (#851) is still open**, so the report-images sentence is not in 0.26. `ReportImagesFrom` moved to **0.27**, so report images stay off in production.
  - UAT-OPERATIONS-SOP §10 "Feature switches" documents every switch.

## Owner questions raised tonight (all five answered 3 December)

| Q | Issue | PR | Asks |
|---|---|---|---|
| Q219 | #867 | #870 | Privacy notice wording and revision for voice introductions. Production stays off until it is answered |
| Q220 | #865 | #868 | Notice wording for sharing follow-up messages with the team (recommended A, in 0.26). A comment on the issue adds whether staff keep their copy of a follow-up the member deletes |
| Q221 | #873 | #878 | One notice sentence (0.26) naming introductions in the automated-inspection and removal paragraphs. Collection itself is already covered, so no switch was added |
| Q222 | #883 | #885 | Notice sentence and revision for social links, how often approved links are re-reviewed, and who may reinstate a disabled platform |
| Q223 | #881 | #880 | Filter presets are Plus-only under D137; confirm, or make them free |

## Things the owner should know

- **The quota in #829/#833 doesn't exist.** #833 asks to keep "the maximum 10 pending outgoing requests". No such limit exists in code, tests or decisions. The real limits are D117's 20 per rolling 24 hours, one pending request per pair and mode, and the 30-day waits. #875 leaves them unchanged. A cap on pending outgoing requests would be a new owner decision.
- **Places production stays gated on #820's legal question.** The Google provider is off by default (`GoogleMaps__Enabled=false`) and no provider payload is stored. Keeping Google photos also needs `Places__Photos__GoogleRehostAllowed=true`, which is false everywhere. Google's terms and the Place Photos billing budget are OPEN in D532.
- **Production switches that wait on a notice revision:**
  - voice introductions (`Profiles:Voice:Enabled`, Q219);
  - sharing handoff follow-ups (`Bots:Handoff:Conversation:Enabled`, Q220);
  - social links (`Profiles:SocialLinks:Enabled`, Q222).

  `HostingPolicy` refuses to start production with any of them on until the notice revision is in force. They are on locally, in UAT and in the owned runner (D321). Q221 is wording only and has no switch. Notice 0.26 (#887) carries the Q219–Q222 sentences, so all three open in production once #887 is merged and released.
- **Covers survive staff deletion (#884).** A place cover belongs to the place. Deleting the uploading staff account no longer removes it, but the rows keep that staff id, like other staff-authored records.
- **Ownership (#882):** only Admin, with MFA elevation, can assign, transfer or revoke an owner. Business gets nothing (DEFAULT in D531). The partner claim screens are #827.
- **#885 also fixes an existing reporting gap.** Before it, a traveller who could see a profile through Traveller Search before arriving couldn't report the profile or its photos. Report eligibility now uses the same rule as the profile view (`ProfileEndpoints.OpensAsync`, D448).
- **Disabled social platforms (#885):** members ask Support to review them; the account standing appeal only handles sanctions. Trust & Safety or an Admin reinstates from the new Platform restrictions tab. Q222.3 A confirmed this.
- **Re-check and ownership:** #879's re-check never writes place status, so it doesn't need #882's row lock.

## Gaps

- `check.sh` skipped the image-moderation Python tests in every run: there is no local venv.
- There is no component-test tool for the web client, so #869's PlaceInfoCard race fix is covered by code review only. The browser suite cannot trigger the race.
- #884's Google photo picker is covered by checks with a fake provider, not in a browser. The owned runner has no fake Google endpoint. No live Google call was made by any PR.
- None of this has been deployed to UAT or demonstrated there.
- Mobile is ignored, as instructed (Flutter replaces MAUI).

## Codex log

- **16:12Z:** Codex hit its usage limit. Reviews resumed at about 18:10Z; an hourly probe waited for them.
- A Claude usage limit also paused two build agents, which resumed afterwards. No work was lost.
- Finding counts by PR: #864 2, #866 1, #868 4, #869 2, #870 2, #872 3, #874 1, #879 3, #880 1, #882 2, #884 1, #885 9. All 20 heads are clean, with 0 unresolved threads, and GitHub reports each PR mergeable against `main` (still `07e08d2a`) on its own.
