using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Connections;

/// <summary>
/// D507 (#765): a member chooses an option on an official bot's card. The choice is a "botChoice" message (the option's label,
/// the member's own words in the thread) with every send rule of the chat: connected, open, restrictions and the rate limit.
/// The server checks the card itself, under the conversation's lock:
/// - it belongs to this chat and was sent by the other person, who is an official bot;
/// - it is the chat's newest open card, not yet answered;
/// - the option is one it offered.
///
/// Anything else is refused with no effect, so a stale, repeated or invented choice never reaches the bot. The client sends an
/// option id only, never an action, target or provider. A link option is opened by the client and never chosen here. The
/// bot's answer comes from the responder (D506).
/// </summary>
public static partial class MessagingEndpoints
{
    public static void MapBotCards(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/conversations/{id:guid}/bot-cards/{messageId:guid}/select", ChooseBotOptionAsync);
    }

    private static async Task<IResult> ChooseBotOptionAsync(Guid id, Guid messageId, BotChoiceRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        if (current!.Enforcement.NoMessages) return RestrictedProblem(current.Enforcement, "messages", "You can't send messages right now.");
        if (!BotCardPolicy.ValidId(request.OptionId)) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.BotOptionUnknown, "Choose one of the options on the card.");
        var (db, me, now) = (accounts.Db!, current.Account!.Id, clock.GetUtcNow());
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return NotAvailable();
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        await using var transaction = await LockAsync(db, id, me, cancellationToken);
        now = clock.GetUtcNow();
        var conversation = await OpenAsync(db, id, me, cancellationToken);
        if (conversation is null) return NotAvailable();
        var other = conversation.PairLow == me ? conversation.PairHigh : conversation.PairLow;
        if (!await db.MemberProfiles.AnyAsync(p => p.AccountId == other && p.Bot, cancellationToken)) return NotAvailable();
        var card = await db.BotCards.SingleOrDefaultAsync(c => c.MessageId == messageId && c.ConversationId == id
            && db.Messages.Any(m => m.Id == messageId && m.SenderAccountId == other && m.Kind == MessageKind.BotCard && m.DeletedAt == null && m.ModerationRemovedAt == null), cancellationToken);
        switch (BotCardPolicy.CanChoose(card, request.OptionId))
        {
            case BotChoiceRefusal.None: break;
            case BotChoiceRefusal.NotFound: return NotAvailable();
            case BotChoiceRefusal.Stale: return Problem(StatusCodes.Status409Conflict, ProblemCodes.BotCardStale, "That card has already been answered. Choose from the newest one.");
            default: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.BotOptionUnknown, "Choose one of the options on the card.");
        }
        var option = BotCardPolicy.Read(card!.Options).Single(o => o.Id == request.OptionId);
        switch (MessagingPolicy.CanSend(await SendFactsAsync(db, current.Profile!.Bot, me, other, id, now, cancellationToken), option.Label))
        {
            case SendRefusal.None: break;
            case SendRefusal.AwaitingReply: return AwaitingReply();
            case SendRefusal.RateLimited: return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "That's a lot of messages. Slow down a little.");
            default: return NotAvailable();
        }
        var message = new Message { Id = Guid.NewGuid(), ConversationId = id, SenderAccountId = me, Kind = MessageKind.BotChoice, Body = option.Label, SentAt = now };
        (card.ChosenOptionId, card.ChosenAt) = (option.Id, now);
        db.Messages.Add(message);
        var botTurn = await Swoovr.Api.Bots.BotTurns.EnqueueAsync(db, message, me, other, now, cancellationToken, card, option.Id);
        conversation.LastMessageAt = now;
        // Ids and the option id only (a machine value the bot defined), never the label.
        Audit.Record(db, now, me, "account", "bot.option-chosen", "message", card.MessageId.ToString(), option.Id);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await barrier.DisposeAsync();
        await lifecycle.DisposeAsync();
        await MemberMutationAuthority.ReleaseForEffectsAsync(accounts.Services);
        // The member's other sessions see the choice and the card closed (the same message id, so clients update it in place).
        // PR 784 review: only while the member can still see the card (not hidden by them in another session, nor the chat).
        if ((await Swoovr.Api.Bots.BotResponder.VisibleAsync(db, me, id, [card.MessageId], cancellationToken)).GetValueOrDefault(card.MessageId) is { } cardMessage)
            await BetaMessageAudience.SendAsync(accounts.Services, me, View(cardMessage, me, now, card: card), cancellationToken);
        await BetaMessageAudience.SendAsync(accounts.Services, me, View(message, me, now), cancellationToken);
        // PR 784 review: the bot is nudged only after the choice went out, so its answer can't overtake it on the member's screens.
        if (botTurn) accounts.Services.GetRequiredService<Swoovr.Api.Bots.BotTurnSignal>().Nudge(id);
        return Results.Created($"/api/messages/{message.Id}", View(message, me, now));
    }
}
