# Overnight development report, 3–4 December 2026

## Initial state

- `main` = `eaea201f` (v1.3.23). One open PR: #897 (Q224, docs only).
- Next free IDs: **D541** and **Q225**.
- The owner asked for every open ticket to be reviewed, a plan for everything buildable, and PRs taken through Codex review (fix, resolve the thread, ask again) until Codex finds nothing more.
- Owner answers given in session, 4 December:
  - #830, #831 and #836: the issue-proposed defaults are CONFIRMED.
  - #841 is not confirmed, so it stays blocked.
  - #573 is sharing only. Video and translation became follow-up issues.
- I merged and deployed nothing. The owner merged nine of tonight's PRs during the night (listed below).

## Result in one paragraph

Tonight's work produced 17 PRs (#897, #901–#912, #914, #916, #918, #920), covering:
- triage of the new issues (#889–#895) and Q224;
- Admin fixes from the UAT feedback (social links, Bots, bot insights, the bot conversation page);
- ClamAV and ops work: outdated-database detection, the Alpine image, the UAT mail sender and `security.txt`;
- the start of `docs/sop/`;
- private profile sharing;
- a five-link migration chain for epic #829: profile freshness, post-meet-up feedback, activity filters, inactivity reminders and Photo Verified age.

Every PR passed `./scripts/check.sh` with the PostgreSQL persistence cases (exceptions are under Gaps) and its owned browser suites before it was pushed. Four owner questions were raised (Q226–Q229). All four ask for Privacy Notice 0.27 wording, and each chain feature that needs one stays off in production until it is answered. The final Codex state of every PR is in the table below.

## Housekeeping (no code)

- **Triaged** #889–#895 and #818. Q224 (#896) was raised for #893's photos and quick links (PR #897).
- **Closed as delivered:**
  - #763–#769 (D505–D510)
  - #761 (copy seeded; the LLM part is in #770)
  - #818 (#885, D539)
  - #449 (#870, D525)
- **New follow-up issues:**
  - #898: voice transcription, captions and Flutter recording
  - #899: profile video introduction
  - #900: profile translation (backlog)
- **Issue updates:**
  - Corrected the cause on #891: radios named `action` shadow `form.action` in an enhanced form.
  - Refreshed #92's checklist.
  - Recorded the owner's decision on #830, #831 and #836.
  - Noted #841 as still blocked.

## Pull requests

| PR | Issue | D | Summary | Migration | State |
|---|---|---|---|---|---|
| #897 | #896 | — | Q224 in QUESTIONS.md | — | merged |
| #901 | #313 | (D368) | UAT mail template sends as support@swoovr.com; D358 marked superseded | — | merged |
| #902 | #891 | — | Social-link decision 404: radios renamed `decision`, LeCase/StaffAccount/AccountEnforcement fields renamed. `FormFieldNameChecks` fails any enhanced form with a field named `action`, `method`, `target`, `submit` or `elements` | — | merged |
| #903 | #89 (part) | D549 | `/.well-known/security.txt` (Contact support@swoovr.com, Expires +180 days); `/security.txt` redirects | — | open, Codex clean |
| #904 | #892, #895 | D552 | Bots and Conversation flows: dialogs, tabs, searchable market picker, Used-by count | — | open, Codex clean |
| #905 | #376 | D548 | Outdated ClamAV database (built ≥ 72 h ago) reported apart from updater errors | — | merged |
| #906 | #893 (1–4) | D541 | Bot request on its own `/bot-conversations/{id}` page; waiting card at most once | — | open, Codex clean |
| #907 | #894 | D551 | Bot insights: stat tiles and grouped summaries (By bot, By mode, Top topics) | — | merged |
| #908 | #889, #890 | — | Social links: attention badge, tab counts, review dialog | — | merged |
| #909 | #595, #188 | — | `docs/sop/`: Admin site-banner SOP with screenshots; step-by-step check of #188 against UAT Zammad | — | merged |
| #910 | #573 | D547 | Private profile share links `/p/{token}`, open only to viewers already allowed to see the profile in that mode | — | merged |
| #911 | #230 | D550 | Swoovr's own ClamAV 1.5.4 image on Alpine, used locally; publishing workflow fully commented; UAT switch documented | — | merged |
| #912 | #835 | D542 | Coarse "updated" band; private profile review reminders | 20261203235033_ProfileFreshness | open (C1) |
| #914 | #839 | D543 | Private post-meet-up feedback, separate from reports; Q226 | 20261204014138_MeetupFeedback | open (C2) |
| #916 | #830 | D544 | Explore activity filter (opt-in), recent-activity band; Q227 | 20261204021605_ActivityFilters | open (C3) |
| #918 | #831 | D545 | Private reminders while a member is away (30/60/90/180 days); Q228 | 20261204023317_InactivityReminders | open (C4) |
| #920 | #836 | D546 | Photo Verified age band, staff-requested reverification with grace and appeal, outdated-photo review; Q229 | 20261204030135_PhotoReverification | open (C5) |

The owner merged #897, #901, #902, #905, #907, #908, #909, #910 and #911 during the night. Branches were then brought up to date by merging `main` into them.

## Merge order for what is still open

Independent; any order: **#903, #904, #906.**

**The chain: merge in this order, with "Create a merge commit".** Each link contains the one before it, and its body starts "Merge #N first".

| # | PR | Head | Migration |
|---|---|---|---|
| 1 | #912 | `fe0fa832` | 20261203235033_ProfileFreshness |
| 2 | #914 | `9d66287a` | 20261204014138_MeetupFeedback |
| 3 | #916 | `af520f9b` | 20261204021605_ActivityFilters |
| 4 | #918 | `9ce1f828` | 20261204023317_InactivityReminders |
| 5 | #920 | `12ebaf57` | 20261204030135_PhotoReverification |

After merging, run `./scripts/local-platform.sh up --fresh --yes` locally (five new migrations).

## Owner questions raised tonight

Every one asks for a Privacy Notice 0.27 sentence. Q217 (#851) already points at 0.27, so one revision can carry all five. Until 0.27 is in force, `HostingPolicy` refuses each switch on any host other than UAT. A check fails if 0.27 is published without the sentence.

| Q | Issue | PR | Switch (on locally and in UAT) |
|---|---|---|---|
| Q226 | #913 | #914 | `Meetups:Feedback:Enabled` |
| Q227 | #915 | #916 | `Explore:Activity:Enabled` |
| Q228 | #917 | #918 | `Notifications:Inactivity:Enabled` |
| Q229 | #919 | #920 | `Verification:PhotoVerified:Reverification:Enabled` (the age band itself is not gated: it shows less than before) |

Q225 and Q230 were reserved and not needed. #835's band is a coarse, public-content-only signal covered by notice 0.26, and #573's sharing stores nothing new.

## Things the owner should know

- **Builder DEFAULTs worth a look** (all in DECISIONS.md):
  - **D542:** hiding a mode, or adding or removing only a hidden mode, never counts as a profile update. Only a change in what viewers actually see stamps the band.
  - **D544:** activity filters are mutual. A member can use Online now or a day window only while their own matching switches are on. Recent activity is stored as a UTC day only, so bands change at UTC midnight.
  - **D545:**
    - Inactivity counts from the existing `last_seen_at`, so a page left open (background polling) counts as active.
    - At most one of the inactivity and profile-review reminders goes out in any 14 days.
  - **D546:** age bands are under 1, 1–3, 3–6 and 6–12 months, with a 14-day grace period and at least 7 more days after an upheld appeal. Only Admins can request reverification of staff-affiliated members.
  - **D541:** on locked (resolved) requests, D511's "Draft a flow answer" button was kept, because it edits the flow draft, not the chat. Say if it should go.
  - **D551 (bot insights):** a group sum next to its detail rows can reveal a suppressed 1–4 value by subtraction. That was already true of D511's totals. Complementary-cell suppression would be a follow-up.
  - **D552:** the second Bots tab is "Listed nowhere" (no mode, no market, or an inactive account).
- **#911:** UAT still uses the Debian ClamAV image until the image is published to GHCR. The steps are in UAT-OPERATIONS-SOP.
- **#906:** the photos and quick links from #893 (items 5–6) wait for Q224 (#896), then become a follow-up PR.

## Owner to-do

- Answer **Q224** (#896), **Q226–Q229** (#913, #915, #917, #919), **Q217** (#851) and **Q218** (#857). Then publish Privacy Notice 0.27.
- **#841:** decide whether to supersede the #49 deferral.
- **#783:** copy the marketing `design/` files.
- **#770:** ADR review. **#771:** UAT sign-off.
- **#396, #298:** owner actions.
- **#230/#911:** publish `ghcr.io/repasscloud/swoovr-clamav` and switch UAT.
- **#188:** run the SOP in `docs/sop/` against UAT Zammad.
- **#84:** run `evidence seal-reports` once on UAT.

## Gaps

- **Postgres contention.** Several sessions ran `check.sh` against the same local Postgres at once. The persistence run uses `Pooling=false`, which left about 5,000 sockets in TIME_WAIT on port 5433. That caused intermittent Npgsql `EndOfStreamException` failures while opening connections, each in an unrelated check. Every affected PR was rerun until clean, except:
  - **#920:** one persistence run at `3722d5cd` (after merging #918) stopped in `UncoveredRoutePersistenceChecks` (line 413) while other sessions shared the database. Run alone on 6 December at `12ebaf57`: `check.sh` exit 0 with 2,406 PostgreSQL persistence cases.
- **Process restart at about 03:00.** The agents running at the time stopped. Their worktrees were kept, and the work was resumed from git: C5's partial build was reviewed and finished. Nothing pushed was lost.
- **Not run:** the meeting-safety browser suites (`meeting-flow`, `meeting-isolated`) for #914. The session-question change is covered by domain and persistence checks.
- Push and email for the new reminders were checked by persistence tests, not on a real device.
- **#914:** answering a question dismisses every linked session's own question. That is covered by code review only.
- **D543:** a safety session not linked to a meet-up still decides its own question by current status, so a help request followed by expiry would still show that question. This predates tonight.

## Codex log

Codex was asked again after every fix and after every head change. A merge-only head change (`main`, or the link before in the chain) counts as clean when the PR's own code was already clean.

| PR | Rounds with findings | Clean at | Notes |
|---|---|---|---|
| #897, #901, #902, #903, #905, #907, #908, #909, #910, #911 | 0 | first review | |
| #904 | 1 (Ctrl+Enter submitted Remove) | `655d2d7d` | later: merges only |
| #906 | 1 (superseded waiting card) | `fb0ee170` | later: merges only |
| #912 | 6, including (barred recipients before the cap, hidden-content stamping, captions, orientation stamps, withdrawal, push retry after settle, hidden-mode changes, send race) | `edcc1fb9` | later: merges only |
| #914 | 3, including (expired incident sessions, generic retry suppression, every linked session, feature switch in eligibility) | `7c67280e` | later: merges only |
| #916 | 2 (inherited from #914) | `af520f9b` (6 December) | |
| #918 | 2 inherited from #914; 6 December: 2 of its own (a queued push retry outlived the switch; quiet-hours members could fill the 500 batch, now keyset-paged) | `9ce1f828` (6 December) | |
| #920 | 1 on 6 December (the reverification appeal queue was missing from the sensitive-access log) | `12ebaf57` | `12ebaf57` only merges #918's paging fix |

**Follow-up on 6 December** (the owner was away 4–6 December): a second session restacked #916 and #918 on 5–6 December, and both passed persistence. #916 and #918 had never been asked again after their inherited findings were fixed, so they were asked on 6 December, along with #920, which now contained #918. Every database run on 6 December was alone, with `SWOOVR_TEST_DATABASE` set. Note that `check.sh` in a worktree skips persistence unless that variable is set.
