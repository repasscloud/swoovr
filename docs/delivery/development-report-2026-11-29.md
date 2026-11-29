# Development report — 29 November 2026

This is the working log for the 29 November day session. It is updated as work completes. The plan was approved by the owner on 29 November 2026.

## Starting state

- `main` at `bdfb595` (v1.3.15). v1.3.15 was deployed to UAT on 28 November (UAT deploy run: success).
- **Open PRs: none.** The whole 28 November overnight stack (#627–#636) is merged.
- **Not on main.** Two commits were pushed after their PRs merged:
  - `64f943b` (D453–D460 relabelled CONFIRMED)
  - `59128c6` (overnight report: owner confirmed F1–F7)

  The PR for this report carries both.
- 87 open issues, including 7 new UAT feedback issues (#637–#643) with no milestone.
- Next IDs: **D461**, **Q196**.

## Owner answers (29 November 2026, CONFIRMED)

| Ref | Question | Answer |
|---|---|---|
| H1 | #638 profile section headings: emoji or icons | **Lucide outline icons**. The UI-STYLE "no emoji, one icon set" rule stands |
| H2 | #376 ClamAV freshness | **Observe-only now**: marker, health/Admin display and the 24 h alert. No fail-closed gate yet |
| H3 | #642 "Need help?" on /me/standing | **Link rows**: icon, label, hint, chevron. No big buttons |
| H4 | #450 profile prompts | **Default list**: about 12 prompts, up to 3 answers, 300 characters, screened. Labelled DEFAULT for review |

## Triage done

**New issues (labels and milestones applied):**

| # | Treatment | Milestone |
|---|---|---|
| #637 | Photo appeal form | M1 |
| #638 | Profile refinement | M8 |
| #639 | Share location spacing | M9 |
| #640 | Meet-up dialog spacing and square category tiles | M9 |
| #641 | Meeting-safety page layout | M9 |
| #642 | Standing help rows | M1 |
| #643 | Title rename, plus the Photo Verified admin queue | M1 |

**Closed with evidence:**
- #609: approved, #627 merged.
- #500: superseded by D443/D458; `blocked` label removed.
- #476: all children closed.
- #571: D460 confirmed.
- #91: built in slice AE.

**Comments:**
- #440: `resolved` label removed; it waits on your UAT session.
- #90: only check-ins remain.
- #570: only free-text boundaries remain.

## Findings

- **Four UI issues share one cause.** `.stack` only lays out inside `.account-section` and `.report-in-dialog`, so in member dialogs and plain cards the fields touch. Affected: #637, #639 and #640.
- **#643b (Photo Verified not found in Admin):** the review page exists at `/media/photo-identified`, but it is hard to find:
  - It is only the 4th Media tab. There is no sidebar link, no Overview tile and no count.
  - Staff see it named "Photo Identified".
  - The queue silently hides members linked to the reviewing staff account (also past links). That would hide an owner's own test submission.
  - It also hides evidence still in screening.
- **One shared piece of work.** Captions (#569), free-text details (#448), boundaries (#570) and prompts (#450) all need new text-screening sources. One foundation PR serves all four.

## Plan and dependency order

Some PRs append to DECISIONS.md or change the EF model snapshot, so they form one linear stack. All have base `main`; merge them in this order:

1. this docs PR
2. PR-V #643b (D461)
3. PR-P #638 (D462)
4. PR-T text sources (D463)
5. PR-T2 #450 (D464)
6. PR-B #373 (D465)
7. PR-A #543 slice 2 (D466)
8. PR-C #376 (D467)

Independent of the stack (any order):
- **PR-U1**: #637, #639, #640
- **PR-U2**: #641, #642, #643a

## Progress

| PR | Issues | State | Evidence |
|---|---|---|---|
| #645 (this) | — | open | docs only |
| #646 `fix/dialog-form-spacing` | #637, #639, #640 | open | `button-widths` (34), `meetups-web` (82), `chat-location` (40), `review-workflows` pass. `check.sh` 0. Screenshots checked |
| #647 `fix/member-pages-layout` | #641, #642, #643a | open | `button-widths` passes. `check.sh` 0. **Not run:** meeting `flow.browser.cjs`. Screenshots checked |
| #648 `fix/643-photo-verified-admin` | #643b (D461) | open | `photo-verified` (87). Admin screenshot checked |
| #652 `feature/638-profile-layout` | #638 (D462) | open | `person-profile` (180), `profile-details`, `badges` (119), `favourites` (43), `mode-photos` pass. 1440/390 screenshots checked. **Not run:** `requests` suite (edited) |
| #649 `feature/text-screening-sources` | #448, #569, #570 (D463) | open | `check.sh` 0, 867 persistence cases at the time. `profile-details` (49) |
| #650 `fix/373-returning-match-signals` | #373 (D465) | open | 872 persistence cases (5 new) |
| #655 `feature/450-profile-prompts` | #450 (D464) | open | Stack top: `check.sh` 0 (873 persistence cases); `profile-details` (59), `person-profile` (180), `badges` (119), `favourites` (43), `mode-photos`, `photo-verified` (87) |
| #661 `feature/644-measurement-units` | #644 (D468) | open | 873 persistence cases; `profile-details` (63) |
| #651 `feature/376-clamav-freshness` | #376 (D467) | open | `check.sh` 0; scanner freshness checks (35); real ClamAV container run. **Needs owner OK**: freshclam loop instead of a hook |
| #659 `docs/451-badge-audit` | #451 (part) | open | docs; opened #656 and #658 |
| #660 `fix/654-fresh-photo-links` | #654 | open | `mode-photos` passes (new expired-link checks) |
| #662 `feature/451-profile-suggestions` | #451 | open | `profile-details` (69) |
| #667 `feature/543-albums-in-chat` | #543, #431 §4–5, #653 parts 1, 2, 4 (D466) | open | `check.sh` 0 (906 persistence cases). Suites: `chat-albums` (57), `chat-library` (20), `explicit-chat` (53). DB trigger guards the inherited rating |
| #672 `feature/653-album-share` | #653 part 3 (D470) | open | `check.sh` 0 (932 persistence cases); `chat-albums` (98). Screenshots checked |
| #671 `fix/656-photo-verified-expiry` | #656 (D469) | open | `check.sh` 0; `photo-verified` (79); `badges` new checks pass (its pre-D436 layout lines are fixed by #652) |
| #673 `fix/664-666-badges-and-readable-evidence` | #664, #666 | open | `badges` (129), `explore-cards` (104), `location-privacy` (42); JSON helper checks (19). Screenshots checked |
| #674 `feature/665-grant-founding-member` | #665 (D471) | open | `check.sh` 0, 884 persistence cases (28 new). Suites: `founding-member` (20), `didit` (381), `deletion` (123). **Not run:** `accounts` (stale on main at lines 31/185) |
| #675 `fix/668-670-notices-and-evidence` | #668, #669, #670 | open | `button-widths` (57), `location-privacy` (37). Screenshots checked |

**Stack top verification** (#667, containing #648 → #652 → #649 → #650 → #655 → #661):
- `check.sh` exit 0, 909 persistence cases.
- Suites pass: `person-profile` (180), `chat-library` (20), `chat-albums` (57), `explicit-chat` (53), `profile-details` (65).
- `photo-verified` failed once on "the evidence loads for the reviewer" when run alongside many suites, and passed (87) alone. It's a known timing flake: the assertion reads the image without waiting for it to load. The line predates today.

**Review findings addressed** (Codex, all replied to):
- #647: SMS button wrap.
- #649: captions in profile versions, and photo-report caption snapshot and removal (guard SQL changed; the prompts migration was regenerated).
- #651: the installer copies `clamav/` (P1).
- #661: imperial feet and inches drafts.
- Duplicates on #650, #655, #661 and #662 answered.

**Questions for you:** Q196–Q202 are recorded in QUESTIONS.md and linked from #657, #663, #658, #656, #376, #653 and #569.

**Suite overlap at merge:** #652, #671 and #673 each update the same two stale lines in `tests/profiles/badges.browser.cjs`: the profile key list, and the pre-D436 badge placement. Whichever merges second needs a trivial conflict fix.

### Merge order
1. #645 (docs)
2. #648 → #652 → #649 → #650 → #655 → #661 → #667 → #672. Each is built on the one before; all have base `main`. #662 sits on #661.
3. #651 (D467), #671 (D469) and #674 (D471) also append to DECISIONS.md. They may need a trivial rebase.
4. Independent, any order: #646, #647, #659, #660, #673, #675.

**Migrations (in stack order):**
1. `TextScreeningSources` (#649)
2. `ReturningMatchSignals` (#650)
3. `ProfilePromptRemoval` (#655)
4. `MemberUnits` (#661)
5. `AlbumChatPhotos` (#667, `20261129080000`)
6. `AlbumShares` (#672, `20261129090000`)

### Triage done later in the day
- **#644** (units): M8, built.
- **#653** (album sharing in chat): M9, folded into the album PR.
- **#654** (blank picker tiles, expired 10-minute links): M1, fixed in #660.
- **From the badge audit:** #656 (Photo verified shown after it ends; a fix is in progress) and #658 (two names for the founding badge; needs your choice).

### Decisions made independently (DEFAULT, listed in each PR)
- **D461:** the `/photo-verified` route, with counts for waiting, checking and hidden.
- **D462:** profile layout choices: square crops, no Basics card, CSS columns.
- **D463:** the free-text catalogue and lengths, and the removal target column.
- **D464:** the 12 prompts.
- **D465:** a returning-member match joins an open case.
- **D467:** the freshclam loop.
- **D468:** rounding to whole centimetres.

## Remaining, blocked, external

- **Owner:**
  - #440: confirm on a fresh UAT date-of-birth session.
  - #595: where the marketing website code lives.
  - Ops issues: #396, #313, #298, #230, #119, #92, #88, #89.
- **Not this session:**
  - #449 voice intro (audio pipeline).
  - #569 album requests (after #543 slice 2, plus a question on the request flow).
  - #86 reporter attachments (waits on #85).
  - The deferred Backlog milestone.

## End of session

- **Start:** 0 open PRs and 87 open issues.
- **End:** 22 open PRs, all with base `main`, none merged.
- **Issues closed with evidence:** #609, #500, #476, #571, #91.
- **Issues these PRs close on merge:**
  - #637, #638, #639, #640, #641, #642, #644, #650's #373
  - #654, #664, #665, #666, #668, #669, #670
  - #450, #653, #451 (with #659)
- **Release:** after merging, cut v1.3.16 with `./scripts/update-release.sh 1.3.16`.
  - Migrations run in stack order (above).
  - #651 needs the operator step described in its PR.
- **Not done (owner):** Q196–Q202, #440 (UAT session), #595 (marketing repo), and the ops and hosting issues (#396, #313, #298, #230, #119, #92, #88, #89).
- **Not done (later):**
  - #449 voice intro;
  - the plan-lapse part of #656;
  - #86 attachments (waits on #85);
  - the deferred Backlog.
