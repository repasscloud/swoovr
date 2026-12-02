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
    /// </summary>
    private async Task<bool> PlaceCoverPassedAsync(MediaItem item, Guid? reviewer, string quarantined, string published, DateTimeOffset now, bool inspectionCompleted,
        CancellationToken cancellationToken)
    {
        var placeId = await db.SwoovrPlacePhotos.AsNoTracking().Where(p => p.MediaId == item.Id).Select(p => (Guid?)p.PlaceId).SingleOrDefaultAsync(cancellationToken);
        await using var lease = placeId is { } place ? await PlacePhotoLease.AcquireAsync(db, place, cancellationToken) : null;
        var photo = await db.SwoovrPlacePhotos.SingleOrDefaultAsync(p => p.MediaId == item.Id, cancellationToken);
        if (photo is not { State: PlacePhotoState.Pending } || await db.MediaItems.AnyAsync(i => i.Id == item.Id && i.RemovedAt != null, cancellationToken))
        {
            // Withdrawn while it was checked: nothing is published.
            await db.Entry(item).ReloadAsync(cancellationToken);
            item.RemovedAt ??= now;
            await RemoveCoreAsync(item, now, cancellationToken);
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
                if (gone.Status is MediaStatus.Pending or MediaStatus.Passed or MediaStatus.Uncertain) gone.Status = MediaStatus.Removed;
                gone.RemovedAt = now;
                Audit.Record(db, now, reviewer ?? photo.AddedBy, "account", "media.removed", "media", gone.Id.ToString(), "place-cover-replaced");
            }
            (photo.State, photo.IsCover, photo.ActivatedAt) = (PlacePhotoState.Active, true, now);
            Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", "media.passed", "media", item.Id.ToString(), reviewer is null ? "place-cover" : "place-cover-review");
            Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", "swoovr-place.cover-approved", "swoovr-place", photo.PlaceId.ToString(), photo.Id.ToString());
            await SaveModerationAsync(item, inspectionCompleted, false, false, now, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        if (quarantined != published) await DeleteSupersededCopyAsync(quarantined, cancellationToken);
        foreach (var gone in retired) await DeleteObjectIfAllowedAsync(gone, now, cancellationToken);
        return true;
    }
}
