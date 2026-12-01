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
/// </summary>
public static class BotHandoffSteps
{
    public static async Task<BotTurnResult> ApplyAsync(SwoovrDbContext db, BotTurnResult result, BotTurn turn, Message trigger, BotConversationState state,
        BotHandoff? handoff, bool cancel, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var outputs = result.Outputs.ToList();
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
            if (handoff is not null) return result with { Outputs = [BotCopy.PendingCard() with { NodeId = BotCopy.PendingNodeId }] };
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
            };
            db.BotHandoffs.Add(created);
            (state.HandoffId, state.PendingQuestionMessageId) = (created.Id, null);
            // The member's consent is the action; ids and the mode only, never the question.
            Audit.Record(db, now, turn.MemberAccountId, "account", "bot.handoff-created", "bot-handoff", created.Id.ToString(), state.ModeId);
            return result with { Outputs = [new BotTextOutput(BotCopy.HandoffCreated), BotCopy.PendingCard() with { NodeId = BotCopy.PendingNodeId }], Event = BotMetrics.HandoffAccepted };
        }
        // PR 785 review: while a question waits, the bot never offers (or declines) a handoff again, for any input (text, a photo,
        // a place): the member gets the waiting card, with its real cancel, rather than a "nothing has been shared" that isn't true.
        if (handoff is not null && (result.Outcome == BotOutcomes.HandoffOffered || result.Outputs.Any(o => o is BotTextOutput { Text: BotCopy.HandoffDeclined })))
            return result with { Outputs = [BotCopy.PendingCard() with { NodeId = BotCopy.PendingNodeId }], Outcome = BotOutcomes.Answered, NodeId = state.NodeId, FlowVersionId = state.FlowVersionId, Event = null };
        if (handoff is not null && result.Outcome == BotOutcomes.Fallback && turn.InputKind == BotInputKind.Text)
            return result with { Outputs = [BotCopy.PendingCard() with { NodeId = BotCopy.PendingNodeId }], NodeId = state.NodeId, FlowVersionId = state.FlowVersionId };
        // PR 787 review: also when the fallback step is an escalation (the outcome is then the offer, but the question went unanswered).
        if ((result.Outcome == BotOutcomes.Fallback || result.Unanswered) && turn.InputKind == BotInputKind.Text && trigger.Kind == MessageKind.Text && trigger.DeletedAt is null)
            state.PendingQuestionMessageId = trigger.Id;
        return result;
    }
}
