# Development report: 30 November 2026 (evening)

**Start:** v1.3.18, no open PRs, 72 open issues.
**Goal:** triage the open issues, build everything that isn't waiting on the owner or an outside party, and have Codex review every PR (`chatgpt-codex-connector`), fixing every finding before handover.

## Triage
- **New issues triaged** (type, milestone, labels, Priority/Effort, project Status/Size):
  - #733: M9 · Feature · Medium/Medium · M
  - #734: M9 · Bug · Medium/Low · S
  - #735: M9 · Feature · Medium/Medium · M · Q205
- **#712** loses `decision-needed` (answered through Q204) and moves to Medium · In progress.
- **#693** is closed: the owner confirmed "Works now".
- **The other open issues** are unchanged. They wait on owner actions or outside parties, or are Backlog (deferred):
  - M2: #188 (Zammad end-to-end run) and #313 (sender domain)
  - M5: #230, #298, #376 (96 h gate after the UAT watch) and #396
  - M6: #83–#90, #92, #119 (policy, provider, governance)
  - M8: #444 epic and #449 (voice; needs audio moderation)
  - #595: site banner, built in swoovrcom-web#1, waits for the production API origin

## Owner answers (this session)
- **Q204 (#724): A, A and A.** Swoovr places (**D491**).
- **Q205 (#735): A.** A bot accepts a request and sends a fixed welcome (**D494**).
- **#734:** a chat opens at the newest message, with a New messages divider and older history loading on scroll (**D492**).
- **D493 (DEFAULT):** the header counts update live.

## Pull requests (all base `main`)

| PR | Issues | What | Codex |
|---|---|---|---|
| #736 | (docs) | D491–D494, Q204 answered, Q205, this report | clean |
| #737 | #734 | The chat opens at the newest message; New messages divider; earlier pages load on scroll; pinned to the end while photos load | clean |
| #738 | #733 | `counts` hub signal from a save interceptor, sent after commit; badges listen, refresh on connect and on tab return; the 30 s poll stays. Built on #737 | clean (1 round: signal after commit, refresh on connect) |
| #739 | #712 | `swoovr_places` (migration `20261130105909_SwoovrPlaces`), Admin › Places, `GET /api/swoovr-places` | clean (1 round: a map point that isn't a number is refused) |
| #740 | #712 | The meet-up Where type-ahead with the teal/violet place mark; the address on the card, ICS and safety pre-fill (migration `20261130111255_MeetupPlace`). Built on #739 | clean (1 round: suggesting at the same place keeps the copy) |
| #741 | #735 | Bots accept requests and send the Admin-set welcome; pending ones are answered at start; Admin → Bots edits the welcome (migration `20261130112312_BotWelcome`). Built on #740 | clean |

## Evidence
- `./scripts/check.sh` exits 0 on every branch. In worktrees the image-moderation tests skip because there is no venv.
- **Combined run.** All six branches were merged into `main` in the order below, at final heads #736 `99540c1`, #737 `e98e374`, #738 `724d042`, #739 `d77d8cf`, #740 `fa71e5d` and #741 `5a4df92`. Then `check.sh` ran with `SWOOVR_TEST_DATABASE` from the local platform: exit 0, **1,138 persistence cases against PostgreSQL**.
- **Owned browser suites on the combined result, all passing:**
  - `chats-web` (79)
  - `chat-layout` (28)
  - `connections-web` (27)
  - `meetups-web` (106)
  - `swoovr-places` (25)
  - `admin-bots` (74)
  - `site-banner` (38)
- **Not tested:**
  - Live badges across two real devices. The suite covers one browser and the API.
  - The bot welcome in the web chat page. It's checked through the API.
  - Notifications created by the separate worker process. These are counted only by the 30 s refresh.

## Merge order
1. #736 (docs)
2. #737 (#734)
3. #738 (#733, built on #737)
4. #739 (places core, migration)
5. #740 (place picker, migration, built on #739)
6. #741 (bots, migration, built on #740)

Each step merges cleanly onto the one before. After each merge, check that the merge commit is on `main` (`git merge-base --is-ancestor`).

## Owner items
- **#741 default:** every bot auto-accepts, including a member account an Admin marked as a bot. Say if it should apply only to bot profiles without sign-in.
- **After the UAT deploy, verify:**
  - #734: the chat opens at the newest message
  - #733: badges change without a click
  - #712: add a place in Admin › Places, then pick it in a meet-up
  - #735: your pending request to Geoff is accepted when the API starts. Set Geoff's welcome first in Admin → Bots if you want one sent.
