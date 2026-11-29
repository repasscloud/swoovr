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
| #646 PR-U1 `fix/dialog-form-spacing` | #637, #639, #640 | open | Release build. Owned suites `button-widths` (34), `meetups-web` (82), `chat-location` (40) and `review-workflows` pass. `check.sh` exit 0 (persistence skipped in the worktree). Screenshots checked |
| #647 PR-U2 `fix/member-pages-layout` | #641, #642, #643a | open | `button-widths` passes (43 checks plus new ones). `check.sh` exit 0. **Not run:** `tests/meeting/flow.browser.cjs` (it needs the shared Web port). Screenshots checked |
| #648 PR-V `fix/643-photo-verified-admin` | #643b (D461) | open | `photo-verified` suite passes (87 checks). Admin screenshot checked |
| PR-T `feature/text-screening-sources` | #448, #569, #570 (D463) | built, being verified | Checks pass, including 863 persistence cases (7 new guard checks) |
| PR-P `feature/638-profile-layout` | #638 (D462) | in progress | — |
| PR-C `feature/376-clamav-freshness` | #376 (D467) | in progress | — |

**Reserved decision numbers:** D462 #638, D463 text sources, D464 #450 prompts, D465 #373, D466 #543 slice 2, D467 #376, D468 #644 units.

**New issue triaged:** #644 (metric/imperial units), M8. It is queued after #638 and touches only the height display; weight stays sensitive.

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
