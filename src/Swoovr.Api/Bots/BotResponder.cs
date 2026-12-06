using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D506 (#764): the member side of a bot chat. A send route calls <see cref="EnqueueAsync"/> before its save, so the member's
/// message and the turn the bot owes commit together; after the commit it calls <see cref="BotTurnSignal.Nudge"/>, so the
/// answer comes at once rather than at the worker's next poll.
/// </summary>
public static class BotTurns
{
    /// <summary>Adds a turn when the other person in the chat is an official bot and the message is something to answer.</summary>
    /// <param name="conversation">D527 (PR 868 review): <c>Bots:Handoff:Conversation:Enabled</c>. A text sent while a request is
    /// open is bound to that request here, in the send's own transaction under the conversation lock (the lock staff take before
    /// they resolve or cancel), so a follow-up whose turn runs after a resolve, cancel or release still lands in the request.</param>
    /// <param name="photo">D556 (#893): the message is a photo uploaded for the team (<see cref="HandoffPhotoPolicy"/>, decided by the
    /// send under the same lock); it is bound to the open request the same way.</param>
    public static async Task<bool> EnqueueAsync(SwoovrDbContext db, Message message, Guid member, Guid other, DateTimeOffset now, CancellationToken cancellationToken,
        BotCard? card = null, string? optionId = null, bool conversation = false, bool photo = false)
    {
        if (BotTurnPolicy.InputFor(message.Kind) is not { } input) return false;
        if (!await db.MemberProfiles.AnyAsync(p => p.AccountId == other && p.Bot, cancellationToken)) return false;
        if (photo && message.Kind == MessageKind.Photo && message.MediaId is { } media && card is null
            && await OpenPhotoRequestAsync(db, message.ConversationId, member, cancellationToken) is { } photoRequest
            && !await CloseMayBeQueuedAsync(db, message.ConversationId, member, cancellationToken))
            db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = photoRequest, MessageId = message.Id, FromTeam = false, Text = "", SentAt = message.SentAt, MediaId = media });
        if (conversation && input == BotInputKind.Text && card is null
            && await db.BotHandoffs.Where(h => h.ConversationId == message.ConversationId && h.MemberAccountId == member
                    && (h.Status == BotHandoffStatus.Pending || h.Status == BotHandoffStatus.Assigned) && h.SharesFollowUps)
                .Select(h => (Guid?)h.Id).SingleOrDefaultAsync(cancellationToken) is { } open
            && BotHandoffPolicy.Route(true, true, BotInputKind.Text, message.Body, false) == BotHandoffRoute.Team
            && !await CloseMayBeQueuedAsync(db, message.ConversationId, member, cancellationToken))
            db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = open, MessageId = message.Id, FromTeam = false, Text = message.Body, SentAt = message.SentAt });
        db.BotTurns.Add(new BotTurn
        {
            Id = Guid.NewGuid(), ConversationId = message.ConversationId, BotAccountId = other, MemberAccountId = member, TriggerMessageId = message.Id,
            InputKind = input, Status = BotTurnStatus.Pending, CreatedAt = now, NextAttemptAt = now, CardMessageId = card?.MessageId, OptionId = optionId,
        });
        return true;
    }

    /// <summary>D556 (#893): the open request in this chat whose accepted consent shares photos (and follow-ups), if any.</summary>
    public static Task<Guid?> OpenPhotoRequestAsync(SwoovrDbContext db, Guid conversation, Guid member, CancellationToken cancellationToken) =>
        db.BotHandoffs.Where(h => h.ConversationId == conversation && h.MemberAccountId == member
                && (h.Status == BotHandoffStatus.Pending || h.Status == BotHandoffStatus.Assigned) && h.SharesFollowUps && h.SharesPhotos)
            .Select(h => (Guid?)h.Id).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// D527 (PR 868 review, round 2): an earlier turn of this member's, not yet answered, that might close the request: a card
    /// choice (any option, so Close request on any card) or a typed close word. Read under the send's conversation lock, which the
    /// responder holds while it answers a turn, so the answer is exact for this send. While one waits, a new text isn't bound
    /// (staff could read it before the close is answered); its own turn decides later, after the close, like any message.
    /// </summary>
    private static async Task<bool> CloseMayBeQueuedAsync(SwoovrDbContext db, Guid conversation, Guid member, CancellationToken cancellationToken)
    {
        var waiting = db.BotTurns.Where(t => t.ConversationId == conversation && t.MemberAccountId == member && t.Status == BotTurnStatus.Pending);
        if (await waiting.AnyAsync(t => t.OptionId != null || t.InputKind == BotInputKind.Choice, cancellationToken)) return true;
        var texts = await waiting.Where(t => t.InputKind == BotInputKind.Text)
            .Join(db.Messages, t => t.TriggerMessageId, m => m.Id, (t, m) => m.Body).ToListAsync(cancellationToken);
        return texts.Any(BotHandoffPolicy.CloseWords);
    }
}

