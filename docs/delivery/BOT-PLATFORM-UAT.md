# Bot platform UAT checklist (epic #762, issue #771)

Status: stage 1, 1 December 2026. It covers what has landed in the bot stack so far: #763 profiles (PR #781), #764 responder (PR #780), #765 cards (PR #782) and #766 flows, seed and welcome menu (PR #784). Handoff (#768) and insights (#769) have placeholder sections; fill them in when those PRs land.

Decisions: D494 (accept and welcome), D503 (deterministic only, never "AI"), D504 (badge label), D506 (responder), D507 (cards), D508 (flows and welcome menu), D510 (handoff switch) and D511 (insights). Questions: Q214 (handoff privacy and retention, which gates production handoff), Q215 and Q216. Architecture: [docs/architecture/BOTS.md](../architecture/BOTS.md).

UAT only, under the existing release rules. **No PROD deploy is part of this work.** Every account used in UAT is fictional.

## Automated evidence (run before UAT)

| What | Command | Covers |
|---|---|---|
| Unit and persistence checks | `SWOOVR_TEST_DATABASE=… ./scripts/check.sh` | Flow graph and seeds, structured provider journeys, card policy, turn ordering and retry, welcome and menu once, stale and forged choices |
| `bot-chat-web` browser suite | `SWOOVR_OWNED_SUITES=bot-chat-web node tests/auth/run-owned.cjs` | The rest of this checklist's automated part, in all four modes (see below) |
| `admin-bots` browser suite | `SWOOVR_OWNED_SUITES=admin-bots …` | Admin → Bots create, welcome, modes and markets, RBAC |
| Human chat regression | `SWOOVR_OWNED_SUITES=chats-web,unanswered-limit …` | Ordinary member chats are unchanged |

The owned runner never sets `Bots:Handoff:Enabled`, so `bot-chat-web` runs with handoff **off**. It asserts that the fallback card offers only "Try another question" and "Main menu".

## 1. All four modes, end to end

Repeat for Dating, Friends, Activities and Business. Use a fictional adult member whose Home City is in the bot's market.

- [ ] In Admin → Bots, create a bot profile without sign-in for the mode. Give it a welcome that doesn't say "AI". The bot appears in Explore for that mode and market only.
- [ ] From the bot's profile in that mode, choose Connect. The request is accepted at once, and Go to chat opens the chat.
- [ ] The chat shows the welcome first, then the main-menu card. The card's question is the mode's menu prompt (the `menu` node in `src/Swoovr.Api/Bots/Seed/<mode>.json`). It appears exactly once, and still once after a reload.
- [ ] Choose a topic. Your choice appears as your own message, then the topic card.
- [ ] Choose an answer. Its text matches the seed.
- [ ] A link option ("Explore Dating", etc.) is a real link and opens the right screen (Explore in that mode).
- [ ] "Back to …" returns to the topic. "Main menu" shows the menu again.
- [ ] An answered card keeps its options visible but disabled, with your choice marked. A card replaced by a newer one is disabled without a reload.
- [ ] Type `2` on the menu: you get the second option's topic.
- [ ] Type a topic keyword (for example, Dating: "first message"): you get that topic's card.
- [ ] Type an unknown question: you get the fallback card ("I can't answer that one myself…") with **Try another question** and **Main menu**. With handoff on, **Ask the Swoovr team** also appears (see section 5).
- [ ] Send a photo or a location: the bot replies with the can't-read line and shows the current card again.
- [ ] Nothing in the chat, the profile or the badge says "AI" (D503).

## 2. Welcome and menu

- [ ] A bot with a **blank** welcome accepts the request and sends no messages. Your first message (for example, "hi") gets "Here's what I can help with." and the menu.
- [ ] **Existing chats:** a chat with a bot that started before flows existed gets the menu on your next message. The welcome is **not** sent again, and the earlier history is all still there.
- [ ] Changing a bot's welcome in Admin never rewrites a welcome that was already sent.
- [ ] Two quick accepts, or a restart during an accept, still produce one welcome and one menu (covered by the persistence checks; spot-check that UAT logs show no duplicate).

## 3. Cards

- [ ] A choice on an older (superseded) card is refused: the API returns 409 `bot-card-stale`, and the page shows "That card has already been answered. Choose from the newest one." The card closes and nothing else changes.
- [ ] A forged option id, or a link option sent as a choice, is refused with no effect.
- [ ] Choices obey the chat's rules: blocked, closed or restricted chats, and the 30-a-minute limit.
- [ ] A bot's card and your choice count as messages for unread counts and notifications. The notification text is the card's plain-text version.

