using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Places;
using Swoovr.Domain;

namespace Swoovr.Api.Media;

public sealed partial class MediaPipeline
{
    /// <summary>
    /// D532 (issue 828): a place photo passed (screening, or a reviewer's approval). Under the place's cover lease it becomes the
    /// place's one Active cover and the previous cover is retired (its image removed) in the same transaction, so members never
    /// see two covers or none in between. A photo that staff removed or a newer upload withdrew meanwhile is removed instead,
    /// with the copy just published. The caller has already written the published copy and staged the item as Passed.
    /// PR 884/874/877/885 review: the place's current cover (Active, still the cover) can pass again too: after a reviewer took it
    /// down (its media Rejected, so members stopped seeing it) and an independent Admin reconsidered it or an appeal was approved,
    /// or after it went back for review. It is restored as the cover and nothing is deleted. A reconsideration of a photo that
    /// is no longer current (replaced, withdrawn or removed) is refused and changes nothing: the photo stays rejected with its
    /// retained object until its appeal window ends.
    /// PR 871 review: no object is deleted while a caller's transaction (a reconsideration, an appeal) is still open, since it
    /// could roll back to a cover whose image is gone. Then the retired cover is only marked removed in that transaction (its
    /// status left as it was, so the media worker's deferred sweep finishes the removal and deletes the object once committed).
    /// A caller that owns that transaction gets the retired covers in <paramref name="deferred"/> to remove right after it commits.
    /// </summary>
    private async Task<bool> PlaceCoverPassedAsync(MediaItem item, Guid? reviewer, string quarantined, string published, DateTimeOffset now, bool inspectionCompleted,
        CancellationToken cancellationToken, bool reconsidering = false, List<MediaItem>? deferred = null)
    {
        var deferDeletion = db.Database.CurrentTransaction is not null;
        var placeId = await db.SwoovrPlacePhotos.AsNoTracking().Where(p => p.MediaId == item.Id).Select(p => (Guid?)p.PlaceId).SingleOrDefaultAsync(cancellationToken);
        await using var lease = placeId is { } place ? await PlacePhotoLease.AcquireAsync(db, place, cancellationToken) : null;
        if (deferDeletion && placeId is { } held) await PlacePhotoLease.HoldUntilCommitAsync(db, held, cancellationToken);
        var photo = await db.SwoovrPlacePhotos.SingleOrDefaultAsync(p => p.MediaId == item.Id, cancellationToken);
        if (!IsCurrentPlacePhoto(photo) || await db.MediaItems.AnyAsync(i => i.Id == item.Id && i.RemovedAt != null, cancellationToken))
        {
            if (reconsidering)
            {
                // Refused: the reconsideration's staged changes are dropped, the photo stays rejected and its object is kept.
                foreach (var staged in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList()) staged.State = EntityState.Detached;
                await db.Entry(item).ReloadAsync(cancellationToken);
                return false;
            }
            // Withdrawn while it was checked: nothing is published.
            await db.Entry(item).ReloadAsync(cancellationToken);
            item.RemovedAt ??= now;
            // Inside a caller's transaction only the intent is saved; the deferred sweep removes it once that commits.
            if (deferDeletion) await db.SaveChangesAsync(cancellationToken); else await RemoveCoreAsync(item, now, cancellationToken, ProfileChangeOrigin.System);
            // The copy just published is referenced by no committed row whatever happens, so it can go now.
            if (published != item.ObjectKey) await DeleteSupersededCopyAsync(published, cancellationToken);
            return false;
        }
        List<MediaItem> retired;
        await using (var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken))
        {
            await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            var previous = await db.SwoovrPlacePhotos.Where(p => p.PlaceId == photo.PlaceId && p.IsCover && p.Id != photo.Id).Select(p => new { p.Id, p.MediaId }).ToListAsync(cancellationToken);
            // Cleared first, in its own statement, so the one-cover index never sees two.
            if (previous.Count > 0)
                await db.SwoovrPlacePhotos.Where(p => p.PlaceId == photo.PlaceId && p.IsCover && p.Id != photo.Id).ExecuteUpdateAsync(u => u
                    .SetProperty(p => p.IsCover, false).SetProperty(p => p.State, PlacePhotoState.Replaced).SetProperty(p => p.RemovedAt, now), cancellationToken);
            var oldMedia = previous.Select(p => p.MediaId).ToList();
            retired = await db.MediaItems.Where(i => oldMedia.Contains(i.Id) && i.RemovedAt == null).ToListAsync(cancellationToken);
            foreach (var gone in retired)
            {
                if (!deferDeletion && gone.Status is MediaStatus.Pending or MediaStatus.Passed or MediaStatus.Uncertain) gone.Status = MediaStatus.Removed;
                gone.RemovedAt = now;
                Audit.Record(db, now, reviewer ?? photo.AddedBy, "account", "media.removed", "media", gone.Id.ToString(), "place-cover-replaced");
            }
            var restored = photo.State == PlacePhotoState.Active;
            (photo.State, photo.IsCover, photo.ActivatedAt) = (PlacePhotoState.Active, true, restored ? photo.ActivatedAt ?? now : now);
            Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", "media.passed", "media", item.Id.ToString(), reviewer is null ? "place-cover" : "place-cover-review");
            Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", restored ? "swoovr-place.cover-restored" : "swoovr-place.cover-approved", "swoovr-place",
                photo.PlaceId.ToString(), photo.Id.ToString());
            await SaveModerationAsync(item, inspectionCompleted, false, false, now, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        // Objects go only after this method's own transaction committed. Under a caller's transaction the retired covers wait for
        // the deferred sweep, and the quarantined copy is kept (a reconsideration publishes in place, so there is none).
        if (deferDeletion) { deferred?.AddRange(retired); return true; }
        if (quarantined != published) await DeleteSupersededCopyAsync(quarantined, cancellationToken);
        foreach (var gone in retired) await DeleteObjectIfAllowedAsync(gone, now, cancellationToken);
        return true;
    }

    /// <summary>A place photo that may still pass: one waiting (Pending), or the place's current cover (Active and still the cover).</summary>
    private static bool IsCurrentPlacePhoto([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] SwoovrPlacePhoto? photo) => photo is { State: PlacePhotoState.Pending } or { State: PlacePhotoState.Active, IsCover: true };

    /// <summary>Whether a place photo's media may be reconsidered: its photo is still waiting or still the place's cover.</summary>
    private async Task<bool> PlaceCoverReconsiderableAsync(Guid mediaId, CancellationToken cancellationToken) =>
        IsCurrentPlacePhoto(await db.SwoovrPlacePhotos.AsNoTracking().SingleOrDefaultAsync(p => p.MediaId == mediaId, cancellationToken));
}
