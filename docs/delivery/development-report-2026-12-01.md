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

All PRs are based on `main`. The table is updated as work lands.

| PR | Slice | Issues | Migration | Head reviewed by Codex | Codex rounds | Status |
|---|---|---|---|---|---|---|
| | PR-0 docs | — | — | | | |

## Evidence
(to be filled per PR)

## Not verified / limitations
(to be filled)

## Owner items
- Answer Q206–Q213 (#742–#747, #758, #759).
