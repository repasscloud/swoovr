using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Connections;

/// <summary>
/// D494 (issue 735, CONFIRMED): an official bot accepts a member's connection request straight away and, when an Admin set a
/// welcome in Admin → Bots, posts it as the first message of the new chat, sent as the bot. Bots still never sign in, never
/// use the API and never send requests (D124, RequestRefusal.SenderIsBot); this server-side path is the one exception to D108,
/// and only in answer to the member's own request. MessagingPolicy.CanSend keeps refusing a bot that writes first
/// (SendRefusal.BotMayOnlyReply). The requester gets what a human accept gives them (the request accepted, the "connection"
/// notification) and the welcome arrives like any received message (live push, unread count, "message" notification). The
/// audit holds ids and the mode only, never the welcome text.
/// </summary>
public static class BotAnswers
{
    /// <summary>A request a bot accepted, and the welcome it posted (null when it had none or the chat was already open).</summary>
    /// <param name="Menu">D508: the main-menu card sent straight after the welcome, when the bot's mode has a published flow.</param>
    public sealed record Accepted(ConnectionRequest Request, Message? Welcome, Message? Menu = null);

    /// <summary>
    /// Accepts one pending request sent to an active bot by a member it can still deal with (active, no block either way), and
    /// posts the bot's welcome into a new chat. Safe to run twice and from two hosts at once: only the update that moves the
    /// request from pending wins, so the welcome is posted once. Returns null when nothing changed (not pending, not to a bot,
    /// or someone is unavailable: the request then stays pending as it would for a person).
    /// </summary>
    public static async Task<Accepted?> AcceptAsync(SwoovrDbContext db, Guid requestId, DateTimeOffset now, CancellationToken cancellationToken, bool handoffAvailable = false)
    {
        var request = await db.ConnectionRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (request is not { Status: ConnectionRequestStatus.Pending }) return null;
        // Member writes can't recreate rows after a final deletion (MemberMutationAuthority); the shared barrier keeps the
        // message out of a preservation export in progress, as the send route does.
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, request.FromAccountId, cancellationToken);
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        for (var attempt = 0; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var bot = await db.MemberProfiles.AsNoTracking().Where(p => p.AccountId == request.ToAccountId && p.Bot)
                .Select(p => new { p.AccountId, p.BotWelcome }).SingleOrDefaultAsync(cancellationToken);
            if (bot is null || !await db.Accounts.AnyAsync(a => a.Id == bot.AccountId && a.Status == AccountStatus.Active, cancellationToken)
                || !await RequestEndpoints.ReachableAsync(db, bot.AccountId, request.FromAccountId, cancellationToken))
                return null;
            var won = await db.ConnectionRequests.Where(r => r.Id == requestId && r.Status == ConnectionRequestStatus.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ConnectionRequestStatus.Accepted).SetProperty(r => r.AnsweredAt, now), cancellationToken);
            if (won == 0) return null;
            Audit.Record(db, now, bot.AccountId, "system", "request.accepted", "connection-request", request.Id.ToString(), request.ModeId);
            // Answering reads the bot's own notification of the request, as a person's accept does.
            await db.Notifications.Where(n => n.AccountId == bot.AccountId && n.SubjectId == request.Id && n.ReadAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken);
            var (low, high) = (request.PairLow, request.PairHigh);
            var open = await db.Conversations.AnyAsync(c => c.PairLow == low && c.PairHigh == high && c.ClosedAt == null, cancellationToken);
            Message? welcome = null, menu = null;
            if (BotProfiles.WelcomeFor(bot.BotWelcome, open) is { } text)
            {
                // The chat starts in the accepted request's mode, as a member opening it from this connection would.
                var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now, OriginModeId = request.ModeId, LastMessageAt = now };
                welcome = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = bot.AccountId, Kind = MessageKind.Text, Body = text, SentAt = now };
                db.Conversations.Add(conversation);
                db.Messages.Add(welcome);
                Audit.Record(db, now, bot.AccountId, "system", "conversation.started", "conversation", conversation.Id.ToString());
                Audit.Record(db, now, bot.AccountId, "system", "message.bot-welcome", "conversation", conversation.Id.ToString(), request.ModeId);
                // D508 (CONFIRMED, owner 1 December 2026): the welcome is followed by the main menu, once, in the same save. A blank
                // welcome still sends nothing (D494), so no menu either; that chat gets the menu on the member's first message.
                if (await Swoovr.Api.Bots.BotFlowStore.CurrentAsync(db, bot.AccountId, request.ModeId, cancellationToken) is { } flow)
                {
                    // PR 786 review: the welcome's menu offers a person only where the structured provider would (D510).
                    var step = BotFlowEngine.Menu(flow, request.ModeId, handoffAvailable);
                    var result = new BotTurnResult(step.Outputs, step.Outcome, step.VersionId, step.NodeId);
                    menu = Swoovr.Api.Bots.BotOutputs.Write(db, conversation.Id, bot.AccountId, result, now, now, []).LastOrDefault();
                    db.BotConversationStates.Add(new BotConversationState { ConversationId = conversation.Id, BotAccountId = bot.AccountId, ModeId = request.ModeId,
                        FlowVersionId = step.VersionId, NodeId = step.NodeId, CreatedAt = now, UpdatedAt = now, Revision = 1 });
                }
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // The member opened a chat at the same moment (one open conversation per pair): try once more, which then
                // finds it open and posts no welcome.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                continue;
            }
            (request.Status, request.AnsweredAt) = (ConnectionRequestStatus.Accepted, now);
            return new(request, welcome, menu);
        }
    }

    /// <summary>
    /// After the accept is saved: the requester hears they're connected (as from a person's accept) and receives the welcome
    /// like any message: the live push to their open sessions (D323 audience) and the "message" notification. A failure
    /// here never undoes the accept (Notifier logs and carries on).
    /// </summary>
    public static async Task DeliverAsync(IServiceProvider services, Accepted accepted, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (request, welcome, menu) = accepted;
        var notifier = services.GetRequiredService<Notifications.Notifier>();
        await notifier.NotifyAsync(request.FromAccountId, NotificationKind.Connection, request.ToAccountId, request.ModeId, request.Id, now, cancellationToken);
        if (welcome is null) return;
        await BetaMessageAudience.SendAsync(services, request.FromAccountId, MessagingEndpoints.View(welcome, request.FromAccountId, now), cancellationToken);
        if (menu is not null)
        {
            var card = await services.GetRequiredService<SwoovrDbContext>().BotCards.AsNoTracking().SingleOrDefaultAsync(c => c.MessageId == menu.Id, cancellationToken);
            await BetaMessageAudience.SendAsync(services, request.FromAccountId, MessagingEndpoints.View(menu, request.FromAccountId, now, card: card), cancellationToken);
        }
        await notifier.NotifyAsync(request.FromAccountId, NotificationKind.Message, request.ToAccountId, null, welcome.ConversationId, now, cancellationToken, welcome.Body);
    }

    /// <summary>
    /// D494 (DEFAULT): requests to bots still pending from before this change (or left pending by a failure) are accepted, and
    /// welcomed, oldest first. Idempotent: an accepted request is never touched again. With <paramref name="services"/> the
    /// requesters are told as above; without them (checks) only the database changes. Returns how many were accepted.
    /// </summary>
    public static async Task<int> AcceptPendingAsync(SwoovrDbContext db, DateTimeOffset now, CancellationToken cancellationToken, IServiceProvider? services = null)
    {
        var pending = await (from r in db.ConnectionRequests
                             join p in db.MemberProfiles on r.ToAccountId equals p.AccountId
                             where r.Status == ConnectionRequestStatus.Pending && p.Bot
                             orderby r.CreatedAt, r.Id
                             select r.Id).ToListAsync(cancellationToken);
        var count = 0;
        foreach (var id in pending)
        {
            var handoff = services?.GetService<IConfiguration>() is { } configuration && Swoovr.Api.Bots.StructuredFlowProvider.HandoffEnabled(configuration)
                && Swoovr.Api.Bots.StructuredFlowProvider.HandoffConnected;
            if (await AcceptAsync(db, id, now, cancellationToken, handoff) is not { } accepted) continue;
            count++;
            if (services is not null) await DeliverAsync(services, accepted, now, cancellationToken);
        }
        return count;
    }
}

/// <summary>
/// D494 (issue 735): runs <see cref="BotAnswers.AcceptPendingAsync"/> once when the API starts (registered only with a
/// database). Two hosts starting together are safe: each request is accepted, and welcomed, by one of them only. Logs a count
/// only; a failure is logged and the next start tries again.
/// </summary>
public sealed class BotAnswerStartup(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BotAnswerStartup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var accepted = await BotAnswers.AcceptPendingAsync(scope.ServiceProvider.GetRequiredService<SwoovrDbContext>(), clock.GetUtcNow(), stoppingToken, scope.ServiceProvider);
            if (accepted > 0) log.LogInformation("Bot requests: {Accepted} pending requests to bots accepted.", accepted);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        { log.LogError("Bot requests: accepting pending requests failed ({ErrorType}); the next start tries again.", error.GetType().Name); }
    }
}
