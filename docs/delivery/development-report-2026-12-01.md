# Development report: 1 December 2026

**Start:** main `733d1ecd` (v1.3.18, with #736–#741 merged). No open PRs, 66 open issues.
**Goal:** review every open issue and PR, bring back the deferred work the owner chose, build it with tests, and have Codex (`chatgpt-codex-connector`) review every PR until it is clean at its head commit.
**Plan:** approved by the owner on 1 December 2026. Mobile (MAUI) is out of scope: it is to be removed, and Flutter comes after the web.

## Issue review

All 66 open issues were checked against the code on `origin/main`.

- **Backlog (deferred), 47 issues.** Each was checked for relevance, how much is built, and overlap.
- **Active milestones, 19 issues.** Most are built in code, and what remains waits on the owner, a provider or a UAT check:
  - **M2:** #188 (Zammad end-to-end run) and #313 (sender domain).
  - **M5:** #230 (ClamAV image provenance), #298 (provider readiness), #396 (D384 owner actions) and #376 (the gate is built off by default in this batch, D497).
  - **M6:** #83 (separate DB login, live Didit), #84 (Q206), #85, #86 (attachments in this batch; Q207), #87 ((b) in this batch), #88, #89, #90 (check-ins only), #92, #119 and #595 (swoovrcom-web#1, waits for the production API origin).
  - **M8:** #444 epic (all sub-issues closed) and #449 (Q208).

### Closed with evidence (owner approved)
- **#50:** account standing is built (D208, D214, D489).
- **#37:** cross-mode identity is built (D175, D182, D293, D301). The Business-only fields moved to #42.
- **#54:** overtaken by D389, D466, D478 and D479. The store check moved to #57.
- **#55:** the benchmark is adopted (`ONLINE-DATING-CODE.md`, D288).
- **#60:** the roadmap was accepted (D179).

### Brought back from Backlog (owner, 1 December 2026)
- #197 (web and API) → M6
- #41 and #38 → M9 (milestone reopened)
- #573 (section order and accent) → M8
- #86 attachments, already in M6

### Status comments
- #83, #84, #86, #87, #90, #595: posted with code evidence.
- #449: points to Q208.
- #59: points to Q210.

### New questions (each one also a GitHub issue)

| Q | Issue | Topic |
|---|---|---|
| Q206 | #742 | Seal every report's messages (#84) |
| Q207 | #743 | Independent reviewer for staff subjects (#86) |
| Q208 | #744 | Voice introduction (#449) |
| Q209 | #745 | Emergency number in the meeting-safety email |
| Q210 | #746 | "Available for…" (#59) |
| Q211 | #747 | Remove MAUI now |
| Q212 | #758 | Privacy Notice wording for report images (PR #757) |
| Q213 | #759 | A blocked report image: whose case (PR #757) |

### Decisions recorded
D495–D502: see `DECISIONS.md`.

## Pull requests

All PRs are based on `main`. Each one was reviewed by Codex (`chatgpt-codex-connector`) until a review of its current head came back clean, and every review thread is answered and resolved. GitGuardian passes on all of them.

| PR | Issues | What | Migration | Codex rounds (findings fixed) |
|---|---|---|---|---|
| #748 | — | Docs: Q206–Q213, D495–D502, this report | — | 2 (0) |
| #749 | #376 | ClamAV 96 h freshness gate, **off by default** (D497) | — | 1 (0) |
| #754 | #87 | An email change needs a fresh sign-in; other sessions end (D496) | — | 2 (1: the session kept is bound to a fresh sign-in) |
| #750 | — | Tests for API routes no test covered (59 HTTP checks) | — | 2 (1: the leak check used the real screening key) |
| #751 | — | `check.sh`: NuGet vulnerability audit on, visible notice for skipped tests (D501) | — | 2 (1: Bash 3.2 array index) |
| #752 | #197 | Restricted members see which feature is paused; site-wide notice (D495) | — | 2 (1: the notice refreshes) |
| #753 | — | Focus handling for photo, album and correction dialogs; report received under Safety; sticky-sheet CSS (D502) | — | 1 (0) |
| #756 | — | One browser-suite registry with a registration check (D501); test drift fixed in `accounts`, `name-check` (D480) and `modes` (D448). Merges #752 and #753 | — | 4 (1: from #752's banner, fixed there) |
| #755 | #41, #38 | Archive a chat for yourself (D498) | `ConversationArchive` | 4 (3: photo visibility, list race, live archive state) |
| #757 | #86 | Reporters can attach up to 3 images, screened and seen only by the safety team (D499) | `ReportAttachments` | 4 (5: removal race, retained after deletion, hold sealing, file count; 1 inherited) |
| #760 | #573 | Profile section order and an optional profile accent (D500) | `ProfileLayoutPrefs` | 2+ (2 inherited from #755's old head) |

**Merge order:** #748 → #749 → #754 → #750 → #751 → #752 → #753 → #756 → #755 → #757 → #760.
- #756 already contains #752 and #753.
- #755 → #757 → #760 are stacked because of their migrations, which run in that order.
- The only conflicts left between PRs are append-only: `VALIDATION.md` (#750/#753/#756), and check registrations in `tests/Swoovr.Checks/Program.cs` and `PersistenceChecks.cs` (#755/#757). Keep both sides.

## Evidence
- **Combined merge** of all eleven PRs in the order above (conflicts resolved by keeping both sides):
  - `./scripts/check.sh` with persistence: **exit 0, 1326 persistence cases** against PostgreSQL. Image-moderation Python tests SKIPPED: no local venv, now reported loudly.
  - Owned browser suites, all PASS: `chats-web` 95, `report-dialog` 55, `profile-details` 177, `restricted-feature` 22, `accessibility-interactions` 89, `name-check` 53, `accounts` 169. Afterwards `badges` (149) and `modes` (96) also pass, once #760 and #756 updated their pinned key lists.
- **Per PR:** each ran `check.sh` with persistence, exit 0, plus the browser suites named in its PR body.

## Not verified / limitations
- Image-moderation Python tests weren't run (no local venv).
- No real-browser Keycloak `UPDATE_EMAIL` journey (#754). No real Zammad or ClamAV run of the 96 h gate on UAT (#749; it's off by default).
- The meeting and admin isolated runners weren't run end to end (#756). Their suite lists are pinned by a test.
- #757's browser run only exercises a "flagged" image. The owned stack has no ClamAV and simulates screening, so a clean pass is covered by persistence checks only.
- No manual screen-reader pass (#753, #760).
- `tests/deploy/cli_scenarios.sh` failed once ("history records both releases") and passed on rerun. It looks flaky.

## Owner items
- Answer Q206–Q213 (#742–#747, #758, #759). The answers that affect this batch:
  - **Q212**: Privacy Notice wording for report images (#757).
  - **Q213**: whose case a blocked report image opens (#757).
  - **Q207**: independent review of staff-subject reports.
- **DEFAULTs to confirm:**
  - **D495:** the restriction notice shows above the site banner, and `until` is the latest end date.
  - **D496:** a sign-in older than 5 minutes means every session ends.
  - **D497:** unknown freshness counts as expired after 96 h of uptime.
  - **D498:** only the other member's visible message brings a chat back.
  - **D499:** a photo-upload restriction doesn't stop report images; 10 report images a day.
  - **D500:** Standard (grey) is offered as an accent, and the accent is decoration only.
- **After merging and deploying to UAT:**
  - set `Scanning__FreshnessGate__Enabled=true` when ready (#376);
  - try an email change in two browsers (#87);
  - archive a chat (#41);
  - attach an image to a report (#86).
