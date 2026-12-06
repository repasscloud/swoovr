using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>
/// D510 (#768): what the responder does around a provider's answer when a person is involved. It runs inside the turn's
/// transaction, under the conversation lock, so a handoff is created, cancelled or noted exactly once.
/// - **Accepting the offer** creates one handoff with the member's last unanswered question (and nothing else from the chat),
///   then says so and shows the waiting card. Without such a question it asks the member to type one first. With a handoff
///   already open it shows the waiting card again.
/// - **Cancelling** (the waiting card's option, the flow's cancel option, or typing "cancel") closes the open handoff.
/// - **While a question waits**, anything the flow can't answer gets the waiting card instead of a second offer. Those
///   messages are not added to the handoff.
/// - **A fallback to typed text** remembers that message as the question a later "yes, pass it on" would share.
///
/// D527 (#860), with <c>Bots:Handoff:Conversation:Enabled</c> on: the offer adds one fixed line before the consent card saying
/// that what the member types while the request is open also goes to the team, and the waiting card offers only Close request.
/// Typed text while the request is open never reaches here: the responder adds it to the request's thread and stays quiet.
///
/// D541 (#893): the waiting card isn't repeated while it is usable. Later turns that would show it again (more unanswered
/// text, a second "pass it on", a photo, a text that wasn't passed on) get one line saying it wasn't passed on while the card
/// in the chat is still open with the same words. It is posted again when no open one is left (a flow card the member moved
/// on to closed it) or when what it says has changed (the conversation switch turned off or on mid-request), so Close request
/// is always there and the card never claims more or less sharing than is true.
/// </summary>
public static class BotHandoffSteps
{
    public static async Task<BotTurnResult> ApplyAsync(SwoovrDbContext db, BotTurnResult result, BotTurn turn, Message trigger, BotConversationState state,
        BotHandoff? handoff, bool cancel, DateTimeOffset now, CancellationToken cancellationToken, bool conversation = false, bool photos = false)
    {
        var outputs = result.Outputs.ToList();
        // D527 (PR 868 review): the waiting card says what this request shares: follow-ups only if its consent said so.
        BotCardOutput Waiting(BotHandoff request) => WaitingCard(request, conversation);
        // D541: the request's card again only if no usable one is open or what it says changed; otherwise one line.
        async Task<List<BotOutput>> Again(BotHandoff request) =>
            await RepostAsync(db, request, conversation, cancellationToken) is { } card ? [card] : [new BotTextOutput(BotCopy.HandoffStillOpen)];
        if (cancel || result.HandoffCancelled)
        {
            if (handoff is not null)
            {
                (handoff.Status, handoff.ClosedAt, handoff.CancelReason) = (BotHandoffStatus.Cancelled, now, BotHandoffPolicy.CancelMember);
                handoff.Revision++;
                Audit.Record(db, now, turn.MemberAccountId, "account", "bot.handoff-cancelled", "bot-handoff", handoff.Id.ToString(), BotHandoffPolicy.CancelMember);
            }
            state.HandoffId = null;
            if (!result.HandoffCancelled) outputs.Insert(0, new BotTextOutput(BotCopy.HandoffCancelled));
            return result with { Outputs = outputs, Event = handoff is not null ? BotMetrics.HandoffCancelled : null };
        }
        if (result.Outcome == BotOutcomes.HandoffRequested)
        {
            if (handoff is not null) return result with { Outputs = await Again(handoff) };
            var question = state.PendingQuestionMessageId is { } asked
                ? await db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == asked && m.ConversationId == turn.ConversationId && m.SenderAccountId == turn.MemberAccountId
                    && m.Kind == MessageKind.Text && m.DeletedAt == null && m.ModerationRemovedAt == null, cancellationToken)
                : null;
            if (question is null) return result with { Outputs = [new BotTextOutput(BotCopy.HandoffNeedsQuestion)], Outcome = BotOutcomes.Answered };
            var created = new BotHandoff
            {
                Id = Guid.NewGuid(), ConversationId = turn.ConversationId, BotAccountId = turn.BotAccountId, MemberAccountId = turn.MemberAccountId, ModeId = state.ModeId,
                FlowVersionId = state.FlowVersionId, NodeId = state.NodeId, Reason = BotHandoffPolicy.ReasonFallback, Question = question.Body, QuestionMessageId = question.Id,
                Status = BotHandoffStatus.Pending, CreatedAt = now, Revision = 1,
                // D527 (PR 868 review): follow-ups are shared only if the offer accepted carried that line and the switch is on now.
                SharesFollowUps = conversation && state.FollowUpsOffered,
                // D556 (#893): photos likewise, only if the accepted offer's line said so and the photos switch is on now.
                SharesPhotos = conversation && state.FollowUpsOffered && photos && state.PhotosOffered,
            };
            (state.FollowUpsOffered, state.PhotosOffered) = (false, false);
            db.BotHandoffs.Add(created);
            (state.HandoffId, state.PendingQuestionMessageId) = (created.Id, null);
            // The member's consent is the action; ids and the mode only, never the question.
            Audit.Record(db, now, turn.MemberAccountId, "account", "bot.handoff-created", "bot-handoff", created.Id.ToString(), state.ModeId);
            return result with { Outputs = [new BotTextOutput(BotCopy.HandoffCreated), Waiting(created)], Event = BotMetrics.HandoffAccepted };
        }
        // PR 785 review: while a question waits, the bot never offers (or declines) a handoff again, for any input (text, a photo,
        // a place): the member gets the waiting card, with its real cancel, rather than a "nothing has been shared" that isn't true.
        if (handoff is not null && (result.Outcome == BotOutcomes.HandoffOffered || result.Outputs.Any(o => o is BotTextOutput { Text: BotCopy.HandoffDeclined })))
            return result with { Outputs = await Again(handoff), Outcome = BotOutcomes.Answered, NodeId = state.NodeId, FlowVersionId = state.FlowVersionId, Event = null };
        if (handoff is not null && result.Outcome == BotOutcomes.Fallback && turn.InputKind == BotInputKind.Text)
            return result with { Outputs = await Again(handoff), NodeId = state.NodeId, FlowVersionId = state.FlowVersionId };
        // D527: the consent card says what is shared (authored); this fixed line, just before it, adds what the conversation shares.
        // PR 868 review: every offer records whether it carried that line, so only an offer that did can share follow-ups.
        if (handoff is null && result.Outcome == BotOutcomes.HandoffOffered)
        {
            (state.FollowUpsOffered, state.PhotosOffered) = (false, false);
            if (conversation && outputs.Count < BotTurnPolicy.MaxOutputs && outputs.FindLastIndex(o => o is BotCardOutput) is var consentAt and >= 0)
            {
                // D556 (#893): with photos on, the line says photos go to the team too.
                outputs.Insert(consentAt, new BotTextOutput(photos ? BotCopy.HandoffConversationConsentPhotos : BotCopy.HandoffConversationConsent));
                result = result with { Outputs = outputs };
                (state.FollowUpsOffered, state.PhotosOffered) = (true, photos);
            }
        }
        // PR 787 review: also when the fallback step is an escalation (the outcome is then the offer, but the question went unanswered).
        if ((result.Outcome == BotOutcomes.Fallback || result.Unanswered) && turn.InputKind == BotInputKind.Text && trigger.Kind == MessageKind.Text && trigger.DeletedAt is null)
            state.PendingQuestionMessageId = trigger.Id;
        return result;
    }

    /// <summary>D527: the waiting card for a request, saying what it shares (follow-ups only if its consent covered them and the switch is on).</summary>
    public static BotCardOutput WaitingCard(BotHandoff request, bool conversation) =>
        BotCopy.PendingCard(conversation && request.SharesFollowUps) with { NodeId = BotCopy.PendingNodeId };

    /// <summary>
    /// D541 (#893): the waiting card to post again for an open request, or null when one posted for it is still open (neither
    /// superseded nor chosen, so Close request still works) and says the same. The card isn't repeated while it is usable; it
    /// comes back when the member moved on to a flow card (Main menu, a topic), which closed it, or when what it says changed.
    /// </summary>
    public static async Task<BotCardOutput?> RepostAsync(SwoovrDbContext db, BotHandoff request, bool conversation, CancellationToken cancellationToken)
    {
        var card = WaitingCard(request, conversation);
        var usable = await db.BotCards.AsNoTracking().AnyAsync(c => c.ConversationId == request.ConversationId && c.NodeId == BotCopy.PendingNodeId
            && c.CreatedAt >= request.CreatedAt && c.SupersededAt == null && c.ChosenAt == null && c.Prompt == card.Prompt, cancellationToken);
        return usable ? null : card;
    }
}
