# Bot platform UAT checklist (epic #762, issue #771)

Status: stage 3, 1 December 2026. It covers what has landed in the bot stack so far: #763 profiles (PR #781), #764 responder (PR #780), #765 cards (PR #782), #766 flows, seed and welcome menu (PR #784), #768 handoff (PR #787) and #769 insights (PR #812). The flow editor (#767, PR #786) is checked only as far as the draft link from a handoff.

Decisions: D494 (accept and welcome), D503 (deterministic only, never "AI"), D504 (badge label), D506 (responder), D507 (cards), D508 (flows and welcome menu), D510 (handoff switch) and D511 (insights). Questions: Q214 (handoff privacy and retention, which gates production handoff), Q215 and Q216. Architecture: [docs/architecture/BOTS.md](../architecture/BOTS.md).

UAT only, under the existing release rules. **No PROD deploy is part of this work.** Every account used in UAT is fictional.

## Automated evidence (run before UAT)

| What | Command | Covers |
|---|---|---|
| Unit and persistence checks | `SWOOVR_TEST_DATABASE=… ./scripts/check.sh` | Flow graph and seeds, structured provider journeys, card policy, turn ordering and retry, welcome and menu once, stale and forged choices |
| `bot-chat-web` browser suite | `SWOOVR_OWNED_SUITES=bot-chat-web node tests/auth/run-owned.cjs` | The rest of this checklist's automated part, in all four modes (see below) |
| `admin-bot-handoff` browser suite | `SWOOVR_OWNED_SUITES=admin-bot-handoff …` | Admin → Bot conversations: the queue without text (rows only), the request's own chat page (D541: scrolled to the newest message, old `?id=` links redirected, locked when closed), claim, reply as "Swoovr team" with Resolve, a second Support member refused, a block cancels. Admin → Bot insights: Summary tiles and per-bot, per-mode and topic summaries, All counts, counts only, "Fewer than 5", Support refused, and the [REVIEW] draft from a resolved question |
| `admin-bots` browser suite | `SWOOVR_OWNED_SUITES=admin-bots …` | Admin → Bots create (dialog, market search and Select all), tabs and search, welcome and profile dialogs, modes and markets, RBAC |
| Human chat regression | `SWOOVR_OWNED_SUITES=chats-web,unanswered-limit …` | Ordinary member chats are unchanged |

The owned runner switches `Bots:Handoff:Enabled` on for `bot-chat-web` and `admin-bot-handoff`, as locally and in UAT. `SWOOVR_OWNED_BOT_HANDOFF=0` runs `bot-chat-web` with it off. The suite asserts per configuration:
- **on:** the fallback card offers **Ask the Swoovr team**, **Try another question** and **Main menu**, and Dating walks the handoff;
- **off:** it offers only the last two.

`admin-bot-handoff` needs handoff on.

## 1. All four modes, end to end

Repeat for Dating, Friends, Activities and Business. Use a fictional adult member whose Home City is in the bot's market.

- [ ] In Admin → Bots, choose **Create bot profile** (a dialog; the market list has a search box and **Select all** per market status) and create a bot profile without sign-in for the mode. Give it a welcome that doesn't say "AI". The bot appears in Explore for that mode and market only.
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

## 5. Handoff (#768, D510)

**Switch.** `Bots:Handoff:Enabled` is **on** locally and in UAT (D321: `compose.local.yaml`, `deploy/vultr-uat/compose.yaml`), and **off** in production. With it off, no handoff option appears anywhere. The flows' escalation step says the team isn't available here yet and points to Me → Support.

**Clients.** The member web shows a staff reply (`staffReply`) as **Swoovr team**, in the bubble and as its screen-reader name. The MAUI apps are out of scope: they were removed (Q211, D520). The Flutter app must give `staffReply` the same "Swoovr team" attribution and never show it as the bot (PR 785 review).

Member side (any mode; `bot-chat-web` automates it in Dating):
- [ ] Type a question the bot can't answer. The fallback card offers **Ask the Swoovr team**.
- [ ] Choose it. The offer says exactly what is shared: "only that question, your display name and which bot you asked, not the rest of this chat". It also says no reply time is promised. The options are **Yes, pass it on** and **No thanks**.
- [ ] **No thanks**: "No problem, nothing has been shared." and the menu. No handoff exists for the chat.
- [ ] Ask again, then **Yes, pass it on**: you get the confirmation and a waiting card (**Main menu** / **Cancel my request**). Exactly one handoff exists, holding that one question.
- [ ] While it waits, topics and the menu still work. More unknown text gets one line ("Your question is still with the Swoovr team, and I haven't passed that message on…"), never the waiting card again (D541) and never a second offer, and isn't added to the handoff. The waiting card from the start stays open.
- [ ] **Cancel my request** (or typing "cancel", or its number "2") cancels it: "Your request is cancelled…" and the menu.
- [ ] Choosing **Ask the Swoovr team** with no question typed yet makes the bot ask you to type one first.