/// <summary>An in-memory nudge (conversation ids) so a fresh turn is answered at once. Losing one is harmless: the worker polls.</summary>
public sealed class BotTurnSignal
{
    private readonly Channel<Guid> channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropWrite });
    public void Nudge(Guid conversation) => channel.Writer.TryWrite(conversation);
    public ChannelReader<Guid> Reader => channel.Reader;
}

/// <summary>
/// D506: answers the pending turns of one conversation, oldest first, one turn per transaction under the conversation's row
/// lock, so two hosts, a retry or two quick messages never answer twice or out of order. The bot's messages, the conversation
/// state and the turn's "done" commit together. A provider failure leaves the turn pending with a back-off (and later turns
/// wait behind it), and after <see cref="BotTurnPolicy.MaxAttempts"/> it is cancelled. A closed chat, a block, an inactive or
/// sanctioned member, or a bot that is no longer a bot cancels every pending turn. Logs ids, counts and codes only.
/// </summary>
public sealed class BotResponder(SwoovrDbContext db, IServiceProvider services, BotProviderRouter providers, TimeProvider clock, ILogger<BotResponder> log)
{
    private const int MaxTurnsPerPass = 20;

    /// <summary>Answers what is due in one conversation. Returns the number of bot messages written.</summary>
    public async Task<int> AnswerAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var written = 0;
        for (var pass = 0; pass < MaxTurnsPerPass; pass++)
        {
            var head = await db.BotTurns.AsNoTracking().Where(t => t.ConversationId == conversationId && t.Status == BotTurnStatus.Pending)
                .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).FirstOrDefaultAsync(cancellationToken);
            if (head is null || head.NextAttemptAt > clock.GetUtcNow()) break;
            var step = await AnswerOneAsync(head, cancellationToken);
            if (step < 0) break;
            written += step;
        }
        return written;
    }

    /// <summary>
    /// The conversations whose oldest pending turn is due, oldest first. PR 780 review: a later due turn waits behind a turn
    /// that is backing off, so such a chat isn't due and never fills the batch.
    /// </summary>
    public static Task<List<Guid>> DueAsync(SwoovrDbContext db, DateTimeOffset now, int take, CancellationToken cancellationToken) =>
        db.BotTurns.Where(t => t.Status == BotTurnStatus.Pending && t.NextAttemptAt <= now
                && !db.BotTurns.Any(o => o.ConversationId == t.ConversationId && o.Status == BotTurnStatus.Pending && o.CreatedAt < t.CreatedAt))
            .OrderBy(t => t.CreatedAt).Select(t => t.ConversationId).Distinct().Take(take).ToListAsync(cancellationToken);

    /// <returns>Messages written, 0 when the turn was cancelled, -1 when it failed and waits.</returns>
    private async Task<int> AnswerOneAsync(BotTurn head, CancellationToken cancellationToken)
    {
        List<Message> sent = [];
        List<Guid> closed = [];
        // PR 782 review: the attempt count this responder saw under the lock; a failure is recorded only if it is still that.
        var observed = head.Attempts;
        db.ChangeTracker.Clear();
        try
        {
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, head.MemberAccountId, cancellationToken);
            await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM conversations WHERE id = {head.ConversationId} FOR UPDATE", cancellationToken);
            var now = clock.GetUtcNow();
            var turn = await db.BotTurns.SingleOrDefaultAsync(t => t.Id == head.Id, cancellationToken);
            // Another host answered it while this one waited for the lock.
            if (turn is not { Status: BotTurnStatus.Pending }) return 0;
            observed = turn.Attempts;
            // PR 780 review: another responder may have failed it meanwhile and set its back-off; it waits, and so do later turns.
            if (turn.NextAttemptAt > now) return -1;
            if (await UnavailableAsync(turn, now, cancellationToken) is { } reason)
            {
                await CancelPendingAsync(turn.ConversationId, reason, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                log.LogInformation("Bot turns cancelled ({Reason}) for conversation {Conversation}.", reason, turn.ConversationId);
                return 0;
            }
            var trigger = await db.Messages.AsNoTracking().SingleAsync(m => m.Id == turn.TriggerMessageId, cancellationToken);
            var conversation = await db.Conversations.SingleAsync(c => c.Id == turn.ConversationId, cancellationToken);
            var state = await db.BotConversationStates.SingleOrDefaultAsync(s => s.ConversationId == turn.ConversationId, cancellationToken);
            if (state is null)
            {
                state = new BotConversationState { ConversationId = turn.ConversationId, BotAccountId = turn.BotAccountId, ModeId = conversation.OriginModeId, CreatedAt = now, UpdatedAt = now };
                db.BotConversationStates.Add(state);
            }
            // A message the member deleted for both, or Swoovr removed, is answered as if it said nothing readable.
            var text = trigger.DeletedAt is null && trigger.ModerationRemovedAt is null && turn.InputKind == BotInputKind.Text ? trigger.Body : null;
            var input = new BotTurnInput(text is null && turn.InputKind == BotInputKind.Text ? BotInputKind.Media : turn.InputKind, text, turn.OptionId);
            // D510: a question with the team, and the waiting card's own options (menu, cancel), which the flow doesn't know.
            var handoff = state.HandoffId is { } waiting ? await db.BotHandoffs.SingleOrDefaultAsync(h => h.Id == waiting, cancellationToken) : null;
            if (handoff is not null && !BotHandoffPolicy.Open(handoff.Status)) (handoff, state.HandoffId) = (null, null);
            // D527 (#860): with the conversation switch on, the open request is a conversation with the team.
            // PR 868 review: only for a request whose accepted consent said follow-ups are shared; while the switch is off, none are.
            var conversationMode = handoff is { SharesFollowUps: true } && StructuredFlowProvider.ConversationEnabled(services.GetService<IConfiguration>());
            var waitingCard = turn.InputKind == BotInputKind.Choice && turn.CardMessageId is { } chosenCard
                && await db.BotCards.AnyAsync(c => c.MessageId == chosenCard && c.NodeId == BotCopy.PendingNodeId, cancellationToken);
            var waitingOption = waitingCard ? turn.OptionId : null;
            // PR 787 review: typing a number or label while the waiting card is open picks from that card, not the escalation step.
            // D527: not in a conversation with the team, where "2" or "Main menu" is a message for them (Close request has its words).
            if (handoff is not null && !conversationMode && text is not null && await db.BotCards.AnyAsync(c => c.ConversationId == turn.ConversationId && c.NodeId == BotCopy.PendingNodeId
                    && c.SupersededAt == null && c.ChosenAt == null, cancellationToken) && BotCardPolicy.Typed(text, BotCopy.PendingCard().Options) is { } typedOption)
                (waitingCard, waitingOption) = (true, typedOption.Id);
            var route = BotHandoffPolicy.Route(handoff is not null, conversationMode, turn.InputKind, text, waitingCard && waitingOption == BotCopy.CloseRequestOption);
            // D527 (PR 868 review): a text bound to a request when it was sent (BotTurns.EnqueueAsync) belongs to that request,
            // even if staff resolved, cancelled or released it before this turn ran; the bot says nothing for it.
            // Turns run in the order they were sent, so a bound text whose request the member has already closed was sent after
            // their Close request: it isn't for the team after all, and the bot answers it.
            // D556 (#893): a photo bound to the request when it was sent follows the same rule.
            var boundRow = turn.InputKind is BotInputKind.Text or BotInputKind.Media ? await db.BotHandoffMessages.SingleOrDefaultAsync(m => m.MessageId == trigger.Id, cancellationToken) : null;
            if (boundRow is not null && await db.BotHandoffs.AnyAsync(h => h.Id == boundRow.HandoffId && h.Status == BotHandoffStatus.Cancelled
                    && h.CancelReason == BotHandoffPolicy.CancelMember, cancellationToken))
            {
                db.BotHandoffMessages.Remove(boundRow);
                boundRow = null;
            }
            var bound = boundRow is not null;
            // D556 (#893): a photo uploaded for the team that didn't end up in a request (a Close request was waiting, or the member
            // closed it first) is removed, so it is never kept or shown as sent. PR 926 review: only once screened. One still pending
            // is left for its known-content screening to finish (a removal intent would skip it); screening then removes it, as no
            // request names it (MediaPipeline), or blocks it and opens the sender's case and hold.
            if (!bound && trigger.Kind == MessageKind.Photo && trigger.MediaId is { } unboundPhoto)
                await db.MediaItems.Where(i => i.Id == unboundPhoto && i.Purpose == HandoffPhotoPolicy.Purpose && i.RemovedAt == null
                    && (i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain))
                    .ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), cancellationToken);
            // PR 868 review, round 4: the send decides. A text goes to the team only if it was bound when it was sent, never
            // afresh here: one sent unbound (switch off then, or a Close request was waiting) is told it wasn't passed on.
            var notShared = route == BotHandoffRoute.Team && !bound;
            route = bound ? BotHandoffRoute.Team : notShared ? BotHandoffRoute.Media : route;
            var cancel = route == BotHandoffRoute.Close;
            if (route == BotHandoffRoute.Team)
            {
                // D527: the member's message is already in the request's thread (bound when sent); the bot says nothing (no card per message).
                (turn.Status, turn.CompletedAt, turn.Outcome, turn.FailureCode) = (BotTurnStatus.Done, now, BotOutcomes.ToTeam, null);
                turn.Attempts++;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return 0;
            }
            if (waitingCard || cancel) input = new BotTurnInput(BotInputKind.Text, "menu");
            // D507: the newest open card, so typed text can pick one of its options.
            var open = await db.BotCards.Where(c => c.ConversationId == turn.ConversationId && c.SupersededAt == null && c.ChosenAt == null)
                .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            // PR 782/784 review: a choice is read against the card it was made on (already closed by the choice): its version and step,
            // its options and the chosen option exactly as offered, never another open card or wherever the chat has moved since.
            var (pinnedVersion, pinnedNode) = (state.FlowVersionId, state.NodeId);
            if (turn.InputKind == BotInputKind.Choice && turn.CardMessageId is { } chosenOn
                && !waitingCard && await db.BotCards.AsNoTracking().SingleOrDefaultAsync(c => c.MessageId == chosenOn, cancellationToken) is { } madeOn)
            {
                open = madeOn;
                input = input with { Chosen = BotCardPolicy.Read(madeOn.Options).FirstOrDefault(o => o.Id == turn.OptionId) };
                // D510: the waiting card isn't a flow step, so it never becomes the pinned step.
                if (madeOn.NodeId is { } cardNode && cardNode != BotCopy.PendingNodeId) (pinnedVersion, pinnedNode) = (madeOn.FlowVersionId ?? state.FlowVersionId, cardNode);
            }
            var context = new BotTurnContext(turn.Id, turn.BotAccountId, turn.ConversationId, state.ModeId, pinnedVersion, pinnedNode, input,
                open is null ? null : BotCardPolicy.Read(open.Options), handoff is not null);
            // D527: a photo, place or album while the request is a conversation isn't passed on; the bot says so.
            // D541 (#893): the request's card is not posted again (it is still open in the chat) unless what it says has changed.
            var conversationSwitch = StructuredFlowProvider.ConversationEnabled(services.GetService<IConfiguration>());
            BotTurnResult result;
            if (route == BotHandoffRoute.Media)
            {
                // D556 (#893): for a request that shares photos (and the switch still on), a photo that wasn't passed on (sent unbound)
                // is told so; places and albums still never are. Any other request keeps "only text".
                var photosOn = handoff is { SharesPhotos: true } && StructuredFlowProvider.PhotosEnabled(services.GetService<IConfiguration>());
                List<BotOutput> said = [new BotTextOutput(notShared ? BotCopy.HandoffTextNotShared
                    : !photosOn ? BotCopy.HandoffMediaNotShared : trigger.Kind == MessageKind.Photo ? BotCopy.HandoffPhotoNotShared : BotCopy.HandoffPlacesNotShared)];
                if (handoff is not null && await BotHandoffSteps.RepostAsync(db, handoff, conversationSwitch, cancellationToken) is { } card) said.Add(card);
                result = new BotTurnResult(said, BotOutcomes.Answered, state.FlowVersionId, state.NodeId);
            }
            else result = await providers.Current.RespondAsync(context, cancellationToken);
            if (route != BotHandoffRoute.Media)
                result = await BotHandoffSteps.ApplyAsync(db, result, turn, trigger, state, handoff, cancel, now, cancellationToken, conversationSwitch,
                    StructuredFlowProvider.PhotosEnabled(services.GetService<IConfiguration>()));
            if (!BotTurnPolicy.Acceptable(result)) throw new BotAnswerRefusedException();
            var latest = await db.Messages.Where(m => m.ConversationId == turn.ConversationId).MaxAsync(m => (DateTimeOffset?)m.SentAt, cancellationToken) ?? now;
            var openCards = await OpenCardsAsync(turn.ConversationId, cancellationToken);
            // D541 (#893): while the request stays open, an answer without a card (the one-line "not passed on") leaves the
            // request's waiting card open, so Close request stays where the member last saw it.
            var keepsWaiting = handoff is not null && !cancel && !result.HandoffCancelled && state.HandoffId == handoff.Id && result.Outputs.All(o => o is BotTextOutput);
            sent.AddRange(BotOutputs.Write(db, turn.ConversationId, turn.BotAccountId, result, now, latest,
                keepsWaiting ? openCards.Where(c => c.NodeId != BotCopy.PendingNodeId) : openCards));
            closed.AddRange(openCards.Where(c => c.SupersededAt is not null).Select(c => c.MessageId));
            conversation.LastMessageAt = sent[^1].SentAt;
            (state.FlowVersionId, state.NodeId, state.UpdatedAt) = (result.FlowVersionId, result.NodeId, now);
            state.Revision++;
            (turn.Status, turn.CompletedAt, turn.Outcome, turn.FailureCode) = (BotTurnStatus.Done, now, result.Outcome, null);
            // D511: this turn's counts, in the same transaction, so they are kept exactly once.
            await BotInsightsRecorder.TurnAsync(db, now, turn.BotAccountId, state.ModeId, result, cancellationToken);
            turn.Attempts++;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            await FailedAsync(head.Id, observed, error.GetType().Name, cancellationToken);
            return -1;
        }
        await DeliverAsync(head.MemberAccountId, head.BotAccountId, sent, closed, cancellationToken);
        return sent.Count;
    }

    private Task<List<BotCard>> OpenCardsAsync(Guid conversation, CancellationToken cancellationToken) =>
        db.BotCards.Where(c => c.ConversationId == conversation && c.SupersededAt == null && c.ChosenAt == null).ToListAsync(cancellationToken);

    /// <summary>Why a turn can no longer be answered, or null when it can.</summary>
    private async Task<string?> UnavailableAsync(BotTurn turn, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await MessagingEndpoints.OpenAsync(db, turn.ConversationId, turn.BotAccountId, cancellationToken) is null) return BotTurnCancel.Closed;
        if (!await db.MemberProfiles.AnyAsync(p => p.AccountId == turn.BotAccountId && p.Bot, cancellationToken)) return BotTurnCancel.NotABot;
        // PR 785 review: the bot's own sanctions count too (a suspension or a NoMessages restriction leaves its status Active).
        if (!await MessagingEndpoints.ParticipatesAsync(db, turn.BotAccountId, now, cancellationToken)
            || !await MessagingEndpoints.ParticipatesAsync(db, turn.MemberAccountId, now, cancellationToken)) return BotTurnCancel.Unavailable;
        return null;
    }

    private async Task CancelPendingAsync(Guid conversationId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var pending in await db.BotTurns.Where(t => t.ConversationId == conversationId && t.Status == BotTurnStatus.Pending).ToListAsync(cancellationToken))
            (pending.Status, pending.CompletedAt, pending.Outcome) = (BotTurnStatus.Cancelled, now, reason);
    }

    /// <summary>
    /// Records a failed attempt with one conditional update: only while the turn is still pending with the attempt count this
    /// responder saw. PR 782 review: after this responder released its lock, another may already have answered or failed it;
    /// then nothing is changed (no lost back-off, no double count, no failure recorded over an answer).
    /// </summary>
    private async Task FailedAsync(Guid turnId, int observed, string code, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var attempts = observed + 1;
        code = code.Length > 64 ? code[..64] : code;
        var turns = db.BotTurns.Where(t => t.Id == turnId && t.Status == BotTurnStatus.Pending && t.Attempts == observed);
        var changed = attempts >= BotTurnPolicy.MaxAttempts
            ? await turns.ExecuteUpdateAsync(u => u.SetProperty(t => t.Attempts, attempts).SetProperty(t => t.FailureCode, code).SetProperty(t => t.Status, BotTurnStatus.Cancelled)
                .SetProperty(t => t.CompletedAt, now).SetProperty(t => t.Outcome, BotTurnCancel.Failed), cancellationToken)
            : await turns.ExecuteUpdateAsync(u => u.SetProperty(t => t.Attempts, attempts).SetProperty(t => t.FailureCode, code)
                .SetProperty(t => t.NextAttemptAt, now + BotTurnPolicy.Backoff(attempts)), cancellationToken);
        if (changed == 1) log.LogWarning("Bot turn {Turn} not answered ({Code}, attempt {Attempts}).", turnId, code, attempts);
    }

    /// <summary>
    /// PR 784 review: the replaced cards the member may still see. Never one they hid, or one from before they hid the chat (the
    /// history's own rules), so a live update can't bring back what they removed from view.
    /// </summary>
    public static async Task<Dictionary<Guid, Message>> VisibleAsync(SwoovrDbContext db, Guid member, Guid conversation, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var hiddenAt = await db.ConversationHides.Where(h => h.AccountId == member && h.ConversationId == conversation).Select(h => (DateTimeOffset?)h.HiddenAt)
            .SingleOrDefaultAsync(cancellationToken);
        return await db.Messages.AsNoTracking().Where(m => ids.Contains(m.Id) && !db.MessageHides.Any(h => h.MessageId == m.Id && h.AccountId == member)
                && (hiddenAt == null || m.SentAt > hiddenAt))
            .ToDictionaryAsync(m => m.Id, cancellationToken);
    }

    /// <summary>After the commit: the member gets the bot's messages like any message (live push, unread, "message" notification).</summary>
    private async Task DeliverAsync(Guid member, Guid bot, IReadOnlyList<Message> sent, IReadOnlyList<Guid> closed, CancellationToken cancellationToken)
    {
        // Without the API host (the persistence checks) there is nobody to tell; the messages are already saved.
        if (sent.Count == 0 || services.GetService<Notifications.Notifier>() is not { } notifier) return;
        var now = clock.GetUtcNow();
        // PR 782 review: a card the new one replaced is pushed again (same id, now closed), so open chats disable it at once.
        if (closed.Count > 0)
        {
            var replaced = await db.BotCards.AsNoTracking().Where(c => closed.Contains(c.MessageId)).ToListAsync(cancellationToken);
            var messages = await VisibleAsync(db, member, sent[0].ConversationId, closed, cancellationToken);
            foreach (var card in replaced)
                if (messages.GetValueOrDefault(card.MessageId) is { } cardMessage)
                    await BetaMessageAudience.SendAsync(services, member, MessagingEndpoints.View(cardMessage, member, now, card: card), cancellationToken);
        }
        var cards = await db.BotCards.AsNoTracking().Where(c => sent.Select(m => m.Id).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, cancellationToken);
        foreach (var message in sent)
            await BetaMessageAudience.SendAsync(services, member, MessagingEndpoints.View(message, member, now, card: cards.GetValueOrDefault(message.Id)), cancellationToken);
        await notifier.NotifyAsync(member, NotificationKind.Message, bot, null, sent[0].ConversationId, now, cancellationToken, sent[^1].Body);
    }
}

