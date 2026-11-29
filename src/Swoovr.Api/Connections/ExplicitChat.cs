using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Connections;

/// <summary>
/// D423 and D428 (#546): whether an explicit chat photo from <c>sender</c> may reach <c>recipient</c> now. Both ID
/// Verified, and the recipient's Receive explicit media on (effective) for at least one mode the pair is connected in.
/// The same answer for delivery and for every view, so an opt-out, a lapse or a disconnection stops it loading (182.4).
/// D466 (#431 §4–5): a photo sent from an album also needs that album assigned to the mode the switch is on for, at send
/// and at every view, so taking the album out of the mode (or deleting it) stops its explicit photos loading too.
/// </summary>
public static class ExplicitChat
{
    /// <param name="album">D466 (#431 §4, 182.5): for a photo sent from an album, that album. It must be the sender's and be
    /// assigned to the same connected mode the recipient's switch is on for.</param>
    public static async Task<bool> AllowedAsync(SwoovrDbContext db, Guid sender, Guid recipient, CancellationToken cancellationToken, Guid? album = null)
    {
        var verified = await db.MemberProfiles.AsNoTracking().Where(p => p.AccountId == sender || p.AccountId == recipient)
            .Select(p => new { p.AccountId, Verified = p.IdStatus == VerificationStatus.Verified && p.DobCheck == DobCheck.None && p.NameCheck == NameCheck.None }).ToListAsync(cancellationToken);
        bool Verified(Guid id) => verified.Any(v => v.AccountId == id && v.Verified);
        if (!Verified(sender) || !Verified(recipient)) return false;
        var (low, high) = ConnectionRequest.Pair(sender, recipient);
        var receives = await db.ExplicitMediaPreferences.AnyAsync(p => p.AccountId == recipient && p.Receive
            && db.ConnectionRequests.Any(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null && r.ModeId == p.ModeId)
            && (album == null || db.PhotoAlbums.Any(a => a.Id == album && a.AccountId == sender) && db.PhotoAlbumModes.Any(m => m.AlbumId == album && m.ModeId == p.ModeId)), cancellationToken);
        return ExplicitChatPolicy.Allowed(true, true, receives);
    }

    /// <summary>D466 (#431 §4): the sender's album is shared in at least one mode the pair is connected in now.</summary>
    public static async Task<bool> AlbumSharedAsync(SwoovrDbContext db, Guid sender, Guid recipient, Guid album, CancellationToken cancellationToken)
    {
        var (low, high) = ConnectionRequest.Pair(sender, recipient);
        return await db.PhotoAlbumModes.AnyAsync(m => m.AlbumId == album && db.PhotoAlbums.Any(a => a.Id == album && a.AccountId == sender)
            && db.ConnectionRequests.Any(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null && r.ModeId == m.ModeId), cancellationToken);
    }

    /// <summary>
    /// PR 606/607 review: decided in the same save that publishes the photo (MediaPipeline.PassCoreAsync), so an explicit
    /// photo the recipient can't receive never becomes visible to them, even for a moment, and a chat that closed or a
    /// block that came first counts as "can't receive".
    /// </summary>
    public static async Task MarkUndeliverableAsync(SwoovrDbContext db, MediaItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (item.ContentRating != ContentRating.Explicit || item.Purpose != AttachmentPolicy.Purpose) return;
        var message = await db.Messages.SingleOrDefaultAsync(m => m.MediaId == item.Id, cancellationToken);
        if (message is null || message.ExplicitRefusedAt is not null || message.DeletedAt is not null) return;
        var conversation = await MessagingEndpoints.OpenAsync(db, message.ConversationId, message.SenderAccountId, cancellationToken);
        var recipient = conversation is null ? Guid.Empty : conversation.PairLow == message.SenderAccountId ? conversation.PairHigh : conversation.PairLow;
        if (conversation is not null && await AllowedAsync(db, message.SenderAccountId, recipient, cancellationToken, item.SourceAlbumId)) return;
        message.ExplicitRefusedAt = now;
        Audit.Record(db, now, null, "system", "message.explicit-refused", "message", message.Id.ToString());
    }

    /// <summary>
    /// PR 667 review: the final gate for an album photo sent in chat, applied to its message before the copy and the message
    /// are saved (as <see cref="MarkUndeliverableAsync"/> does in the save that publishes an uploaded photo). A recipient who
    /// turned the switch off, lost ID Verified or had the album leave the mode while the copy was being made never sees the
    /// message, an unread count or a notification, even for a moment. A standard photo isn't gated here.
    /// </summary>
    public static async Task RefuseUnlessAllowedAsync(SwoovrDbContext db, Message message, Guid recipient, MediaItem item, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (item.ContentRating != ContentRating.Explicit || message.ExplicitRefusedAt is not null) return;
        if (await AllowedAsync(db, message.SenderAccountId, recipient, cancellationToken, item.SourceAlbumId)) return;
        message.ExplicitRefusedAt = now;
        Audit.Record(db, now, null, "system", "message.explicit-refused", "message", message.Id.ToString());
    }

    /// <summary>
    /// PR 606/607 review: the recipient's link to an explicit photo (variant "explicit") is checked again every time the
    /// image is served, not only when the link was made: refused or deleted message, closed chat, block, opt-out or ID lapse
    /// and it no longer loads.
    /// </summary>
    public static async Task<bool> ServableAsync(SwoovrDbContext db, MediaItem item, CancellationToken cancellationToken)
    {
        if (item is not { Purpose: AttachmentPolicy.Purpose, ContentRating: ContentRating.Explicit, Status: MediaStatus.Passed, RemovedAt: null }) return false;
        var message = await db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.MediaId == item.Id, cancellationToken);
        if (message is null || message.ExplicitRefusedAt is not null || message.DeletedAt is not null || message.ModerationRemovedAt is not null) return false;
        var conversation = await MessagingEndpoints.OpenAsync(db, message.ConversationId, message.SenderAccountId, cancellationToken);
        if (conversation is null) return false;
        var recipient = conversation.PairLow == message.SenderAccountId ? conversation.PairHigh : conversation.PairLow;
        return await AllowedAsync(db, message.SenderAccountId, recipient, cancellationToken, item.SourceAlbumId);
    }
}
