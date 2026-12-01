using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Connections;

/// <summary>
/// D479 (#569, Q202; CONFIRMED by the owner 29 November 2026). A connected member asks to see the other's albums from the
/// profile's ⋯ menu. It is an "albumRequest" card in their chat (started if they have none yet) with every send rule of a
/// message (connected and open, restrictions, bots, travellers, the rate and the unanswered limit), but no text, so nothing
/// is screened. Only the album owner sees it as a request, with Share an album (the D470 flow, unchanged, which answers it)
/// and Not now. The asker's card never changes and they are never told how it was answered. One request per pair per 30
/// days, either way round. Asking never says whether the other member has any albums, and sharing still follows D466/D470.
/// </summary>
public static partial class MessagingEndpoints
{
    /// <summary>Notification wording for an album request: no names, no albums.</summary>
    public const string AlbumRequestPreview = "Asked to see your albums";

    public static void MapAlbumRequests(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/people/{id:guid}/album-request", AskToSeeAlbumsAsync);
        api.MapPost("/album-requests/{id:guid}/not-now", AlbumRequestNotNowAsync);
    }

    /// <summary>Why a member can't ask now; None when they can (D479).</summary>
    public enum AlbumAskRefusal { None, NotConnected, Limited }

    /// <summary>
    /// D479 (202.1 A): the pair is connected now in a mode an album could be shared in (any available mode: an album may be
    /// assigned to any of them), with no block either way. Never whether the other member has albums.
    /// </summary>
    public static async Task<bool> AlbumConnectedAsync(SwoovrDbContext db, Guid me, Guid other, CancellationToken cancellationToken)
    {
        var (low, high) = ConnectionRequest.Pair(me, other);
        return await db.ConnectionRequests.AnyAsync(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null
                   && db.ConnectionModes.Any(m => m.Id == r.ModeId && m.Available), cancellationToken)
               && !await db.Blocks.AnyAsync(b => (b.BlockerAccountId == me && b.BlockedAccountId == other) || (b.BlockerAccountId == other && b.BlockedAccountId == me), cancellationToken);
    }

    /// <summary>D479: whether this member may ask the other now (connected in an album mode, and the pair's 30 days are over).</summary>
    public static async Task<AlbumAskRefusal> CanAskAsync(SwoovrDbContext db, Guid me, Guid other, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (me == other || !await AlbumConnectedAsync(db, me, other, cancellationToken)) return AlbumAskRefusal.NotConnected;
        var (low, high) = ConnectionRequest.Pair(me, other);
        var last = await db.AlbumRequests.Where(r => r.PairLow == low && r.PairHigh == high).MaxAsync(r => (DateTimeOffset?)r.CreatedAt, cancellationToken);
        return AlbumRequestPolicy.Limited(last, now) ? AlbumAskRefusal.Limited : AlbumAskRefusal.None;
    }

    /// <summary>D479: the request cards of a page of messages, for one viewer. Pending only for the owner, in an open chat.</summary>
    public static async Task<Dictionary<Guid, AlbumRequestCard>> AlbumRequestCardsAsync(SwoovrDbContext db, IEnumerable<Message> messages, Guid viewer, bool chatOpen,
        CancellationToken cancellationToken)
    {
        var ids = messages.Where(m => m.Kind == MessageKind.AlbumRequest).Select(m => m.Id).ToList();
        if (ids.Count == 0) return [];
        var requests = await db.AlbumRequests.AsNoTracking().Where(r => ids.Contains(r.MessageId)).ToListAsync(cancellationToken);
        return ids.ToDictionary(id => id, id => requests.FirstOrDefault(r => r.MessageId == id) is { } request
            ? new AlbumRequestCard(request.Id, AlbumRequestPolicy.Pending(request, viewer, chatOpen))
            : new AlbumRequestCard(Guid.Empty, false));
    }

    /// <summary>
    /// D479: sharing an album in this chat answers the other member's open requests in it (tracked, saved with the share).
    /// Returns their cards' messages, so the owner's chat can drop the buttons.
    /// </summary>
    public static async Task<List<Guid>> AnswerAlbumRequestsBySharingAsync(SwoovrDbContext db, Guid owner, Guid asker, Guid conversation, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var open = await db.AlbumRequests.Where(r => r.OwnerAccountId == owner && r.AskerAccountId == asker && r.ConversationId == conversation && r.AnsweredAt == null)
            .ToListAsync(cancellationToken);
        foreach (var request in open)
        {
            (request.AnsweredAt, request.Answer) = (now, AlbumRequestPolicy.Shared);
            Audit.Record(db, now, owner, "account", "album.request-answered", "album-request", request.Id.ToString(), AlbumRequestPolicy.Shared);
        }
        return open.Select(r => r.MessageId).ToList();
    }

