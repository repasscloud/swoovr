# Official bots: conversation architecture (phase one)

Status: the approved plan for epic [#762](https://github.com/repasscloud/swoovr/issues/762), 1 December 2026. Each section names the decision and issue it implements; where the code has landed, the code is authoritative. Decisions: D494 (accept and welcome), D503–D511. Questions: Q214–Q216.

## Boundaries

- **No new project.** Bot code lives in the existing layers:
  - Domain: `Swoovr.Domain/Bots` holds the pure policy, the flow graph, validation and the provider contract.
  - Infrastructure: EF mappings and migrations.
  - API: endpoints, the responder worker and seeding.
  - Client contracts, the member web (`Swoovr.Web.Client`) and Admin (`Swoovr.Admin`).
- **Deterministic only (D503).** Every bot message is either text an Admin authored and published, or a fixed system string. There is no generative model, no external call and no new secret.
- **A bot is still an account without sign-in (D483, D124).** The responder writes as the bot account from inside the API. A bot holds no token, and no provider gets one.
- **Bots never start contact (D108).** The only messages a bot sends without a member message just before them are the welcome and the menu card when it accepts the member's own request (D494, D508).

## Turn lifecycle (D506, #764)

```
member send ──tx──► messages row + bot_turns row (unique trigger_message_id)
                     │ commit
                     ▼
         nudge (in-memory channel)  +  BotResponderWorker poll (fallback)
                     │ claim: UPDATE … SET lease_until = now+N WHERE status = pending AND due
                     ▼
         lock conversation (SELECT … FOR UPDATE), oldest pending turn first
                     │ checks: chat open, no block, both accounts active  ─► else cancel
                     ▼
         provider.RespondAsync(context) ──► BotTurnResult
                     │
                     ▼ one transaction
         bot messages + cards + state update + insight counts + turn = done
                     │ commit
                     ▼
         live push + notification (existing BetaMessageAudience / Notifier)
```

- **No duplicates.** A crash after the claim leaves the turn pending once the lease expires. The outputs and the "done" mark commit together, so a re-run cannot duplicate them.
- **Ordering.** The conversation lock plus "oldest pending turn first" keeps replies in the order the member wrote.
- **Rate.** The member's existing 30-a-minute limit bounds the work. Each turn has a cap on its outputs and at most 5 automatic steps.

## Provider contract (D506; extension is #770)

```
IBotResponseProvider
  string Key                                  // "structured" today
  Task<BotTurnResult> RespondAsync(BotTurnContext, CancellationToken)

BotTurnContext   TurnId (correlation and idempotency), BotAccountId, ModeId, ConversationId,
                 FlowVersionId, NodeId, Input = Text(string) | Choice(cardMessageId, optionId) | Media(kind),
                 HandoffState
BotTurnResult    Outputs = [Text | Card], NextNodeId, FlowVersionId,
                 Outcome = answered | fallback | handoff-offered | handoff-requested | deferred
```

- **Router.** `BotProviderRouter` picks a provider from `Bots:Provider`. Only `structured` is registered. Any other value stops the API at startup; that is the kill switch.
- **Handoff is asynchronous.** A handoff is an outcome. A person's reply arrives later as a `StaffReply`; the provider never returns a fake synchronous answer.
- **What the provider sees.** The context carries the ids and the current input only. A future provider (#770: external AI, local model, a human operator, or a mix) would plug in behind the same contract and would need the approvals in Q216. It would also get:
  - its own timeouts, budget and moderation;
  - least-privilege tools, never member tokens.

## Cards (D507, #765)

- **Storage.** `MessageKind.BotCard` and `MessageKind.BotChoice` are appended to the enum. `bot_cards` (one row per card message, cascade) holds the schema version, flow version, step, prompt, options `[{id, label, action}]` and `superseded_at`.
- **Fallback.** `Message.Body` holds a readable fallback: the prompt plus numbered options. Old clients and notifications show that text, and typed numbers or labels are matched.
- **Choosing an option.** `POST /api/conversations/{id}/bot-cards/{messageId}/select {optionId}`. It is refused unless all of these hold:
  - the caller is a participant;
  - the card is in this conversation;
  - it is the current card (not superseded);
  - the option exists;
  - no choice was recorded for it yet.

  A refusal changes nothing.
- **Actions.** Actions come from a closed enum. Internal links are route keys mapped by the client, such as Explore in a mode, Edit profile, the Safety centre or Report; they are never URLs. The client never chooses a provider.

## Flows and versions (D508, #766)

- **Tables.**
  - `bot_flows`: key, mode, name.
  - `bot_flow_versions`: number, status draft/published/retired, graph `jsonb`, who and when, `Revision`.
  - `bot_flow_assignments`: bot and mode → flow. If there is none, the mode's starter flow is used.
- **Rules.**
  - A published version never changes; an edit is always a new draft.
  - Validation (`BotFlowGraph.Validate`) requires unique step ids, resolvable references, one entry, every step reachable, back and menu present, loops only through member input, and at most 5 automatic steps a turn.
- **Version policy.**
  - A conversation's state (`bot_conversation_states`) pins a version.
  - It moves to the newest published version when the member returns to the main menu or restarts.
  - If a pinned step no longer exists, the bot goes back to the menu.
  - A chat that has no state yet, because it existed before this work, starts at the menu on the member's next message. Its greeting is not replayed.
- **Seed.** `src/Swoovr.Api/Bots/Seed/*.json` creates `starter-<mode>` v1 only when that key is missing. Admin edits are never overwritten.

## Handoff (D510, #768)

- **Consent.** The bot asks first. On "yes", one `bot_handoffs` row is created per open chat (unique partial index). It holds:
  - the consented question;
  - bot, mode, flow version and step;
  - reason, status, assignee, timestamps and `Revision`.

  Staff never see chat history.
- **Who.** Support and Admin, with a recent sign-in, the conflict-of-interest exclusion, the sensitive-access log, the MFA content-read gate and id-only audit.
- **Staff replies.** These are `StaffReply` messages, shown as "Swoovr team".
- **Production.** `Bots:Handoff:Enabled` may be on in production only while Privacy Notice 0.25 or later is in force (D512).
- **The request as a conversation (D527, #860).** With `Bots:Handoff:Conversation:Enabled` on as well, the member's typed messages in that bot chat while the request is open are copied into `bot_handoff_messages` (handoff id, message id, text, sent time) with the turn, under the conversation lock; the bot writes nothing for them. Staff replies are copied there always. Staff read the question and this thread together, under the same rules. The waiting card offers only *Close request*; a photo, place or album isn't passed on (the bot says so once). The offer adds one fixed line saying what else is shared. Off, D510 holds: only the question is shared. A text is bound to the request when it is sent, under the conversation lock, unless an earlier Close request may still be waiting (PR 868 review). Only a bound text goes to the team; the responder never decides that afresh. Only a request whose accepted offer carried that line shares follow-ups (`bot_handoffs.shares_follow_ups`, from `bot_conversation_states.follow_ups_offered`). Older requests stay question-only, and switching off stops sharing at once.
- **Release (D527).** The assignee or an Admin puts a claimed request back in the queue, unassigned (`Revision` bumped, id-only audit). A member's follow-up never bumps `Revision`, so it never races a staff action.
- **The request's page (D541, #893).** The queue (`/bot-conversations`) lists rows only; a row opens `/bot-conversations/{id}` (`BotConversation.razor`), a chat window in the member chat's style with the actions in its header. A resolved or cancelled request opens there read-only. `?id=` links redirect to it.
- **The waiting card once per request (D541).** The card is posted when the request is made. Turns that would post it again get one line instead (`HandoffStillOpen`, or D527's media and not-shared lines), and a card-less answer leaves the open waiting card open. It is posted again when no open one is left (a flow card the member moved on to closed it) or when what it says has changed (the conversation switch turned off or on mid-request). Nothing about what is shared changes.
- **Live Admin page (D527).** The open request polls `GET /api/admin/bot-handoffs/{id}/stamp` (status, revision, message count; not a sensitive view) through Admin's `/bot-conversations/{id}/stamp`, and fetches the page again only when the thread grew.
- **Production (D527, Q220).** `Bots:Handoff:Conversation:Enabled` may be on in production only while the notice revision that says follow-ups are shared is in force (`PrivacyNoticeVersion.BotHandoffConversationFrom`, 0.26 by Q220.2 A).

## Insights and retention (D511, #769)

- **Counts.** `bot_insight_days` holds counts only and is written in the turn transaction, so each turn is counted once. Small numbers are suppressed.
- **Summaries (issue 894).** `GET /api/admin/bot-insights` also returns `byBot`, `byMode` and `byTopic`. Each line sums every metric over the whole period, and the API then suppresses that sum by the same rule (1–4 is null). Topics are ordered by their shown count only, so the order never ranks hidden counts.
- **Retention.** Handoff text is purged 90 days after the item closes (D512, Q214 A), the request's thread with it (D527). Counts are kept 13 months. Both jobs run in `RetentionJobs`.
- **Deletion and holds.** Account deletion, data export and evidence preservation cover the new tables.

## Phases (D514)

The platform has two phases.
- **Phase one (#763–#771, done).** Scripted flows, cards, handoff and insights, with the `structured` provider only.
- **Phase two (#770).** Other providers behind the same contract: external AI, a local model, a human operator or a mix. Each step needs its own owner approval: design and mock-only tests (approved 2 December 2026), then credentials and network calls, then UAT, then production. The design and threat model are in [BOT-PROVIDERS.md](BOT-PROVIDERS.md).

Phase-two follow-ups that are not provider work: the Bot conversations waiting count (#813), card spacing (#814), Privacy Notice 0.25 (#775) and the mark-as-bot warning (D513).