/// <summary>
/// D507: writes a provider's answer as the bot's messages (text, or a card with its <see cref="BotCard"/> row), in order, after
/// the newest message. A new card supersedes every card still open in the chat, so only the newest can be answered. Shared by
/// the responder and the welcome at accept (D508).
/// </summary>
public static class BotOutputs
{
    public static List<Message> Write(SwoovrDbContext db, Guid conversation, Guid bot, BotTurnResult result, DateTimeOffset now, DateTimeOffset latest, IEnumerable<BotCard> open)
    {
        List<Message> sent = [];
        // PR 786 review: any answer moves the chat on, so every card still open is closed, card or not in this answer; a new
        // card is then the only open one.
        if (result.Outputs.Count > 0) foreach (var old in open) old.SupersededAt ??= now;
        foreach (var (output, index) in result.Outputs.Select((o, i) => (o, i)))
        {
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = bot, SentAt = BotTurnPolicy.SentAt(now, latest, index) };
            switch (output)
            {
                case BotTextOutput text: (message.Kind, message.Body) = (MessageKind.Text, text.Text); break;
                case BotCardOutput card:
                    (message.Kind, message.Body) = (MessageKind.BotCard, BotCardPolicy.Fallback(card.Prompt, card.Options));
                    // A second card in one answer supersedes the first, so only the last is ever open.
                    foreach (var earlier in db.ChangeTracker.Entries<BotCard>().Where(e => e.State == EntityState.Added && e.Entity.ConversationId == conversation))
                        earlier.Entity.SupersededAt ??= now;
                    db.BotCards.Add(new BotCard
                    {
                        MessageId = message.Id, ConversationId = conversation, FlowVersionId = result.FlowVersionId, NodeId = card.NodeId ?? result.NodeId,
                        Prompt = card.Prompt, Options = BotCardPolicy.Write(card.Options), CreatedAt = message.SentAt,
                    });
                    break;
            }
            db.Messages.Add(message);
            sent.Add(message);
        }
        return sent;
    }
}

