using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Moderation;

/// <summary>
/// Issue 840 (D537, DEFAULT): on a dedicated impersonation reason, the reporter may point to photos on the reported member's
/// profile ("these are mine", "this is someone else"). Ids only: nothing is uploaded, no ID document is asked for, and the
/// reported member never learns who reported them or which photos were named. A named photo must be one the reporter could
/// see there: passed, not removed, not album-only and placed on the subject's own profile (the same rule as reporting a
/// photo, issue 467). Anything else reads as one neutral refusal, so the check never confirms what another member owns.
/// The photos are kept like a reported photo: a sealed `claimed-photos` snapshot (ids and SHA-256) with their media ids on
/// the case reference, so staff can open them with a purpose and retention keeps them exactly as long as the case content.
/// </summary>
public static class ImpersonationReports
{
    public const string EvidenceKind = "claimed-photos";

    /// <summary>The named photos when every one is the subject's and could be seen on their profile; null otherwise.</summary>
    public static async Task<List<MediaItem>?> ClaimedPhotosAsync(SwoovrDbContext db, Guid subjectAccount, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken)
    {
        if (ids is not { Count: > 0 }) return [];
        var wanted = ids.Distinct().ToList();
        var photos = await db.MediaItems.AsNoTracking()
            .Where(i => wanted.Contains(i.Id) && i.AccountId == subjectAccount && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly
                && db.MediaPlacements.Any(p => p.MediaId == i.Id && p.AccountId == subjectAccount))
            .ToListAsync(cancellationToken);
        return photos.Count == wanted.Count ? [.. wanted.Select(id => photos.Single(p => p.Id == id))] : null;
    }

    /// <summary>The sealed snapshot: the photos in the reporter's order, by id and SHA-256 (the bytes stay in the store).</summary>
    public static object Snapshot(string category, IEnumerable<MediaItem> photos) => new
    {
        Category = category,
        Photos = photos.Select(p => new { Photo = p.Id, PhotoSha256 = Convert.ToHexStringLower(p.Sha256) }).ToList(),
    };
}
