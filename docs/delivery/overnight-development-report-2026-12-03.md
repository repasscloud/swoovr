# Overnight development report, 2–3 December 2026

## Initial state

- `main` = `07e08d2a` (v1.3.22). No open PRs.
- Next free IDs: **D523** and **Q219**.
- The owner asked for every open issue to be reviewed, a large batch built overnight, and each PR taken through Codex review (fix, resolve the thread, ask again) until Codex finds nothing more.
- Nothing is merged or deployed. Every PR targets `main`.

## Result in one paragraph

20 PRs are open: #861–#864, #866, #868–#872, #874–#880, #882, #884 and #885. Together they cover:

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

## Final heads (Codex cleared each)

| PR | Head | PR | Head | PR | Head | PR | Head |
|---|---|---|---|---|---|---|---|
| #861 | ceac37cd | #866 | 6064fbc2 | #871 | 7e373ccf | #877 | 860c9aa4 |
| #862 | 5cf70d13 | #868 | 0c58ad5c | #872 | 81a6defc | #878 | a4f4f898 |
| #863 | 138a5641 | #869 | 367c90be | #874 | 6ac7a050 | #879 | b9ce67ec |
| #864 | da10c422 | #870 | dfa6dedb | #875 | 581805c6 | #880 | 71a1fba1 |
| #882 | 47d373d2 | #884 | fe291003 | #876 | de5c6caa | #885 | b6cbdcd2 |

## Merge order

The branches are independent of each other except where marked "on". Every migration was generated against main's model at the time, so **after each migration PR merges, merge `main` into the next one and regenerate its migration and model snapshot** (`dotnet ef migrations remove`, then `add` with the same name). DECISIONS.md, QUESTIONS.md, STATUS.md and VALIDATION.md will conflict as text; keep both sides.

1. **UI fixes:** #861, #863, then #862. When #872 later conflicts with #862 in `tests/admin/swoovr-places.browser.cjs`, keep #872's version, because it already contains #862's spacing.
2. **Places chain:** #864 → #866 → #869 → #872. After that, #879, #882 and #884 in any order. Each is built on #872, but they have not been tested combined; run check.sh and the `swoovr-places` suite after the second and third.
3. **Discovery and member slices** (independent, any order): #868, #870, #871, #874, #875 → #876, #877, #878, #880, #885.
   - #871, #874 and #880 all touch `ModeFilters.razor` and the Explore people query. Merge them one at a time and re-run the `matching` suite.
4. After merging, run `./scripts/local-platform.sh up --fresh --yes` locally. #868's migration was regenerated in place (same id, new columns), so a database that applied the old version needs a fresh start. #885's `SocialLinks` migration was also regenerated in place.

## Owner questions raised tonight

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

  `HostingPolicy` refuses to start production with any of them on until the notice revision is in force. They are on locally, in UAT and in the owned runner (D321). Q221 is wording only and has no switch. Notice 0.26 can carry Q217 and Q219–Q222 together.
- **Covers survive staff deletion (#884).** A place cover belongs to the place. Deleting the uploading staff account no longer removes it, but the rows keep that staff id, like other staff-authored records.
- **Ownership (#882):** only Admin, with MFA elevation, can assign, transfer or revoke an owner. Business gets nothing (DEFAULT in D531). The partner claim screens are #827.
- **#885 also fixes an existing reporting gap.** Before it, a traveller who could see a profile through Traveller Search before arriving couldn't report the profile or its photos. Report eligibility now uses the same rule as the profile view (`ProfileEndpoints.OpensAsync`, D448).
- **Disabled social platforms (#885):** members ask Support to review them; the account standing appeal only handles sanctions. Trust & Safety or an Admin reinstates from the new Platform restrictions tab. This is a DEFAULT in D539, and Q222.3 asks who may reinstate.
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