/// <summary>A provider returned something the responder may not write (no output, too many, unclean text, unknown outcome).</summary>
public sealed class BotAnswerRefusedException() : InvalidOperationException("The bot provider's answer was refused.");

/// <summary>
/// D506 kill switch: picks the provider named by <c>Bots:Provider</c> (default "structured"). Only an allowed key with a
/// registered provider may be configured; anything else stops the API at start (<see cref="Validate"/>).
/// </summary>
public sealed class BotProviderRouter(IEnumerable<IBotResponseProvider> registered, IConfiguration configuration)
{
    public IBotResponseProvider Current { get; } = Resolve(registered, configuration);

    public static string Configured(IConfiguration configuration) => configuration["Bots:Provider"] is { Length: > 0 } key ? key : BotProviders.Structured;

    private static IBotResponseProvider Resolve(IEnumerable<IBotResponseProvider> registered, IConfiguration configuration)
    {
        var key = Configured(configuration);
        if (!BotProviders.Allowed.Contains(key)) throw new InvalidOperationException("Bots:Provider must be one of: " + string.Join(", ", BotProviders.Allowed) + ".");
        return registered.SingleOrDefault(p => p.Key == key) ?? throw new InvalidOperationException("No bot provider is registered for Bots:Provider.");
    }

    /// <summary>Fails start-up when the configuration names a provider that isn't allowed.</summary>
    public static void Validate(IConfiguration configuration)
    {
        if (!BotProviders.Allowed.Contains(Configured(configuration)))
            throw new InvalidOperationException("Bots:Provider must be one of: " + string.Join(", ", BotProviders.Allowed) + ".");
    }
}

