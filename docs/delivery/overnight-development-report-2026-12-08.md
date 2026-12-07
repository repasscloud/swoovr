# Overnight development report, 7–8 December 2026

## Executive summary

**Starting point:**
- `main` = `1125f667`: v1.3.25, plus #929.
- No open PRs.
- 83 open issues.
- Next free IDs: **D557** and **Q230**.

**Owner answers in session:**
- Billing (#788–#811) stays deferred.
- The disabled ClamAV workflow moves out of `.github/workflows/`.

**Backlog finding:** only **two** of the 83 open issues were ready to build: #930 and #931, both filed by the owner on 7 December. The rest are deferred, waiting on the owner or an outside party, blocked on Flutter or hosting, or need a decision. They're classified below.

| Measure | Count |
|---|---|
| Issues reviewed | 83 |
| Selected | 2, plus 1 CI defect |
| Implemented | 3 |
| PRs created | 3, plus this report |
| Codex-clean, first round | 3 of 3 |
| PRs awaiting Codex | 0 |
| PRs with unresolved findings | 0 |
| Blocked issues | 81 (classified below) |
| New owner questions | 4: Q230–Q233 (#936–#939) |

Nothing was merged, deployed, enabled or reconfigured.

## Pull requests ready for your review

| PR | Issues | Summary | Codex | CI | Risk | Dependencies |
|---|---|---|---|---|---|---|
| [#932](https://github.com/repasscloud/swoovr/pull/932) | (CI) | Parks the commented ClamAV workflow at `containers/clamav/clamav-image.workflow.yml`; adds D557 | Clean at `98b08637` | No clamav run; auto-review startup_failure (external, see below) | Low | None |
| [#933](https://github.com/repasscloud/swoovr/pull/933) | #931 | Social links editor: styled "who can see it" select, a real Remove button, "Changes undergo a review." | Clean at `db2e24b0` | Same | Low | None |
| [#934](https://github.com/repasscloud/swoovr/pull/934) | #930 | Font Awesome Free 7.3.1 brand marks, inlined with attribution; adds D558 | Clean at `912ac9a1` | Same | Low | Built on #932 and #933 |

**Merge order:** #932, then #933, then #934. #934 contains both earlier commits, so after the first two merge its diff is just the icons, D558 and one test.

## Pull requests requiring attention

None.

## Codex review history

| PR | Rounds | Findings addressed | Final result | Reviewed commit |
|---|---|---|---|---|
| #932 | 1 | 0 | "Didn't find any major issues" | `98b08637` |
| #933 | 1 | 0 | "Didn't find any major issues" | `db2e24b0` |
| #934 | 1 | 0 | "Didn't find any major issues" | `912ac9a1` |

## Decisions requiring your response

1. **#930: which accent colour?** (D558, OPEN)
   - Context: you asked for "the colour used by the program".
   - **A (built; recommended):** each platform's own colour where it reaches 3:1 against the background: Instagram, Facebook, YouTube, LinkedIn and Bluesky. The others use the text colour: the black-and-white marks, and Snapchat's yellow, which can't reach 3:1.
   - **B:** every mark in the member's scheme accent.
   - Unblocks: closing #930 as you meant it. B is a one-rule CSS change.
   - **Q230, [#936](https://github.com/repasscloud/swoovr/issues/936).**
2. **Actions `startup_failure`:** `auto-request-review.yml` has created 0 jobs on every PR since 3 December 00:47Z, and the file hasn't changed. Check Settings › Actions (policy) and Billing (spending limit).
   - Unblocks: automatic rpc-bot review requests.
3. **#595: close?** The website half (swoovrcom-web#1) was merged on 6 December, and the SOP exists. Set `SITE_BANNER_API_URL` (or `siteBanner.apiBaseUrl`) to the production API, then close.
4. **#84: close?** Every report is sealed (D521) and holds skip every purge. All that's left is your one-off `evidence seal-reports` on UAT.
5. **#898 and #899 (voice transcription, video introduction):**
   - Where would speech-to-text be hosted?
   - What length and size limits for video, and how is it screened?
   - What's the Privacy Notice wording?
   - Unblocks: the M8 profile-media follow-ups.
   - **Q231, [#937](https://github.com/repasscloud/swoovr/issues/937)** (voice); **Q232, [#938](https://github.com/repasscloud/swoovr/issues/938)** (video). Options and recommendations are in each issue. Registered after Codex's review of this report.
6. **#827 (Places v2 partner portal):** the claim approval workflow and evidence retention need defining before it can be built.
   - **Q233, [#939](https://github.com/repasscloud/swoovr/issues/939).**
7. **Billing #788:** when should #789 (the audit) start? Deferred tonight by your answer.

## Testing and validation

- **Tests added or changed:** `tests/profiles/social-links.browser.cjs`.
  - #933: the saved-link copy; the styled select (`.mf-sel`, `appearance: none`); Remove as a `<button class="button">`; an axe audit and screenshots of the open saved-link editor.
  - #934: every row's mark is a filled Font Awesome path with a `0 0 N 512` viewBox.
- **`./scripts/check.sh`:** exit 0 on all three branches, run before each commit. Its one notice: the image-moderation Python tests were skipped (no venv). **The PostgreSQL persistence stage was SKIPPED** (worktree runs, no `SWOOVR_TEST_DATABASE`). No database, API or query code changed tonight, and the browser suite ran against its own disposable database.
- **Owned browser suite `social-links` (Release):** #933 **89 checks PASS**; #934 **91 checks PASS**.
- **Screenshots:** checked by eye at 1440 and 390 (editor, saved-link editor, header). They match #931's screenshot request and #930's icon list.
- **Security:** no new dependency and no new endpoint. The Font Awesome SVGs came from the official npm tarball, extracted to a scratch folder. Only path data was copied, after a check that each path contained nothing but path characters.
- **Migrations:** none.
- **Not done:** a manual check in Safari; personal-scheme screenshots (the 3:1 colour checks in `check_design.py` cover every scheme).

## Operational changes

None: no migrations, configuration, environment variables, feature flags, dependencies or infrastructure. #932 moves a commented-out file. Enabling the ClamAV workflow later means moving it back (steps are in `UAT-OPERATIONS-SOP.md`).

## Recommended morning actions

1. **Decide:** item 1 (A or B). Check item 2 in GitHub settings.
2. **Review:** #932, #933, #934.
3. **Merge,** if you're happy: #932, then #933, then #934. Each is Codex-clean with local checks green.
4. **Test by hand on UAT** after deploying: Profile › Social links. Open a saved link, change "who can see it", Remove; then the icons in the header and the editor, in light and dark.
5. **External:**
   - #595: set the production banner origin, then close.
   - #84: run `evidence seal-reports` on UAT, then close.
   - #911: publish the ClamAV image to GHCR.
   - #783: update the bot label in swoovr-marketing.
6. **Next session:** nothing in the backlog is ready to build until items 5–7 are answered.

## Backlog classification (83 open)

| Issues | Class | Reason |
|---|---|---|
| #930, #931 | Ready → built | PRs #934 and #933 |
| #595 | Potentially complete / external | Website merged; production origin to set |
| #84 | Potentially complete | Owner's one-off UAT seal |
| #783 | External (owner) | swoovr-marketing design source |
| #197, #90 | Dependency blocked | Flutter app half; no check-in feature |
| #83, #88, #89, #92 | External | Hosting, hosted Keycloak/Entra, live Didit, production backups |
| #85, #298, #396, #230 | External | Arachnid credentials, model licences, GHCR publish |
| #119, #172 | Deferred (owner) | Governance (D304) |
| #898, #899 | Decision required | Q231 (#937) and Q232 (#938) |
| #827 | Clarification required | Q233 (#939) |
| #127, #215, #284 | Deferred | Flutter |
| #788–#811, #259, #56, #52 | Deferred | Billing (owner, 7 December) |
| #611–#626 | Deferred | Compatibility (epic #44) |
| #35, #36, #39, #42, #45–#47, #53, #57–#59, #61, #62, #64, #770, #900 | Deferred | Product backlog or provider decision |
