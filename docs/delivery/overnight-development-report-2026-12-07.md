# Overnight development report, 6–7 December 2026

## Initial state

- `main` = `6b525037` (v1.3.24). Three open PRs:
  - #922 (Privacy Notice 0.27, D553): Codex-clean.
  - #923 (Q218, at most two Trust and Safety Leaders): open Codex finding.
  - #924 (#841 notification zones, D554): open Codex findings.
- Next free IDs: **D555** and **Q230**. Q225 was never used.
- The owner asked for:
  - a review of the whole backlog (101 open issues);
  - an overnight run of everything buildable;
  - every PR taken through the Codex loop: fix, resolve the thread, ask again.
- Owner answers in session:
  - Billing (#788–#811): leave it alone.
  - Close issues whose work is merged. For those whose PR isn't merged yet, comment only.
  - #893, a blocked bot-request photo: the case and hold go on the **sender** as a Serious Safety Incident, with no staff view (D556).
- I merged and deployed nothing. The owner merged #922–#925 during the night (below).

## Result in one paragraph

Six PRs were worked on tonight:
- **#923:** its finding was fixed.
- **#924:** six real defects were fixed across six Codex rounds.
- **#925** (new): staff quick links for #893 (Q224.3, D555).
- **#926** (new): member photos in a bot request (Q224.1, D556). It closes #893.
- **#927** (new): a follow-up carrying a #925 fix that missed the merge.

The owner merged #922, #923, #924 and #925. **#926 and #927 are open and Codex-clean.** They hold the same `/links` commit, so either can merge first.

Local PostgreSQL was unreliable all night:
- Connections and queries timed out.
- Clock-sensitive checks failed while the Docker VM clock wobbled by ±0.2 s.
- Several full persistence runs failed outside the code under test, then passed when rerun.

Details are under Gaps.

## Housekeeping (no code)

- **Closed as delivered**, each with an evidence comment:
  - #573 (#910) and #831 (#918);
  - #444 epic (all sub-issues closed);
  - #762 epic (phase one delivered; #770 in the Backlog);
  - #820 epic (children merged; #827 in the Backlog).
- **Closed after tonight's merges**, with evidence:
  - #841 (#924);
  - #829 epic (every child closed);
  - #86 (Q207 sign-off in D522 and the cap in #923; Q212 and Q213 closed).
- **Already closed when their PR merged:** #851, #913, #915, #917, #919 (#922) and #857 (#923).
- **Still open, waiting for #926:** #893 (the PR closes it) and #896 (Q224). Close #896 by hand once #926 is merged.

## Pull requests

| PR | Issue | D | Summary | Migration | State |
|---|---|---|---|---|---|
| [#922](https://github.com/repasscloud/swoovr/pull/922) | Q217, Q224.2, Q226–Q229 | D553 | Privacy Notice 0.27 | — | merged (b775a8d1) |
| [#923](https://github.com/repasscloud/swoovr/pull/923) | #857 (Q218) | D522 | At most two leaders. Tonight: every grant, in Admin and the CLI, takes one shared leader lease for the count and the save | — | merged (7a24fec3). Codex clean at 177e4b4c, 2 rounds |
| [#924](https://github.com/repasscloud/swoovr/pull/924) | #841 | D554 | Device time zones, and push and email per mode. Tonight: six fixes, listed below | 20261206121150_NotificationZonesAndChannels | merged (3f989654). Codex clean at bb875a72, 6 rounds |
| [#925](https://github.com/repasscloud/swoovr/pull/925) | #893 item 5 (Q224.3) | D555 | Staff quick links to fixed Swoovr pages and the member's own support cases (newest 10). Stored as keys and shown as internal links; at most 3 per reply; a typed URL stays plain text | 20261206141743_StaffQuickLinks | merged (61bc646c) at head 55eb989d. Codex clean at 1e521041, 4 rounds. **Merged before its `/links` fix, which #927 carries.** |
| [#927](https://github.com/repasscloud/swoovr/pull/927) | #893 (follow-up to #925) | D555 | Reading a request's quick links is its own sensitive view (`bot-handoff-links`), not a second view of the request (D527: one fetch, one view) | — | **open, Codex clean at 1b030da2** |
| [#926](https://github.com/repasscloud/swoovr/pull/926) | #893 item 6 (Q224.1). Closes #893 | D556 | Member photos in an open bot request, behind `Bots:Handoff:Photos:Enabled`. Quarantine and screening; 3 per message, 10 a day. Staff open a photo on its own `handoff` link. A blocked photo opens the case and hold on the sender, with no staff view. Deleted with the thread 90 days after close; a hold keeps it | 20261206143028_BotHandoffPhotos | **open, Codex clean at 2d8be68a, 5 rounds** |

### #924: the six Codex rounds (all fixed, each with a regression check)
1. Two leader grants at once could pass the two-leader count. Fixed on #923 and merged forward.
2. A device that really is on UTC never reported its zone. The web now asks the browser (`Intl`) first.
3. A fixed zone saved as a Windows id before D554 fell back to Adelaide, and its settings couldn't be saved. Windows ids now resolve to IANA and are stored as IANA.
4. The notifications browser suite still expected Windows ids to be refused.
5. Saving reset push and email for modes not shown, or for every mode when `/api/modes` failed. Every loaded channel is now sent back.
6. During one notification sweep, a channel change wasn't seen. Mode channels are now read untracked on each delivery.

### #926: the Codex rounds (all fixed, each with a regression check)
- **Round 1** didn't complete.
- **Round 2 (P1):** a photo that reached no request could be removed before its known-content screening, skipping the Serious Safety Incident path.
  - Now only a screened photo is marked removed: at the bot turn, at the 25-hour expiry and at thread retention.
  - Screening removes an unbound photo once it clears, or blocks it on the sender.
- **Round 3 (P1):** Support got a photo link that only Admin and Legal could load.
  - The photo now has its own `handoff` link.
  - At delivery the link checks: Support or Admin, a recent sign-in, a recorded view from a request that names the photo, and no conflict with its member or bot.
  - The `case` rule is unchanged, so Support gains no access to report evidence.
- **Round 3 (P2):** the open page didn't refresh when a photo finished screening. The refresh check now carries each photo's state; the request's revision doesn't change, so a reply being typed is kept.
- **Round 4 (P2):** the 30-day chat cleanup removed a request photo that the member had deleted from the chat. A request photo now follows the thread's lifecycle.

## Testing and validation

| PR | Persistence | Browser suites |
|---|---|---|
| #923 | `check.sh` exit 0, 2422 PostgreSQL cases | — |
| #924 | `check.sh` exit 0, 2429 cases at bb875a72 | `notifications` 195 PASS at f6f5eccc (the last commit added only a persistence check) |
| #925 | `check.sh` exit 0, 2436 cases | `admin-bot-handoff` 98 PASS on 098de02b, with the `/links` fix |
| #927 | Pure checks exit 0 | `admin-bot-handoff` 98 PASS at 1b030da2 |
| #926 | `--bot-handoff-checks` 196 PASS; pure checks exit 0. **Full `check.sh` persistence not green** (Gaps) | `bot-chat-web` 207 PASS (with a photo send), `admin-bot-handoff` 98 PASS at f5fc8abe. 2d8be68a changes retention only |

New regression checks:
- `CaseSignOffPersistenceChecks`: the leader lease.
- `NotificationChecks`: UTC, Windows ids and channels to save.
- `NotificationChannelPersistenceChecks`: the sweep.
- `BotHandoffChecks`, `BotHandoffPersistenceChecks` and `BotHandoffPhotoPersistenceChecks`: links, limits, screening before removal, `handoff` link access, the refresh check and chat cleanup.

## Gaps

- **The #925 merge race.** #925 was merged at 55eb989d a minute before its `/links` fix (098de02b) reached the branch. So `main` now logs each Admin load of a bot request as two views, and the `admin-bot-handoff` browser suite fails on `main`. **Merge #927 (or #926) to fix it.**
- **My process slip.** I pushed #924's `3c147d8f` before reading its check result, and that run had aborted on a Postgres timeout. Codex wasn't asked until a rerun passed. A later commit replaced that head.
- **Full persistence run for #926 not green.** It failed on environment flakes (below). Its own scoped bot-request checks pass.
- **No end-to-end photo test.** No browser suite opens a member photo end to end. The `handoff` link through the Admin proxy and the live refresh are covered by persistence and unit checks only.
- **Screening `Rejected` not exercised.** Handoff photos don't receive a screening `Rejected` verdict today, so that path isn't exercised.
- **Environment flakes, not code.** Runs aborted on a different check each time and passed when rerun:
  - Npgsql connect and command timeouts.
  - `UncoveredRoutePersistenceChecks:427` ("twin organisation name is 409"). `--route-checks` passed 3 of 3 times, including on `origin/main`.
  - The clock-sensitive `PersistenceChecks:78` and `RegistryDisposition` P0001 checks.

  Both streams ran tests with `;Timeout=60;Command Timeout=120` and a 45 s pause after taking the lock; nothing committed was changed for this. I did **not** resync the Docker VM clock, which needs the owner's OK.

## Owner actions

1. **Review and merge #927 and #926**, in either order. Then:
   - close #896 by hand;
   - check that #893 closed.
2. **UAT config after #926:** `Bots__Handoff__Photos__Enabled=true` (on locally and in UAT per D321; production allowed from notice 0.27, in force 6 December).
3. **GitHub Actions.**
   - GitHub-hosted runs have ended in `startup_failure` on every PR since 3 December 00:47Z (Auto Request PR Review), with no change to the workflow file. Self-hosted *Deploy UAT* still succeeds. This looks like Actions minutes or billing.
   - `clamav-image.yml` "failures" are expected: that file is all comments.
4. **Local platform:** consider `./scripts/local-platform.sh up --fresh --yes` or a Docker restart. Postgres timeouts and VM clock wobble made full persistence runs unreliable.
5. **Still open from before:**
   - #188: Q128 UAT helpdesk check.
   - #230 / #911: publish the ClamAV image to GHCR, and enable `clamav-image.yml` by name.
   - #376: freshness gate switch.
   - #87: a real `UPDATE_EMAIL` on UAT.
   - #783: the badge label in swoovr-marketing.
   - #771: UAT checklist.
6. **Optional review** of D541, D546, D551 and D552, plus tonight's DEFAULTs:
   - **D555:**
     - a fixed list of pages plus the member's newest 10 support cases;
     - at most 3 links per reply;
     - never a URL.
   - **D556:**
     - 3 photos per message and 10 a day;
     - a flagged photo also opens for staff;
     - an unbound photo is removed once screened, and a screened one still unnamed after 25 hours;
     - the photo follows the thread;
     - Support or Admin open it on a `handoff` link, with MFA as for other staff links plus a recent sign-in.

## Not attempted

- Billing #788–#811 (owner, tonight).
- The Backlog (deferred) milestone, including compatibility #611–#626 and #770.
- External or owner gates: #83–#85, #88, #89, #92, #119, #127, #298, #396, #595.
- Dependency-blocked: #90 (check-ins), #197 (Flutter), #827, #898, #899.

No new questions were raised.
