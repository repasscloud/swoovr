# Development report: bot platform phase one (1 December 2026)

**Start:** main `4f15f0ca` (v1.3.19). No open PRs.

**Goal:** epic [#762](https://github.com/repasscloud/swoovr/issues/762). Official bots for Dating, Friends, Activities and Business that answer with scripted, versioned conversation flows and interactive cards, with consented human handoff and count-only insights. Issues #763–#769 and #771. #770 is design-only and stays out of this batch.

**Plan:** approved by the owner on 1 December 2026. There is no generative AI, no external API and no production deploy. Each PR is reviewed by Codex until clean at its head.

## Owner answers (1 December 2026)

| Topic | Answer | Decision |
|---|---|---|
| "AI" wording while replies are scripted | Drop it for now | D503 |
| Badge label | "Official Swoovr Bot" everywhere, visible on the bot profile | D504 |
| First menu | Welcome, then a menu card, at accept (blank welcome sends nothing) | D508 |
| Who answers handoffs | Support and Admin | D510 |

## Conflicts with earlier decisions

| Item | Earlier | Now |
|---|---|---|
| Bot photo and about in Admin | D483 OPEN | Built (D505) |
| Staff seeing member text outside a case | Evidence policy §15 | Only a question the member chose to share; production gated on Q214 |
| Staff writing in a bot chat | D108 and D494: the bot sends fixed text only | `StaffReply`, labelled "Swoovr team", never as the bot (D510) |
| Bots marked from member accounts | D494 DEFAULT: every bot | Responder answers every bot (Q215 A until answered) |
| #761 LLM instructions and "AI" copy | #761 | Future-only; "AI" removed (D503) |

## New questions

| Q | Issue | Topic |
|---|---|---|
| Q214 | #775 | Handoff Privacy Notice wording and retention (production gate) |
| Q215 | #776 | Scripted replies for members marked as bots |
| Q216 | #777 | Approval gate before any AI provider (#770) |

## Slices

Every PR has base `main`. Migrations are regenerated whenever a branch is rebased, so the chain stays M1 → M6.

| PR | Issue | Branch | Migration | Merge after |
|---|---|---|---|---|
| PR-0 | #762 | `docs/bot-platform-plan` | — | — |
| PR-1 | #763 | `feature/763-bot-profiles` | `BotProfileDetails` | PR-0 |
| PR-2 | #764 | `feature/764-bot-responder` | `BotTurns` | PR-1 |
| PR-3 | #765 | `feature/765-bot-cards` | `BotCards` | PR-2 |
| PR-4 | #766 | `feature/766-bot-flows` | `BotFlows` | PR-3 |
| PR-5 | #767 | `feature/767-bot-flow-editor` | none expected | PR-4 |
| PR-6 | #768 | `feature/768-bot-handoff` | `BotHandoffs` | PR-4 (and PR-5) |
| PR-7 | #769 | `feature/769-bot-insights` | `BotInsights` | PR-6 |
| PR-8 | #771 | `test/771-bot-acceptance` | — | all |

## Status

This section is updated as the PRs land.

| PR | Issue | What | Migration |
|---|---|---|---|
| #779 | #762 | This document, D503–D511, Q214–Q216, [BOTS.md](../architecture/BOTS.md) | — |
| #781 | #763 | Bot profile details and image, "Official Swoovr Bot" | `BotProfileDetails` |
| #780 | #764 | Turns, provider contract, kill switch, responder | `BotTurns` |
| #782 | #765 | Cards and the select route | `BotCards` |
| #784 | #766 | Versioned flows, starter content, welcome + menu | `BotFlows` |
| #786 | #767 | Admin conversation flow editor | — |
| #787 | #768 | Consented handoff, Bot conversations, staff replies | `BotHandoffs` |
| #812 | #769 | Insights, draft answers from questions, retention | `BotInsights` |
| #785 | #771 | `bot-chat-web` suite, UAT checklist | — |

**Merge order:** #779 → #781 → #780 → #782 → #784 → #786 → #787 → #812 → #785. Each later bot PR is built on the one before it. Migrations are regenerated if a rebase reorders them.

**Follow-up:** #783 (design source label).
