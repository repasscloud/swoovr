using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Connections;

/// <summary>
/// D470 (#653; F4 CONFIRMED by the owner 29 November 2026: "covers the photos in the album at that moment, the sender can stop
/// it, the gate is re-checked on every view"). A whole album shared in one chat is an "album" message (every send rule of a
/// message) and a share record with a snapshot of the album's photos. The recipient sees it only while: the share isn't
/// stopped, its card isn't deleted or removed, the chat is open with no block, the pair is still connected in the share's
/// mode and the album is still the owner's and assigned to it. Adult photos also need both ID Verified and the recipient's
/// Receive explicit media on for that mode (D466). Each photo must still be approved, live and in the album. All of it is
/// checked when the album is opened and again every time a photo is served (link variant "share", naming the share item).
/// </summary>
public static partial class MessagingEndpoints
{
    /// <summary>Notification and list wording for a shared album: never its name or photos.</summary>
    public const string AlbumPreview = "Album";

    public static void MapAlbumShares(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/conversations/{id:guid}/albums/{album:guid}/share", ShareAlbumAsync);
        api.MapGet("/album-shares/{id:guid}", ViewAlbumShareAsync);
        api.MapPost("/album-shares/{id:guid}/stop", StopAlbumShareAsync);
    }

    /// <summary>D470: what the recipient may see of a share now: its standard photos, and its adult ones.</summary>
    public static async Task<(bool Standard, bool Explicit)> ShareAccessAsync(SwoovrDbContext db, AlbumShare share, CancellationToken cancellationToken)
    {
        if (share.StoppedAt is not null) return (false, false);
        if (!await db.Messages.AnyAsync(m => m.Id == share.MessageId && m.DeletedAt == null && m.ModerationRemovedAt == null, cancellationToken)) return (false, false);
        var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.Id == share.ConversationId && c.ClosedAt == null
            && !db.Blocks.Any(b => (b.BlockerAccountId == c.PairLow && b.BlockedAccountId == c.PairHigh) || (b.BlockerAccountId == c.PairHigh && b.BlockedAccountId == c.PairLow)), cancellationToken);
        var (low, high) = ConnectionRequest.Pair(share.OwnerAccountId, share.RecipientAccountId);
        if (conversation is null || conversation.PairLow != low || conversation.PairHigh != high) return (false, false);
        var standard = await db.PhotoAlbums.AnyAsync(a => a.Id == share.AlbumId && a.AccountId == share.OwnerAccountId, cancellationToken)
            && await db.PhotoAlbumModes.AnyAsync(m => m.AlbumId == share.AlbumId && m.ModeId == share.ModeId, cancellationToken)
            && await db.ConnectionRequests.AnyAsync(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null
                && r.ModeId == share.ModeId, cancellationToken);
        if (!standard) return (false, false);
        var verified = await db.MemberProfiles.CountAsync(p => (p.AccountId == share.OwnerAccountId || p.AccountId == share.RecipientAccountId)
            && p.IdStatus == VerificationStatus.Verified && p.DobCheck == DobCheck.None && p.NameCheck == NameCheck.None, cancellationToken) == 2;
        var receives = verified && await db.ExplicitMediaPreferences.AnyAsync(p => p.AccountId == share.RecipientAccountId && p.ModeId == share.ModeId && p.Receive, cancellationToken);
        return (true, ExplicitChatPolicy.Allowed(verified, verified, receives));
    }

    /// <summary>D470: the share's snapshot photos the viewer may see now, in order (the owner sees every one still in the album).</summary>
    public static async Task<List<(AlbumShareItem Item, MediaItem Media)>> SharedPhotosAsync(SwoovrDbContext db, AlbumShare share, (bool Standard, bool Explicit) access,
        CancellationToken cancellationToken)
    {
        var rows = await (from i in db.AlbumShareItems.AsNoTracking()
                          where i.ShareId == share.Id
                          join m in db.MediaItems.AsNoTracking() on i.MediaId equals m.Id
                          orderby i.Position
                          select new { i, m }).ToListAsync(cancellationToken);
        var inAlbum = (await db.PhotoAlbumItems.AsNoTracking().Where(e => e.AlbumId == share.AlbumId).Select(e => e.MediaId).ToListAsync(cancellationToken)).ToHashSet();
        return rows.Where(r => r.m.AccountId == share.OwnerAccountId && AlbumSharePolicy.Visible(r.m, inAlbum.Contains(r.m.Id), access.Standard, access.Explicit))
            .Select(r => (r.i, r.m)).ToList();
    }

    /// <summary>D470: the photo a recipient's "share" link names, if they may see it now; null otherwise (served as not found).</summary>
    public static async Task<MediaItem?> SharedPhotoAsync(SwoovrDbContext db, Guid shareItem, CancellationToken cancellationToken)
    {
        var item = await db.AlbumShareItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == shareItem, cancellationToken);
        var share = item is null ? null : await db.AlbumShares.AsNoTracking().SingleOrDefaultAsync(s => s.Id == item.ShareId, cancellationToken);
        if (share is null) return null;
        var visible = await SharedPhotosAsync(db, share, await ShareAccessAsync(db, share, cancellationToken), cancellationToken);
        return visible.FirstOrDefault(v => v.Item.Id == shareItem).Media;
    }

    /// <summary>D470: the chat cards of a page of messages, for one viewer.</summary>
    public static async Task<Dictionary<Guid, SharedAlbumCard>> AlbumCardsAsync(SwoovrDbContext db, IEnumerable<Message> messages, Guid viewer, CancellationToken cancellationToken)
    {
        var ids = messages.Where(m => m.Kind == MessageKind.Album).Select(m => m.Id).ToList();
        if (ids.Count == 0) return [];
        var shares = await db.AlbumShares.AsNoTracking().Where(s => ids.Contains(s.MessageId)).ToListAsync(cancellationToken);
        var cards = new Dictionary<Guid, SharedAlbumCard>();
        foreach (var id in ids)
        {
            // The album was deleted (its shares go with it): the card stays, closed.
            if (shares.FirstOrDefault(s => s.MessageId == id) is not { } share) { cards[id] = new SharedAlbumCard(Guid.Empty, AlbumPreview, 0, false, true); continue; }
            var mine = share.OwnerAccountId == viewer;
            var access = mine ? (share.StoppedAt is null, true) : await ShareAccessAsync(db, share, cancellationToken);
            var photos = access.Item1 ? (await SharedPhotosAsync(db, share, access, cancellationToken)).Count : 0;
            cards[id] = new SharedAlbumCard(share.Id, share.AlbumName, photos, access.Item1 && (mine || photos > 0), share.StoppedAt is not null);
        }
        return cards;
    }

    private static async Task<IResult> ShareAlbumAsync(Guid id, Guid album, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        if (current!.Enforcement.NoMessages) return RestrictedProblem(current.Enforcement, "messages", "You can't send messages right now.");
        if (current.Enforcement.NoPhotoUploads) return RestrictedProblem(current.Enforcement, "photos", "You can't send photos right now.");
        var (db, me, now) = (accounts.Db!, current.Account!.Id, clock.GetUtcNow());
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return NotAvailable();
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        await using var transaction = await LockAsync(db, id, me, cancellationToken);
        now = clock.GetUtcNow();
        var conversation = await OpenAsync(db, id, me, cancellationToken);
        if (conversation is null) return NotAvailable();
        var other = conversation.PairLow == me ? conversation.PairHigh : conversation.PairLow;
        var owned = await db.PhotoAlbums.AsNoTracking().SingleOrDefaultAsync(a => a.Id == album && a.AccountId == me, cancellationToken);
        if (owned is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownAlbum, "That album isn't available.");
        switch (MessagingPolicy.CanSend(await SendFactsAsync(db, current.Profile!.Bot, me, other, id, now, cancellationToken), "album"))
        {
            case SendRefusal.None: break;
            case SendRefusal.BotMayOnlyReply: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.BotCannotInitiate, "Official bots reply only in conversations members start.");
            case SendRefusal.ArrivalRequired: return Problem(StatusCodes.Status403Forbidden, ProblemCodes.ArrivalRequired, "You can reply, or write first once you've confirmed you've arrived.");
            case SendRefusal.AwaitingReply: return AwaitingReply();
            case SendRefusal.RateLimited: return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "That's a lot of messages. Slow down a little.");
            default: return NotAvailable();
        }
        if (!(await Notifications.Notifier.SettingsAsync(db, other, cancellationToken)).ChatPhotos)
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.PhotosOff, "This person isn't accepting photos in chat.");
        if (await db.AlbumShares.AnyAsync(s => s.AlbumId == album && s.ConversationId == id && s.StoppedAt == null, cancellationToken))
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumAlreadyShared, "This album is already shared in this chat.");
        // The mode it is shared for: one the pair is connected in and the album is assigned to; the chat's own mode first, and
        // for an album with adult photos, one the recipient accepts them in when there is one.
        var (low, high) = ConnectionRequest.Pair(me, other);
        var candidates = await db.PhotoAlbumModes.AsNoTracking().Where(m => m.AlbumId == album
                && db.ConnectionRequests.Any(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null && r.ModeId == m.ModeId))
            .Select(m => m.ModeId).ToListAsync(cancellationToken);
        if (candidates.Count == 0) return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumNotShared, "This album isn't shared in a mode you're connected in.");
        candidates = candidates.OrderBy(m => m == conversation.OriginModeId ? 0 : 1).ThenBy(m => m, StringComparer.Ordinal).ToList();
        var snapshot = await (from e in db.PhotoAlbumItems.AsNoTracking()
                              where e.AlbumId == album
                              join m in db.MediaItems.AsNoTracking() on e.MediaId equals m.Id
                              where m.AccountId == me && m.Purpose == null && m.Status == MediaStatus.Passed && m.RemovedAt == null && m.ObjectKey != null
                              orderby e.Position
                              select m).ToListAsync(cancellationToken);
        if (snapshot.Count == 0) return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumEmpty, "There are no approved photos in this album to share.");
        var hasExplicit = snapshot.Any(m => AttachmentPolicy.InheritedRating(m) == ContentRating.Explicit);
        var mode = candidates[0];
        var explicitOk = false;
        if (hasExplicit)
            foreach (var candidate in candidates)
                if (await ExplicitChat.AllowedAsync(db, me, other, cancellationToken, album) && await db.ExplicitMediaPreferences.AnyAsync(p => p.AccountId == other && p.ModeId == candidate && p.Receive, cancellationToken))
                { (mode, explicitOk) = (candidate, true); break; }
        // An album of adult photos only, to someone who can't receive them: refused like a single adult photo (D466), nothing created.
        if (!explicitOk && snapshot.All(m => AttachmentPolicy.InheritedRating(m) == ContentRating.Explicit))
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.ExplicitNotAccepted, "Recipient does not allow adult content.");
        var message = new Message { Id = Guid.NewGuid(), ConversationId = id, SenderAccountId = me, Kind = MessageKind.Album, Body = "", SentAt = now };
        var share = new AlbumShare { Id = Guid.NewGuid(), AlbumId = album, OwnerAccountId = me, RecipientAccountId = other, ConversationId = id, MessageId = message.Id,
            ModeId = mode, AlbumName = owned.Name, CreatedAt = now };
        // D506 (#764): a message to an official bot leaves a turn for the responder, in the same save.
        var botTurn = await Swoovr.Api.Bots.BotTurns.EnqueueAsync(db, message, me, other, now, cancellationToken);
        db.Messages.Add(message);
        db.AlbumShares.Add(share);
        db.AlbumShareItems.AddRange(snapshot.Select((m, i) => new AlbumShareItem { Id = Guid.NewGuid(), ShareId = share.Id, MediaId = m.Id, Position = i }));
        conversation.LastMessageAt = now;
        Audit.Record(db, now, me, "account", "album.shared", "album-share", share.Id.ToString(), $"photos:{snapshot.Count}");
        // D479: sharing answers their open "Ask to see albums" requests in this chat.
        var answered = await AnswerAlbumRequestsBySharingAsync(db, me, other, id, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await barrier.DisposeAsync();
        await lifecycle.DisposeAsync();
        await MemberMutationAuthority.ReleaseForEffectsAsync(accounts.Services);
        if (botTurn) accounts.Services.GetRequiredService<Swoovr.Api.Bots.BotTurnSignal>().Nudge(id);
        await PushAlbumMessageAsync(accounts.Services, db, message, [me, other], now, cancellationToken);
        await accounts.Services.GetRequiredService<Notifications.Notifier>().NotifyAsync(other, NotificationKind.Message, me, null, id, now, cancellationToken, AlbumPreview);
        // D479: only the owner's request cards change (the buttons go); the asker's never do.
        foreach (var request in await db.Messages.AsNoTracking().Where(m => answered.Contains(m.Id)).ToListAsync(cancellationToken))
            await PushAlbumRequestAsync(accounts.Services, db, request, [me], now, cancellationToken);
        var cards = await AlbumCardsAsync(db, [message], me, cancellationToken);
        return Results.Created($"/api/album-shares/{share.Id}", View(message, me, now, album: cards.GetValueOrDefault(message.Id)));
    }

    private static async Task PushAlbumMessageAsync(IServiceProvider services, SwoovrDbContext db, Message message, Guid[] viewers, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var viewer in viewers)
        {
            var cards = await AlbumCardsAsync(db, [message], viewer, cancellationToken);
            await BetaMessageAudience.SendAsync(services, viewer, View(message, viewer, now, album: cards.GetValueOrDefault(message.Id)), cancellationToken);
        }
    }

    private static async Task<IResult> ViewAlbumShareAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var share = await db.AlbumShares.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && (s.OwnerAccountId == me || s.RecipientAccountId == me), cancellationToken);
        if (share is null) return AlbumShareGone();
        var mine = share.OwnerAccountId == me;
        var access = mine ? (share.StoppedAt is null, true) : await ShareAccessAsync(db, share, cancellationToken);
        if (!access.Item1) return AlbumShareGone();
        var photos = await SharedPhotosAsync(db, share, access, cancellationToken);
        if (!mine && photos.Count == 0) return AlbumShareGone();
        var links = accounts.Services.GetRequiredService<Media.MediaLinks>();
        // The recipient's links name the share item, so each is checked against this share again when it's served.
        var views = photos.Select(p => (mine ? links.For(p.Media.Id, "member", now) : links.For(p.Item.Id, "share", now)) is { } link
            ? new SharedAlbumPhoto(mine ? p.Media.Id : p.Item.Id, link, AttachmentPolicy.InheritedRating(p.Media) == ContentRating.Explicit) : null)
            .OfType<SharedAlbumPhoto>().ToList();
        return Results.Ok(new SharedAlbumView(share.Id, share.AlbumName, mine, views));
    }

    private static async Task<IResult> StopAlbumShareAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
        if (denied is not null) return denied;
        var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
        var share = await db.AlbumShares.SingleOrDefaultAsync(s => s.Id == id && s.OwnerAccountId == me, cancellationToken);
        if (share is null) return AlbumShareGone();
        if (share.StoppedAt is null)
        {
            share.StoppedAt = now;
            Audit.Record(db, now, me, "account", "album.share-stopped", "album-share", share.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            if (await db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == share.MessageId, cancellationToken) is { } message)
                await PushAlbumMessageAsync(accounts.Services, db, message, [share.OwnerAccountId, share.RecipientAccountId], now, cancellationToken);
        }
        return Results.NoContent();
    }

    private static IResult AlbumShareGone() => Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "This album isn't shared with you any more.");
}