Staff side, Admin → Bot conversations (Support and Admin):
- [ ] Sign in with OTP. **Bot conversations** is in the navigation. The Open tab lists the item with the member, bot, mode, status and time, but **never the question**.
- [ ] The queue shows rows only, never a conversation (D541). Clicking a row opens the request on its own page, `/bot-conversations/{id}` (not in the navigation; an old `?id=` link is sent there).
- [ ] The page reads like the member's chat: the member's messages on the left, "Swoovr team" on the right, a time in each bubble and day dividers (UTC), **Claim**/**Take over** or **Release**, **Resolve** and **Cancel** in the header, and the reply box at the bottom (Enter sends, Shift+Enter adds a line). It opens scrolled to the newest message and scrolls again when the member writes.
- [ ] Opening an item shows the question as plain text. It needs a recent sign-in. The read is recorded in the sensitive-access log (`bot-handoff`) and sits behind the MFA content gate.
- [ ] A resolved or cancelled request opens on the same page, read-only: a lock line ("Resolved … This conversation is locked."), no reply box and no request actions.
- [ ] **Claim**, then **Send reply** with **Resolve after sending**. The item becomes Resolved and takes no more replies.
- [ ] The member's chat shows the reply labelled **"Swoovr team"** (also the screen-reader name). It is never shown as the bot, and the staff member's name is never shown. The member's notification reads "New message from Swoovr team", with no bot or staff actor, and the chat counts as unread. A staff reply also resets the member's unanswered run.
- [ ] A second Support member can't claim or reply to an item someone else claimed. An Admin can take it over.
- [ ] Two staff acting on an old copy get "Someone else changed this" (409 `bot-handoff-changed`). Actions need a recent sign-in.
- [ ] A block, a closed chat or a deleted account cancels an open item ("The chat closed"). Staff never reply into a closed chat.
- [ ] The audit log holds ids and the staff member only, never the question or the reply text.
- [ ] Items whose member or bot is a conflict-of-interest subject for the staff member are left out of their queue.
- [ ] Admin → Bot conversations and a request's page reflow at 390 px with no sideways scroll.

Data handling:
- [ ] **Retention:** the question is erased **90 days after the handoff closes** (Q214 option A until Q214 is answered; `BotHandoffRetention` in `RetentionJobs`). Questions from held accounts are kept, and the job fails closed when hold status can't be read. The row keeps ids and times for counts (#769).
- [ ] Account deletion removes the member's (or bot's) handoffs. The data export includes `botQuestions` (mode, question, status and times, never who answered).
- [ ] **Manual gate:** production handoff stays off until the owner answers **Q214** (#775: Privacy Notice wording and retention).

## 6. Insights (#769, D511)

Admin → Bot insights (Admin only):
- [ ] **Layout (issue 894).** Period tabs, then two views. **Summary** (the default) has a stat tile for each total and for the queue's waiting and claimed counts, then tables **By bot**, **By mode** and **Top topics** (the ten most reached). The API sums each of these over the whole period and suppresses it like the rows. **All counts** lists every detail row. The page has no explanatory text.
- [ ] **Counts only.** The page shows counts by bot, mode, flow version, topic and what happened:
  - Answered, Couldn't answer, Topic reached;
  - Offered the team, Passed to the team, Declined the team, Request cancelled, Resolved by the team.

  It also shows totals and the queue's waiting and claimed counts. It never shows message text, questions, replies or member names. `bot_insight_days` has no member id or text column.
- [ ] **Suppression.** Counts from 1 to 4 show as **"Fewer than 5"**, in rows and totals, following the beta scorecard rule. A count of 0 has no row.
- [ ] **Each turn counts once.** Retries and repeats never double count. A staff cancel counts as Request cancelled. Resolve, or reply with Resolve, counts as Resolved by the team.
- [ ] **Access.** Support has no Bot insights link and is refused at `/bot-insights` and `GET /api/admin/bot-insights`. Bots that are a conflict-of-interest subject for the Admin are left out.
- [ ] Both views reflow at 390 px. A suppressed tile reads "Fewer than 5" in smaller text.
- [ ] **Retention.** Counts older than **13 months (397 days)** are deleted in the retention run.

Draft a flow answer from a resolved question (Admin, recent sign-in):
- [ ] On a **resolved** question, its page offers **Draft a flow answer** in the header (it changes the flow's draft, never the locked conversation).
  - It adds one Information step to the bot's flow draft, creating the draft from the published version if needed.
  - The step's text starts with **`[REVIEW]`** and links to the question in Bot conversations. It never contains the member's words: any Admin can read drafts, while the question stays behind the handoff's access rules (PR 812 review).
  - A notice links to the draft in the flow editor (`/bots/flows/{id}/draft`).
- [ ] Running it twice adds one step. Open or erased questions are refused. The audit holds ids only.
- [ ] **It can't publish.** Flow validation refuses to publish while any step carries `[REVIEW]`. A person must write a general answer in the editor (#786) and remove the marker. Nothing is learned or published automatically.
- [ ] **Draft steps follow the question.** While a step still carries the marker, it is removed from every draft once its handoff's question is gone: erased by the 90-day retention, or the member's account deleted. The retention run sweeps drafts each time, under the flow's lock. A step an Admin has rewritten (no marker) is staff copy and stays.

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

The migrations apply in this order: `BotProfileDetails` (PR #781, from main), then `BotTurns` → `BotCards` → `BotFlows` → `BotHandoffs` → `BotInsights` (the stack). Before any rollback, take a database backup ([BACKUP-RESTORE.md](BACKUP-RESTORE.md)). Then stop the API, or set `Bots:Responder:Worker=false`, so no turns are answered mid-rollback.

Roll back in reverse order. Each step means: deploy the previous release's images, then run that migration's `Down` with `dotnet ef database update <previous migration>`, or apply a script generated with `dotnet ef migrations script <this> <previous>`.

1. **BotInsights** (down to `BotHandoffs`). Drops `bot_insight_days`, so the counts are lost; nothing else depends on them. Any `[REVIEW]` draft steps stay in flow drafts. Before rolling back, remove them in the editor or delete those drafts, because the older code doesn't sweep them when questions are erased.
2. **BotHandoffs** (down to `BotFlows`). Drops `bot_handoffs` and the `handoff_id` and `pending_question_message_id` columns of `bot_conversation_states`. Open questions are lost, so export open handoffs first if staff still need to answer them. Staff replies already sent stay in `messages` with the kind `StaffReply`. Before running a release older than #768, convert them so they read as text: `UPDATE messages SET kind = 'Text' WHERE kind = 'StaffReply';`. Without the label, they then appear to come from the bot. Set `Bots:Handoff:Enabled=false` before rolling back.
3. **BotFlows** (down to `BotCards`). Drops `bot_flows`, `bot_flow_versions` and `bot_flow_assignments`. Admin-authored flows are lost unless exported first: copy the rows (`COPY bot_flow_versions TO …`). The starter flows are re-seeded from the API's embedded JSON when it starts again. `bot_conversation_states.flow_version_id` and `node_id` then point at nothing. The engine treats a missing pinned version as no step, so the next turn answers from the latest published flow.
4. **BotCards** (down to `BotTurns`). Drops `bot_cards` and the `card_message_id` and `option_id` columns of `bot_turns`. Bot card and choice messages stay in `messages` with the kinds `BotCard` and `BotChoice`. Their body is already the readable text version. Before running an older release that doesn't know those kinds, convert them: `UPDATE messages SET kind = 'Text' WHERE kind IN ('BotCard', 'BotChoice');`.
5. **BotTurns** (down to `ProfileLayoutPrefs`, or to `BotProfileDetails` if #781 merged first). Drops `bot_turns` and `bot_conversation_states`. Pending turns are lost, so bots stop answering. Accept and welcome (D494) keep working.
6. **BotProfileDetails** (PR #781). Run its `Down` (see that PR for exactly what it drops). Bot profile details added since then are lost, so export them first if they're needed.

Validate each rollback on a scratch copy of the UAT database first. Record the commands and their output in the delivery report.

## 10. Manual approval gates

- [ ] **No PROD deploy.** This epic deploys to UAT only, under the existing release rules. Production needs the owner's explicit approval.
- [ ] **Production handoff is gated on Q214** (#775). `Bots:Handoff:Enabled` stays off in production until Q214 is answered and approved, including the Privacy Notice wording and the 90-day retention.
- [ ] No generative AI and no external AI provider (D503). #770 stays design-only until the owner approves a provider.
- [ ] The owner signs off this checklist on UAT before production is discussed.