/// <summary>
/// D506: answers bot turns. Wakes on a nudge (a fresh message) and polls every few seconds for anything due (after a restart,
/// a failure's back-off, or a nudge lost). Each conversation is answered in its own scope. On by default with a database
/// (<c>Bots:Responder:Worker</c> turns it off for a host).
/// </summary>
public sealed class BotResponderWorker(IServiceScopeFactory scopes, BotTurnSignal signal, TimeProvider clock, ILogger<BotResponderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var nudges = Task.Run(() => NudgesAsync(token), token);
        while (!token.IsCancellationRequested)
        {
            try
            {
                List<Guid> due;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                    var now = clock.GetUtcNow();
                    due = await BotResponder.DueAsync(db, now, BotTurnPolicy.Batch, token);
                }
                foreach (var conversation in due) await AnswerAsync(conversation, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            { log.LogError("Bot responder poll failed ({ErrorType}); it tries again.", error.GetType().Name); }
            try { await Task.Delay(BotTurnPolicy.Poll, clock, token); } catch (OperationCanceledException) { break; }
        }
        try { await nudges; } catch (OperationCanceledException) { }
    }

    private async Task NudgesAsync(CancellationToken token)
    {
        await foreach (var conversation in signal.Reader.ReadAllAsync(token))
            await AnswerAsync(conversation, token);
    }

    private async Task AnswerAsync(Guid conversation, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BotResponder>().AnswerAsync(conversation, token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        { log.LogError("Bot responder failed for conversation {Conversation} ({ErrorType}).", conversation, error.GetType().Name); }
    }
}