    private static async Task<IResult> AskToSeeAlbumsAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        if (current!.Enforcement.NoMessages) return RestrictedProblem(current.Enforcement, "messages", "You can't send messages right now.");
        var (db, me, now) = (accounts.Db!, current.Account!.Id, clock.GetUtcNow());
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return NotConnectedForAlbums();
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        var other = await db.MemberProfiles.AsNoTracking().Where(p => p.PublicId == id).Select(p => (Guid?)p.AccountId).SingleOrDefaultAsync(cancellationToken);
        if (other is not { } owner || owner == me || !await AlbumConnectedAsync(db, me, owner, cancellationToken)) return NotConnectedForAlbums();
        // The pair's open chat, or a new one in the earliest album mode they're connected in (as Message starts one).
        var (low, high) = ConnectionRequest.Pair(me, owner);
        var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.PairLow == low && c.PairHigh == high && c.ClosedAt == null, cancellationToken);
        if (conversation is null)
        {
            var origin = await db.ConnectionRequests.Where(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null
                    && db.ConnectionModes.Any(m => m.Id == r.ModeId && m.Available))
                .OrderBy(r => r.AnsweredAt).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.ModeId).FirstOrDefaultAsync(cancellationToken);
            if (origin is null) return NotConnectedForAlbums();
            var started = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now, OriginModeId = origin };
            db.Conversations.Add(started);
            Audit.Record(db, now, me, "account", "conversation.started", "conversation", started.Id.ToString());
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); } // both started it at once: the unique index keeps one
            conversation = await db.Conversations.AsNoTracking().SingleAsync(c => c.PairLow == low && c.PairHigh == high && c.ClosedAt == null, cancellationToken);
        }
        // Serialised per chat, so two requests (either way round) can't both pass the 30 days.
        await using var transaction = await LockAsync(db, conversation.Id, me, cancellationToken);
        now = clock.GetUtcNow();
        var open = await OpenAsync(db, conversation.Id, me, cancellationToken);
        if (open is null) return NotConnectedForAlbums();
        switch (await CanAskAsync(db, me, owner, now, cancellationToken))
        {
            case AlbumAskRefusal.None: break;
            case AlbumAskRefusal.Limited: return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumRequestLimit, "You can't ask to see albums again yet.");
            default: return NotConnectedForAlbums();
        }
        switch (MessagingPolicy.CanSend(await SendFactsAsync(db, current.Profile!.Bot, me, owner, open.Id, now, cancellationToken), "album-request"))
        {
            case SendRefusal.None: break;
            case SendRefusal.BotMayOnlyReply: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.BotCannotInitiate, "Official bots reply only in conversations members start.");
            case SendRefusal.ArrivalRequired: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.ArrivalRequired, "You can reply, or write first once you've confirmed you've arrived.");
            case SendRefusal.AwaitingReply: return AwaitingReply();
            case SendRefusal.RateLimited: return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "That's a lot of messages. Slow down a little.");
            default: return NotConnectedForAlbums();
        }
        var message = new Message { Id = Guid.NewGuid(), ConversationId = open.Id, SenderAccountId = me, Kind = MessageKind.AlbumRequest, Body = "", SentAt = now };
        var request = new AlbumRequest { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, AskerAccountId = me, OwnerAccountId = owner, ConversationId = open.Id,
            MessageId = message.Id, CreatedAt = now };
        // D506 (#764): a message to an official bot leaves a turn for the responder, in the same save.
        var botTurn = await Swoovr.Api.Bots.BotTurns.EnqueueAsync(db, message, me, owner, now, cancellationToken);
        db.Messages.Add(message);
        db.AlbumRequests.Add(request);
        open.LastMessageAt = now;
        Audit.Record(db, now, me, "account", "album.requested", "album-request", request.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await barrier.DisposeAsync();
        await lifecycle.DisposeAsync();
        await MemberMutationAuthority.ReleaseForEffectsAsync(accounts.Services);
        if (botTurn) accounts.Services.GetRequiredService<Swoovr.Api.Bots.BotTurnSignal>().Nudge(open.Id);
        await PushAlbumRequestAsync(accounts.Services, db, message, [me, owner], now, cancellationToken);
        await accounts.Services.GetRequiredService<Notifications.Notifier>().NotifyAsync(owner, NotificationKind.Message, me, null, open.Id, now, cancellationToken, AlbumRequestPreview);
        var cards = await AlbumRequestCardsAsync(db, [message], me, true, cancellationToken);
        return Results.Created($"/api/messages/{message.Id}", View(message, me, now, albumRequest: cards.GetValueOrDefault(message.Id)));
    }

    /// <summary>D479 (202.2 A): the owner's Not now. Only their own card changes; nothing is sent to the asker.</summary>
    private static async Task<IResult> AlbumRequestNotNowAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var request = await db.AlbumRequests.SingleOrDefaultAsync(r => r.Id == id && r.OwnerAccountId == me, cancellationToken);
        if (request is null || await OpenAsync(db, request.ConversationId, me, cancellationToken) is null)
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "This request isn't available any more.");
        if (request.AnsweredAt is null)
        {
            (request.AnsweredAt, request.Answer) = (now, AlbumRequestPolicy.NotNow);
            Audit.Record(db, now, me, "account", "album.request-answered", "album-request", request.Id.ToString(), AlbumRequestPolicy.NotNow);
            await db.SaveChangesAsync(cancellationToken);
        }
        var message = await db.Messages.AsNoTracking().SingleAsync(m => m.Id == request.MessageId, cancellationToken);
        await PushAlbumRequestAsync(accounts.Services, db, message, [me], now, cancellationToken);
        var cards = await AlbumRequestCardsAsync(db, [message], me, true, cancellationToken);
        return Results.Ok(View(message, me, now, albumRequest: cards.GetValueOrDefault(message.Id)));
    }

    private static async Task PushAlbumRequestAsync(IServiceProvider services, SwoovrDbContext db, Message message, Guid[] viewers, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var viewer in viewers)
        {
            var cards = await AlbumRequestCardsAsync(db, [message], viewer, true, cancellationToken);
            await BetaMessageAudience.SendAsync(services, viewer, View(message, viewer, now, albumRequest: cards.GetValueOrDefault(message.Id)), cancellationToken);
        }
    }

    private static IResult NotConnectedForAlbums() => Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "You can ask people you're connected with.");
}