## 4. Fallback

- [ ] An ambiguous question (one that matches two topics equally) gets the fallback, never a guess.
- [ ] "Try another question" shows the "Type your question…" prompt. A keyword typed next opens that topic.

## 5. Handoff (#768): placeholder

To be filled when #768 lands. It will cover consent wording, what is shared (the question, display name and bot only), Support's queue and reply, staff attribution (never shown as the bot), cancelling and retention.

- [ ] `Bots:Handoff:Enabled` is **on** in UAT (D321: localhost matches UAT) and **off** in production.
- [ ] **Manual gate:** production handoff stays off until the owner answers **Q214**.

## 6. Insights (#769): placeholder

To be filled when #769 lands. It will cover count-only analytics (no message text, no member ids in metrics), Admin access, and 13-month retention.

## 7. Profiles and badge (#781)

To be confirmed when PR #781 merges.

- [ ] The badge reads **"Official Swoovr Bot"** everywhere: the label, the aria-label, the tooltip, the badge dialog, Admin and `docs/product/BADGES.md` (D504).
- [ ] The grey bird artwork is shown. On a bot profile, the text is also visible beside the bird.
- [ ] Bot profile details and images edited in Admin appear on the member profile in the bot's modes only.

## 8. Accessibility and mobile width

- [ ] Each card is a fieldset whose legend is the prompt. A screen reader announces the question with its options.
- [ ] Every option has an accessible name (its label). The chosen option has `aria-pressed="true"`.
- [ ] Keyboard only: Tab reaches the options and Enter chooses one. After choosing, focus stays on the answered card until the bot's next card arrives, then moves to that card's first option. It never drops to the page.
- [ ] At 390 px wide, the options wrap onto several rows with no sideways scroll. The composer stays on screen.
- [ ] The chosen option keeps the primary (filled) look and is readable. Unchosen options on an answered card are visibly disabled.
- [ ] Manual check with VoiceOver (iOS Safari) and NVDA or JAWS (Windows), as the [accessibility release gate](ACCESSIBILITY-RELEASE-GATE.md) requires.

## 9. Migrations and rollback

The migrations apply in this order: `BotProfileDetails` (PR #781, from main), then `BotTurns` → `BotCards` → `BotFlows` (the stack). Before any rollback, take a database backup ([BACKUP-RESTORE.md](BACKUP-RESTORE.md)). Then stop the API, or set `Bots:Responder:Worker=false`, so no turns are answered mid-rollback.

Roll back in reverse order. Each step means: deploy the previous release's images, then run that migration's `Down` with `dotnet ef database update <previous migration>`, or apply a script generated with `dotnet ef migrations script <this> <previous>`.

1. **BotFlows** (down to `BotCards`). Drops `bot_flows`, `bot_flow_versions` and `bot_flow_assignments`. Admin-authored flows are lost unless exported first: copy the rows (`COPY bot_flow_versions TO …`). The starter flows are re-seeded from the API's embedded JSON when it starts again. `bot_conversation_states.flow_version_id` and `node_id` then point at nothing. The engine treats a missing pinned version as no step, so the next turn answers from the latest published flow.
2. **BotCards** (down to `BotTurns`). Drops `bot_cards` and the `card_message_id` and `option_id` columns of `bot_turns`. Bot card and choice messages stay in `messages` with the kinds `BotCard` and `BotChoice`. Their body is already the readable text version. Before running an older release that doesn't know those kinds, convert them: `UPDATE messages SET kind = 'Text' WHERE kind IN ('BotCard', 'BotChoice');`.
3. **BotTurns** (down to `ProfileLayoutPrefs`, or to `BotProfileDetails` if #781 merged first). Drops `bot_turns` and `bot_conversation_states`. Pending turns are lost, so bots stop answering. Accept and welcome (D494) keep working.
4. **BotProfileDetails** (PR #781). Run its `Down` (see that PR for exactly what it drops). Bot profile details added since then are lost, so export them first if they're needed.

Validate each rollback on a scratch copy of the UAT database first. Record the commands and their output in the delivery report.

## 10. Manual approval gates

- [ ] **No PROD deploy.** This epic deploys to UAT only, under the existing release rules. Production needs the owner's explicit approval.
- [ ] **Production handoff is gated on Q214.** `Bots:Handoff:Enabled` stays off in production until Q214 is answered and approved.
- [ ] No generative AI and no external AI provider (D503). #770 stays design-only until the owner approves a provider.
- [ ] The owner signs off this checklist on UAT before production is discussed.
