# Development report: 30 November 2026

**Start:** v1.3.17. #722 (D484, Didit image host) was merged; nothing else was open.
**Goal:** close the issues triaged this morning (#709–#721) and the remaining buildable items. Codex reviews every PR (`chatgpt-codex-connector`), and every finding is fixed before the PR is handed over.

## Owner answer
- **Q203 (#705): A.** Privacy Notice 0.24, 30 November 2026, approved 30 November 2026 (**D485**). Staff may view the name from the ID check in a name-only review, and the flag is on in local and UAT.

## Pull requests (all base `main`)

| PR | Issues | What | Codex |
|---|---|---|---|
| #728 | (docs) | D485–D490, Q203 answered, Q204 (#724), this report | clean |
| #723 | #705, #710 | Notice 0.24, the name-review ID check on, Admin shows the API's own reason | clean (1 round) |
| #725 | #721 | SW references searchable in Cases and Tickets; references shown on case and ticket pages (D489) | clean (2 rounds: typo references, sort before paging) |
| #729 | #431 | Album shares in the data export, which closes #431 | clean |
| #726 | #716, #720 | Sticky Me side nav (the old sticky rule was cancelled by `inset: auto`), Notices gets the nav, `/me` `/settings` `/support` roots (D490) | clean |
| #731 | #715, #717, #718 | Photo Verified only filter (migration `20261130012959_PhotoVerifiedOnlyFilter`, D486), slimmer age selects, one filter note | clean |
| #730 | #711 | Safety session pre-filled from an accepted meet-up (`GET /api/meetups/{id}`, D488) | clean (3 rounds: 30-day window, daylight-saving instants, per-field instants) |
| #727 | #713, #714 | The chat fits the screen and only the thread scrolls; compact and overflow fallbacks for short screens; message menu scrolled into view | clean (3 rounds: short-screen fallback, menus fitted to the visible screen) |
| #732 | #719 | One report dialog everywhere; country-aware emergency line; reference in the confirmation; "report received" notification (D487). Built on #727 | clean (2 rounds: reasons no longer wait for the safety lookup) |

## Evidence
- `./scripts/check.sh` exits 0 on every branch. In worktrees the image-moderation tests skip because there is no venv.
- **Combined run (final heads: #728 `88fcbd2`, #723 `a7106a1`, #725 `6596aae`, #729 `f189dcb`, #726 `80802b6`, #731 `4a7a471`, #730 `e01ba93`, #727 `3f3b92e`, #732 `be993cc`):** all nine branches merged into `main` in the order below, then `check.sh` with `SWOOVR_TEST_DATABASE` set from the local platform. Exit 0, with **1,106 persistence cases against PostgreSQL**. That covers the new checks for #725, #729 and #731.
- **Owned browser suites passed:**
  - `settings-nav` (11 checks)
  - `matching` (130)
  - `profile-details` (139)
  - `meetups-web` (91)
  - `chat-layout` (28)
  - `chats-web` (70)
  - `report-dialog` (31)
  - `person-profile` (188)
- **Not tested:**
  - a real on-screen keyboard on a phone for #727. Headless Chrome can't raise one, so check it on UAT on iPhone and Android.
  - #709 / #693 / #440 on UAT. They need the deploy.

## Merge order
1. #728 (docs)
2. #723 (notice 0.24)
3. #725
4. #729
5. #726
6. #731 (migration)
7. #730
8. #727
9. #732 (after #727)

Each step merges cleanly onto the one before. The combined result passes the checks above.

## Owner items
- **Q204 (#724):** Swoovr places for meet-ups (#712). Choose the mark, the record and how a chosen place is used.
- **After the UAT deploy, verify:**
  - #709: the Didit image shows in a DOB review
  - #693: the badge waits for the review, and the photo shows
  - #440
  - #727: the chat on a real phone keyboard
  - #719: report from chat and check the notification
- **Members acknowledge notice 0.24 once**, the same setup step as 0.23.
- **Unchanged and still waiting:** #396, #313, #298, #230, #119, #92, #88, #89, #376 (96 h gate), #595 production API origin.
- **Small follow-ups the agents noticed (not built):**
  - `app.css` `.sheet[popover]` has the same `inset`-after-`top` ordering bug.
  - The meeting-safety email template still says "(000 in Australia)" (owner-approved text).
  - A "report received" item is grouped under "Your account" in the notification centre.
