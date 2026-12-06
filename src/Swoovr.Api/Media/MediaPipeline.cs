using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Media;

/// <summary>
/// Media settings (D203). The store is R2 when its keys are configured (D201), else a private local folder in Development
/// only, else none (uploads answer 503). `Media:Screening:Simulate` and `Media:Screening:RequireKnownContentCheck=false`
/// are refused outside Development, so neither can reach a hosted environment.
/// </summary>
public sealed record MediaSettings(bool RequireKnownContentCheck, string? Simulated, bool StoreConfigured);

/// <summary>Signed links for photos: `Media:LinkKey` (base64, 32 bytes) or a key derived from the founder secret with its own label.</summary>
public sealed class MediaLinks(IConfiguration configuration, Founders founders)
{
    public byte[]? Key { get; } = configuration["Media:LinkKey"] is { Length: > 0 } configured && Convert.FromBase64String(configured) is { Length: 32 } key ? key
        : founders.DeriveLegacyKey("swoovr:media-links:v1");

    public string? For(Guid media, string variant, DateTimeOffset now) =>
        Key is null ? null : "api/media/" + MediaPolicy.Link(Key, media, variant, now + MediaPolicy.LinkLifetime);
}

/// <summary>New uploads waiting for their first screening, so the worker starts at once instead of at its next sweep.</summary>
public sealed class MediaQueue
{
    private readonly Channel<Guid> channel = Channel.CreateUnbounded<Guid>();
    public void Enqueue(Guid id) => channel.Writer.TryWrite(id);
    public ChannelReader<Guid> Reader => channel.Reader;
}

/// <summary>
/// The quarantine pipeline (policy §5, §6, §10; procedure §4; D201, D203). Every upload is validated, stripped and
/// re-encoded, stored privately under quarantine/, screened, and only shown once it passes. Uncertain photos wait for an
/// admin; known abuse material is sealed into the evidence store, opens a Serious Safety Incident with a provisional legal
/// hold and is escalated with ids only, and no member of staff can ever view or download it. Audit entries carry ids only.
/// </summary>
public sealed partial class MediaPipeline(IServiceProvider services, IPhotoProcessor processor, IMediaScreening screening, MediaSettings settings,
    MediaQueue queue, ILogger<MediaPipeline> log)
{
    private SwoovrDbContext db => services.GetRequiredService<SwoovrDbContext>();
    private IMediaStore? Store => services.GetService<IMediaStore>();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool Available => Store is not null;

    /// <param name="conversation">For a chat photo (#41): the conversation it's sent in; the item's purpose is then "attachment".</param>
    public async Task<(MediaItem? Item, MediaUploadError Error)> UploadAsync(Guid account, byte[] upload, Guid? replaces, DateTimeOffset now, CancellationToken cancellationToken,
        Guid? conversation = null, bool deferScreening = false, Guid? album = null, string? purpose = null)
    {
        // Malware first, on the original bytes and before anything decodes them (the one shared ClamAV, D336).
        if (await MalwareCheckAsync(account, upload, now, cancellationToken) is var refused and not MediaUploadError.None) return (null, refused);
        var processed = processor.Process(upload);
        if (processed.Error != MediaUploadError.None) return (null, processed.Error);
        var item = new MediaItem
        {
            Id = Guid.NewGuid(), AccountId = account, Status = MediaStatus.Pending, CreatedAt = now, Sha256 = MediaPolicy.Hash(processed.Data),
            UploadSha256 = MediaPolicy.Hash(upload), ContentType = "image/jpeg", Width = processed.Width, Height = processed.Height, Bytes = processed.Data.Length,
            ReplacesId = replaces, Purpose = purpose ?? (conversation is null ? null : AttachmentPolicy.Purpose), ConversationId = conversation,
            // The uploading host screens it straight away; the sweep only takes it if that didn't happen.
            NextScreenAt = now + TimeSpan.FromMinutes(2),
            // #231: uploaded straight into a private album (the caller checked ownership and room under the media lease).
            AlbumId = conversation is null && purpose is null ? album : null,
        };
        item.ObjectKey = MediaKeys.Quarantine(item.Id);
        await Store!.PutAsync(item.ObjectKey, processed.Data, item.ContentType, cancellationToken);
        db.MediaItems.Add(item);
        if (item.AlbumId is { } into)
        {
            var last = await db.PhotoAlbumItems.Where(e => e.AlbumId == into).MaxAsync(e => (int?)e.Position, cancellationToken) ?? -1;
            db.PhotoAlbumItems.Add(new PhotoAlbumItem { AlbumId = into, MediaId = item.Id, Position = last + 1 });
        }
        Audit.Record(db, now, account, "account", "media.uploaded", "media", item.Id.ToString(), replaces is not null ? "replacement" : conversation is not null ? "attachment" : item.AlbumId is not null ? "album" : null);
        await db.SaveChangesAsync(cancellationToken);
        if (!deferScreening) ScheduleScreening(item.Id);
        return (item, MediaUploadError.None);
    }

    /// <summary>The audio processor (D525), or null when none is registered.</summary>
    public IAudioProcessor? Audio => services.GetService<IAudioProcessor>();

    /// <summary>
    /// Q208 (D525, #449): a voice introduction. Malware is scanned first, on the original bytes, as for every upload; then the
    /// pinned ffmpeg re-encodes it (<see cref="IAudioProcessor"/>). There is no automatic screening for audio, so the clip goes
    /// straight to <see cref="MediaStatus.Uncertain"/> and waits in the photo review queue for staff to decide it (208.2 A).
    /// Nobody else can hear it until it is approved. <paramref name="replaces"/> is the member's approved clip, which stays
    /// until this one is approved and then leaves in the same save (the photo replacement path).
    /// </summary>
    public async Task<(MediaItem? Item, AudioUploadError Audio, MediaUploadError Scan)> UploadVoiceAsync(Guid account, byte[] upload, Guid? replaces, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (Audio is not { Available: true } audio) return (null, AudioUploadError.Unavailable, MediaUploadError.None);
        if (upload.Length > VoiceIntroPolicy.MaxUploadBytes) return (null, AudioUploadError.TooBig, MediaUploadError.None);
        if (await MalwareCheckAsync(account, upload, now, cancellationToken) is var refused and not MediaUploadError.None) return (null, AudioUploadError.None, refused);
        var processed = await audio.ProcessAsync(upload, cancellationToken);
        if (processed.Error != AudioUploadError.None) return (null, processed.Error, MediaUploadError.None);
        var item = new MediaItem
        {
            Id = Guid.NewGuid(), AccountId = account, Status = MediaStatus.Uncertain, CreatedAt = now, Sha256 = MediaPolicy.Hash(processed.Data),
            UploadSha256 = MediaPolicy.Hash(upload), ContentType = VoiceIntroPolicy.StoredContentType, Bytes = processed.Data.Length, ReplacesId = replaces,
            Purpose = VoiceIntroPolicy.Purpose, ScreenedAt = now, Screener = VoiceIntroPolicy.Screener, PolicyVersion = null, KnownContentChecked = false,
            Signals = JsonSerializer.Serialize(new { Reason = VoiceIntroPolicy.ReviewSignal, Seconds = Math.Round(processed.Seconds, 1) }, Json),
        };
        item.ObjectKey = MediaKeys.Quarantine(item.Id);
        await Store!.PutAsync(item.ObjectKey, processed.Data, item.ContentType, cancellationToken);
        db.MediaItems.Add(item);
        Audit.Record(db, now, account, "account", "media.uploaded", "media", item.Id.ToString(), replaces is not null ? "voice-replacement" : "voice");
        Audit.Record(db, now, null, "system", "media.uncertain", "media", item.Id.ToString(), VoiceIntroPolicy.ReviewSignal);
        await db.SaveChangesAsync(cancellationToken);
        return (item, AudioUploadError.None, MediaUploadError.None);
    }

    /// <summary>
    /// The malware scan of an upload. Fails closed: no scanner, no answer or a failed scan refuses the upload (nothing is
    /// stored, the member can try again shortly); a detection is audited with ids only and the bytes are discarded.
    /// </summary>
    private async Task<MediaUploadError> MalwareCheckAsync(Guid account, byte[] upload, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (upload.Length == 0) return MediaUploadError.None;
        if (services.GetService<IAttachmentMalwareScanner>() is not { } scanner)
        {
            log.LogError("Photo upload refused: no malware scanner is configured.");
            return MediaUploadError.ScanUnavailable;
        }
        using var content = new MemoryStream(upload, writable: false);
        var result = await scanner.ScanAsync(content, cancellationToken);
        switch (result.State)
        {
            case AttachmentScanState.Clean: return MediaUploadError.None;
            case AttachmentScanState.Infected:
                // Its own context: the caller may hold unsaved changes or a transaction that this refusal must not commit.
                await using (var audit = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope())
                {
                    var auditDb = audit.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                    Audit.Record(auditDb, now, account, "account", "media.malware-refused", "account", account.ToString(), result.Scanner);
                    await auditDb.SaveChangesAsync(cancellationToken);
                }
                log.LogWarning("Photo upload refused by the malware scan ({Scanner}).", result.Scanner);
                return MediaUploadError.Malware;
            case AttachmentScanState.Unsupported:
                log.LogWarning("Photo upload couldn't be malware-scanned: {Failure}.", result.Failure);
                return MediaUploadError.ScanUnsupported;
            default:
                log.LogWarning("Photo upload refused: the malware scanner is unavailable ({Failure}).", result.Failure);
                return MediaUploadError.ScanUnavailable;
        }
    }

    /// <summary>
    /// D466 (#543, #431 §4): a chat copy of one of the member's own approved album photos, added to the context (the caller saves
    /// it with its message). Not screened again (#431: an approved album photo appears at once): the stored bytes are read back
    /// and must hash to the approved photo's, so the copy is exactly what passed the malware, known-content and screening checks.
    /// It is published straight away (photos/), keeps the original's screening record and inherits its rating
    /// (<see cref="AttachmentPolicy.InheritedRating"/>): an explicit album photo is explicit in chat for good (database guard
    /// <c>media_inherited_rating_guard</c>). Null when the original can't be read or doesn't match.
    /// </summary>
    public async Task<MediaItem?> CopyForChatAsync(MediaItem source, Guid album, Guid conversation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Store is null || source.ObjectKey is null || source.ObjectKey.StartsWith("evidence/", StringComparison.Ordinal) || source.Status != MediaStatus.Passed) return null;
        // Fail closed where a known-content check is required and this photo never had one.
        if (settings.RequireKnownContentCheck && !source.KnownContentChecked) return null;
        byte[]? data;
        try { data = await Store.GetAsync(source.ObjectKey, cancellationToken); }
        catch (Exception exception) when (exception is IOException or HttpRequestException or TaskCanceledException) { data = null; }
        if (data is null || !MediaPolicy.Hash(data).SequenceEqual(source.Sha256)) return null;
        var item = new MediaItem
        {
            Id = Guid.NewGuid(), AccountId = source.AccountId, Status = MediaStatus.Passed, CreatedAt = now, Sha256 = source.Sha256, UploadSha256 = source.Sha256,
            ContentType = source.ContentType, Width = source.Width, Height = source.Height, Bytes = data.Length,
            Purpose = AttachmentPolicy.Purpose, ConversationId = conversation, ContentRating = AttachmentPolicy.InheritedRating(source),
            ScreenedAt = source.ScreenedAt ?? now, Screener = source.Screener, PolicyVersion = source.PolicyVersion, KnownContentChecked = source.KnownContentChecked,
            SourceMediaId = source.Id, SourceAlbumId = album,
        };
        item.ObjectKey = MediaKeys.Photo(item.Id);
        await Store.PutAsync(item.ObjectKey, data, item.ContentType, cancellationToken);
        db.MediaItems.Add(item);
        Audit.Record(db, now, source.AccountId, "account", "media.uploaded", "media", item.Id.ToString(), "album-share");
        Audit.Record(db, now, null, "system", "media.passed", "media", item.Id.ToString(), item.ContentRating == ContentRating.Explicit ? "album-copy-explicit" : "album-copy");
        return item;
    }

    /// <summary>Queue only after an enclosing upload transaction commits, so the worker can see its row.</summary>
    public void ScheduleScreening(Guid id) => queue.Enqueue(id);

    /// <summary>One screening attempt for a pending item. Anything unusable leaves it pending for a later attempt.</summary>
    public async Task ScreenAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var origin = await db.MediaItems.AsNoTracking().Where(i => i.Id == id).Select(i => (Guid?)i.AccountId).SingleOrDefaultAsync(cancellationToken);
        if (origin is null) return;
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, origin.Value, cancellationToken);
        var item = await db.MediaItems.FindAsync([id], cancellationToken);
        if (item is not null) await db.Entry(item).ReloadAsync(cancellationToken);
        if (item is { Status: MediaStatus.Blocked }) { await RecoverBlockedAsync(id, now, cancellationToken); return; }
        if (item is { RemovedAt: not null }) { await RemoveCoreAsync(item, now, cancellationToken); return; }
        if (item is not { Status: MediaStatus.Pending, RemovedAt: null } || item.ObjectKey is null) return;
        if (item.ObjectKey.StartsWith("evidence/", StringComparison.Ordinal)) { await BlockCoreAsync(item, null, "sealed-object-state", now, cancellationToken); return; }
        if (!await db.Accounts.AnyAsync(a => a.Id == item.AccountId && a.Status == AccountStatus.Active, cancellationToken)) return;
        byte[]? data;
        try { data = await Store!.GetAsync(item.ObjectKey, cancellationToken); }
        catch (Exception exception) when (exception is IOException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning("Media {Id}: the store couldn't be read.", item.Id);
            data = null;
        }
        if (data is null || !MediaPolicy.Hash(data).SequenceEqual(item.Sha256))
        {
            await db.Entry(item).ReloadAsync(cancellationToken);
            if (item.RemovedAt is not null) { await RemoveCoreAsync(item, now, cancellationToken); return; }
            item.ScreenAttempts++;
            await PendingAsync(item, data is null ? "object-unavailable" : "object-changed", now, cancellationToken);
            return;
        }
        var response = await screening.ScreenAsync(data, cancellationToken);
        var decision = MediaScreeningPolicy.Decide(response, settings.RequireKnownContentCheck);
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (item.Status != MediaStatus.Pending) return;
        // A known-content verdict still preserves its source after a concurrent removal intent.
        if (item.RemovedAt is not null && decision.Verdict != ScreeningVerdict.Blocked) { await RemoveCoreAsync(item, now, cancellationToken); return; }
        item.ScreenAttempts++;
        (item.Screener, item.PolicyVersion) = (screening.Name, MediaScreeningPolicy.Version);
        item.Signals = JsonSerializer.Serialize(new
        {
            decision.Reason,
            Detections = decision.Evidence.Select(d => new { d.Label, Score = Math.Round(d.Score, 3) }),
            Nudity = response.Nudity.ToString(), Nsfw = response.IsNsfw, KnownContent = response.KnownContent.ToString(),
            Classification = response.KnownContent == EngineState.Completed ? response.KnownClassification : null,
        }, Json);
        // D424 (#530): a Photo Verified evidence photo that cleared screening (or was only flagged) waits for a person in the
        // Photo Identified queue, in its own private place; a known-content match is blocked like any other upload.
        if (item.Purpose == PhotoVerificationPolicy.Purpose && decision.Verdict is ScreeningVerdict.Passed or ScreeningVerdict.Uncertain)
        {
            var evidence = await Store!.GetAsync(item.ObjectKey!, cancellationToken) ?? throw new IOException("Media object missing.");
            var quarantined = item.ObjectKey!;
            await Store.PutAsync(MediaKeys.Verification(item.Id), evidence, item.ContentType, cancellationToken);
            (item.Status, item.ObjectKey, item.ScreenedAt, item.KnownContentChecked, item.NextScreenAt, item.LastScreenError)
                = (MediaStatus.Uncertain, MediaKeys.Verification(item.Id), now, decision.KnownContentChecked, null, null);
            Audit.Record(db, now, null, "system", "media.verification-ready", "media", item.Id.ToString(), decision.Reason);
            await SaveModerationAsync(item, true, false, false, now, cancellationToken);
            await DeleteSupersededCopyAsync(quarantined, cancellationToken);
            return;
        }
        // D499 (#86): a reporter's image that cleared screening, or was only flagged, moves to its own private place for staff
        // working the case. It never enters the photo review queue, a profile, an album or a chat, and no member link serves
        // it. A known-content match is blocked like any other upload (below).
        // D556 (#893): a member's photo sent to the team in a bot request takes the same route, to its own private place for staff
        // holding the request.
        if (item.Purpose is ReportEvidencePolicy.Purpose or HandoffPhotoPolicy.Purpose && decision.Verdict is ScreeningVerdict.Passed or ScreeningVerdict.Uncertain)
        {
            var quarantined = item.ObjectKey!;
            var flagged = decision.Verdict == ScreeningVerdict.Uncertain;
            var key = item.Purpose == HandoffPhotoPolicy.Purpose ? MediaKeys.HandoffPhoto(item.Id) : MediaKeys.ReportEvidence(item.Id);
            await Store!.PutAsync(key, data, item.ContentType, cancellationToken);
            (item.Status, item.ObjectKey, item.ScreenedAt, item.KnownContentChecked, item.NextScreenAt, item.LastScreenError)
                = (flagged ? MediaStatus.Uncertain : MediaStatus.Passed, key, now, decision.KnownContentChecked, null, null);
            Audit.Record(db, now, null, "system", flagged ? "media.uncertain" : "media.passed", "media", item.Id.ToString(), item.Purpose);
            await SaveModerationAsync(item, true, false, false, now, cancellationToken);
            if (quarantined != item.ObjectKey) await DeleteSupersededCopyAsync(quarantined, cancellationToken);
            // D556: the sender's chat shows the photo's new state (never the image).
            if (item.Purpose == HandoffPhotoPolicy.Purpose) await AttachmentChangedAsync(item, now, cancellationToken);
            // PR 926 review: a photo for the team that no request names (a Close request was waiting, or the member closed it first)
            // was left pending for this screening; now it has cleared, it is removed (the sweep deletes the object).
            if (item.Purpose == HandoffPhotoPolicy.Purpose && !await db.BotHandoffMessages.AnyAsync(x => x.MediaId == item.Id, cancellationToken))
            {
                item.RemovedAt ??= now;
                Audit.Record(db, now, null, "retention", "media.removed", "media", item.Id.ToString(), "handoff-photo-unbound");
                await db.SaveChangesAsync(cancellationToken);
            }
            return;
        }
        switch (decision.Verdict)
        {
            case ScreeningVerdict.Pending:
                await PendingAsync(item, decision.Reason, now, cancellationToken);
                return;
            case ScreeningVerdict.Passed:
                item.KnownContentChecked = decision.KnownContentChecked;
                await PassCoreAsync(item, null, now, cancellationToken,inspectionCompleted:true);
                return;
            case ScreeningVerdict.Uncertain when decision.Reason == ExplicitChatPolicy.NuditySignal && item.Purpose == AttachmentPolicy.Purpose
                && await ExplicitRecipientAsync(item, cancellationToken):
                // D428 (#546): a chat photo the automatic check flags for nudity, for a pair where it may be delivered, is rated
                // explicit and delivered without routine manual review (it opens blurred; staff can overturn it). Everything
                // else above still ran: malware, known-content matching, and the screening itself.
                (item.ContentRating, item.KnownContentChecked) = (ContentRating.Explicit, decision.KnownContentChecked);
                Audit.Record(db, now, null, "system", "media.explicit-auto", "media", item.Id.ToString(), decision.Reason);
                await PassCoreAsync(item, null, now, cancellationToken, inspectionCompleted: true);
                return;
            case ScreeningVerdict.Uncertain:
                (item.Status, item.ScreenedAt, item.KnownContentChecked, item.NextScreenAt, item.LastScreenError) = (MediaStatus.Uncertain, now, decision.KnownContentChecked, null, null);
                Audit.Record(db, now, null, "system", "media.uncertain", "media", item.Id.ToString(), decision.Reason);
                await SaveModerationAsync(item,true,true,false,now,cancellationToken);
                await AttachmentChangedAsync(item, now, cancellationToken);
                return;
            case ScreeningVerdict.Blocked:
                item.KnownContentChecked = true;
                await BlockCoreAsync(item, null, "known-content-match", now, cancellationToken,inspectionCompleted:true);
                return;
        }
    }

    /// <summary>D423: the chat photo's recipient may receive it as explicit now (both ID Verified, recipient opted in for a connected mode).</summary>
    private async Task<bool> ExplicitRecipientAsync(MediaItem item, CancellationToken cancellationToken)
    {
        if (item.ConversationId is not { } conversation) return false;
        var pair = await db.Conversations.AsNoTracking().Where(c => c.Id == conversation && c.ClosedAt == null).Select(c => new { c.PairLow, c.PairHigh }).SingleOrDefaultAsync(cancellationToken);
        if (pair is null) return false;
        var recipient = pair.PairLow == item.AccountId ? pair.PairHigh : pair.PairLow;
        return await Swoovr.Api.Connections.ExplicitChat.AllowedAsync(db, item.AccountId, recipient, cancellationToken);
    }

    private void RecordReview(MediaItem item,Guid? actor,MediaReviewMetadata? review,DateTimeOffset now)
    {
        if(actor is null||review is null)return;
        item.ReviewReasonCode=review.Code;
        PhotoReviewWorkflows.Stage(db, item, actor, MediaReviewReasons.All.Single(r => r.Code == review.Code).Decision, review.Code, review.Notes, now);
        if(review.Notes is not null)item.ReviewReason=review.Notes;
        Audit.Record(db,now,actor,"account","media.reviewed","media",item.Id.ToString(),review.Code);
    }

    private async Task SaveModerationAsync(MediaItem item,bool inspected,bool candidate,bool refused,DateTimeOffset now,CancellationToken token)
    {
        await using var barrier=await Swoovr.Api.Retention.PreservationLease.SharedAsync(db,token);
        var owns=db.Database.CurrentTransaction is null;
        await using var transaction=owns?await db.Database.BeginTransactionAsync(token):null;
        if(refused)await db.MediaPlacements.Where(p=>p.MediaId==item.Id).ExecuteDeleteAsync(token);
        // #231: a refused photo leaves every album too (the owner still sees it in the library while it can be appealed).
        if(refused)await db.PhotoAlbumItems.Where(e=>e.MediaId==item.Id).ExecuteDeleteAsync(token);
        // D532 (issue 828): a place photo is staff-added content, not a member's, so it has no member transparency record.
        if(refused&&item.Purpose!=PlacePhotoPolicy.Purpose)await services.GetRequiredService<Swoovr.Api.Moderation.ModerationTransparencyRecorder>().StageMediaDecisionAsync(item,inspected,now,token);
        if(inspected)await services.GetRequiredService<Swoovr.Api.Moderation.ModerationInspectionRecorder>().CompletedAsync(
            Swoovr.Api.Moderation.ModerationInspectionRecorder.ImageDefinition,item.Id,false,candidate,token);
        await db.SaveChangesAsync(token);
        if(transaction is not null)await transaction.CommitAsync(token);
    }

    private async Task PendingAsync(MediaItem item, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        (item.LastScreenError, item.NextScreenAt) = (reason, MediaPolicy.NextAttempt(item.ScreenAttempts, now));
        if (item.ScreenAttempts == 1) Audit.Record(db, now, null, "system", "media.pending", "media", item.Id.ToString(), reason);
        // Stalled: still private and still retried hourly, but reported once (audit + error log for alerting) and shown on
        // the staff Overview. Never sent to human review without its known-content check.
        if (item.ScreenAttempts == MediaPolicy.StallAttempts)
        {
            Audit.Record(db, now, null, "system", "media.stalled", "media", item.Id.ToString(), reason);
            log.LogError("Media {Id} is stalled after {Attempts} screening attempts: {Reason}.", item.Id, item.ScreenAttempts, reason);
        }
        await using var barrier=await Swoovr.Api.Retention.PreservationLease.SharedAsync(db,cancellationToken);
        await using var transaction=db.Database.CurrentTransaction is null?await db.Database.BeginTransactionAsync(cancellationToken):null;
        await services.GetRequiredService<Swoovr.Api.Moderation.ModerationInspectionRecorder>().FailedInTransactionAsync(Swoovr.Api.Moderation.ModerationInspectionRecorder.ImageDefinition,item.Id,cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if(transaction is not null)await transaction.CommitAsync(cancellationToken);
        log.LogInformation("Media {Id} stays pending: {Reason}.", item.Id, reason);
    }

    /// <summary>
    /// Operator recovery (`media rescreen`): makes pending photos due now so the worker screens them on its next sweep,
    /// instead of waiting for the hourly retry. Optionally only those whose last attempt failed with <paramref name="reason"/>.
    /// Decisions are untouched; a photo only leaves Pending through a completed screening.
    /// </summary>
    public async Task<int> RescreenPendingAsync(string? reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var query = db.MediaItems.Where(i => i.Status == MediaStatus.Pending && i.RemovedAt == null && (i.NextScreenAt == null || i.NextScreenAt > now));
        if (reason is not null) query = query.Where(i => i.LastScreenError == reason);
        var count = await query.ExecuteUpdateAsync(set => set.SetProperty(i => i.NextScreenAt, now), cancellationToken);
        if (count > 0) Audit.Record(db, now, null, "system", "media.rescreen-requested", "media", "pending", reason ?? "all");
        await db.SaveChangesAsync(cancellationToken);
        return count;
    }

    /// <summary>Publishes a photo: the object moves out of quarantine; a replacement takes over its original's places.</summary>
    public async Task<bool> PassAsync(MediaItem item, Guid? reviewer, DateTimeOffset now, CancellationToken cancellationToken,MediaReviewMetadata? review=null)
    {
        await PublicationBarrierAsync(item.Id, "before-lease", cancellationToken);
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, item.AccountId, cancellationToken);
        now = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow();
        if (reviewer is { } staff && await PhotoReviewWorkflows.AckUntilAsync(db, staff, now, cancellationToken) is null) return false;
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (db.Entry(item).State == EntityState.Detached || item.RemovedAt is not null || item.ObjectKey is null || item.ObjectKey.StartsWith("evidence/", StringComparison.Ordinal)
            || item.Status != (reviewer is null ? MediaStatus.Pending : MediaStatus.Uncertain)
            // D499: a report image is never published; screening alone decides it (ScreenAsync). D556: nor a photo sent to the team.
            || item.Purpose is ReportEvidencePolicy.Purpose or HandoffPhotoPolicy.Purpose) return false;
        return await PassCoreAsync(item, reviewer, now, cancellationToken,review:review);
    }

    private async Task<bool> PassCoreAsync(MediaItem item, Guid? reviewer, DateTimeOffset now, CancellationToken cancellationToken,bool inspectionCompleted=false,MediaReviewMetadata? review=null)
    {
        var data = await Store!.GetAsync(item.ObjectKey!, cancellationToken) ?? throw new IOException("Media object missing.");
        await PublicationBarrierAsync(item.Id, "after-read", cancellationToken);
        // D525: an approved voice clip has its own place.
        var published = item.Purpose == VoiceIntroPolicy.Purpose ? MediaKeys.Voice(item.Id) : MediaKeys.Photo(item.Id);
        // A removal can be staged without waiting for the lifecycle lease.
        if (await db.MediaItems.AnyAsync(i => i.Id == item.Id && i.RemovedAt != null, cancellationToken)
            || !await db.Accounts.AnyAsync(a => a.Id == item.AccountId && a.Status == AccountStatus.Active, cancellationToken))
        {
            await db.Entry(item).ReloadAsync(cancellationToken);
            if (item.RemovedAt is not null) await RemoveCoreAsync(item, now, cancellationToken);
            return false;
        }
        await Store.PutAsync(published, data, item.ContentType, cancellationToken);
        var quarantined = item.ObjectKey!;
        (item.Status, item.ObjectKey, item.ScreenedAt, item.NextScreenAt, item.LastScreenError) = (MediaStatus.Passed, published, item.ScreenedAt ?? now, null, null);
        if (reviewer is not null) (item.ReviewedBy, item.ReviewedAt) = (reviewer, now);
        RecordReview(item,reviewer,review,now);
        // D532 (issue 828): a place photo becomes its place's cover (Places/PlaceCoverEndpoints); it never goes on a profile.
        if (item.Purpose == PlacePhotoPolicy.Purpose) return await PlaceCoverPassedAsync(item, reviewer, quarantined, published, now, inspectionCompleted, cancellationToken);
        if (item.Purpose == AttachmentPolicy.Purpose)
        {
            // A chat photo never goes on a profile; the recipient sees it from now on (#41).
            Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", "media.passed", "media", item.Id.ToString(), reviewer is null ? "attachment" : "review");
            // D423 (PR 606/607 review): an explicit photo its recipient can't receive is marked refused in this same save.
            await Swoovr.Api.Connections.ExplicitChat.MarkUndeliverableAsync(db, item, now, cancellationToken);
            await SaveModerationAsync(item,inspectionCompleted,false,false,now,cancellationToken);
            if (quarantined != published) await DeleteSupersededCopyAsync(quarantined, cancellationToken);
            await AttachmentChangedAsync(item, now, cancellationToken);
            return true;
        }
        var places = item.ReplacesId is { } old
            ? await db.MediaPlacements.Where(p => p.AccountId == item.AccountId && p.MediaId == old).ToListAsync(cancellationToken) : [];
        foreach (var place in places) place.MediaId = item.Id;
        // #231: a replaced library photo keeps its album positions (album entries are keyed by photo, so re-add them).
        if (item.ReplacesId is { } previous)
            foreach (var entry in await db.PhotoAlbumItems.Where(e => e.MediaId == previous).ToListAsync(cancellationToken))
            {
                db.PhotoAlbumItems.Remove(entry);
                db.PhotoAlbumItems.Add(new PhotoAlbumItem { AlbumId = entry.AlbumId, MediaId = item.Id, Position = entry.Position });
            }
        // D293: approval adds to the shared library only. No mode or main is inferred.
        // Explicit replacement keeps the existing mode placements and their main selections.
        Audit.Record(db, now, reviewer, reviewer is null ? "system" : "account", "media.passed", "media", item.Id.ToString(), reviewer is null ? null : "review");
        // The original leaves in the same save that publishes its replacement, so nobody ever sees both or neither.
        var original = item.ReplacesId is { } replaced && await db.MediaItems.FindAsync([replaced], cancellationToken) is { Status: MediaStatus.Passed } found ? found : null;
        var retired = original is null ? new List<MediaItem>() : [original];
        // Issue 763 (D505): an official bot profile (no sign-in) has one photo, set by an Admin, shown in every mode. Its approval
        // makes it the main photo in each mode and retires any other approved photo, in this same save.
        if (item.AlbumId is null && item.Purpose is null && await db.Accounts.AnyAsync(a => a.Id == item.AccountId && a.Issuer == BotProfiles.Issuer, cancellationToken))
            retired.AddRange(await BotPhotoAsync(item, original?.Id, cancellationToken));
        foreach (var gone in retired)
        {
            (gone.Status, gone.RemovedAt) = (MediaStatus.Removed, now);
            Audit.Record(db, now, item.AccountId, "account", "media.removed", "media", gone.Id.ToString(), "replaced");
        }
        await SaveModerationAsync(item,inspectionCompleted,false,false,now,cancellationToken);
        if (quarantined != published) await DeleteSupersededCopyAsync(quarantined, cancellationToken);
        foreach (var gone in retired) await DeleteObjectIfAllowedAsync(gone, now, cancellationToken);
        await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, ProfileChangeOrigin.Member, cancellationToken);
        return true;
    }

    /// <summary>
    /// Issue 763 (D505): a bot profile's approved photo becomes its main photo in every connection mode (one photo, independent
    /// of mode; where the bot is listed still follows its authorised modes). Staged only; the caller saves. Returns the bot's
    /// other approved profile photos, which the caller retires.
    /// </summary>
    private async Task<List<MediaItem>> BotPhotoAsync(MediaItem item, Guid? original, CancellationToken cancellationToken)
    {
        var modes = await db.ConnectionModes.Select(m => m.Id).ToListAsync(cancellationToken);
        var existing = await db.MediaPlacements.Where(p => p.AccountId == item.AccountId).ToListAsync(cancellationToken);
        foreach (var mode in modes)
        {
            if (existing.FirstOrDefault(p => p.Scope == mode && p.Position == 0) is { } slot) (slot.MediaId, slot.IsMain) = (item.Id, true);
            else db.MediaPlacements.Add(new MediaPlacement { AccountId = item.AccountId, Scope = mode, Position = 0, MediaId = item.Id, IsMain = true });
        }
        db.MediaPlacements.RemoveRange(existing.Where(p => p.Position != 0 || !modes.Contains(p.Scope)));
        return await db.MediaItems.Where(i => i.AccountId == item.AccountId && i.Id != item.Id && i.Id != original && i.Purpose == null && i.AlbumId == null
            && i.Status == MediaStatus.Passed && i.RemovedAt == null).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Known abuse material (procedure §4): sealed into the evidence store with the evidence key (no copy left in
    /// quarantine), never served to anyone, a Serious Safety Incident in the admin queue, a provisional legal hold and the
    /// escalation email with ids only. The member is told only "not approved", as for any refusal.
    /// </summary>
    public async Task<bool> BlockAsync(MediaItem item, Guid? actor, string reason, DateTimeOffset now, CancellationToken cancellationToken,MediaReviewMetadata? review=null)
    {
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, item.AccountId, cancellationToken);
        now = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow();
        if (actor is { } staff && await PhotoReviewWorkflows.AckUntilAsync(db, staff, now, cancellationToken) is null) return false;
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (db.Entry(item).State == EntityState.Detached || item.Status != MediaStatus.Blocked
            && (item.RemovedAt is not null || item.ObjectKey is null || item.Status is not (MediaStatus.Uncertain or MediaStatus.Passed))) return false;
        await BlockCoreAsync(item, actor, reason, now, cancellationToken,review:review);
        return true;
    }

    private async Task BlockCoreAsync(MediaItem item, Guid? actor, string reason, DateTimeOffset now, CancellationToken cancellationToken,bool inspectionCompleted=false,MediaReviewMetadata? review=null)
    {
        if (item.Status != MediaStatus.Blocked)
        {
            (item.Status, item.ScreenedAt, item.NextScreenAt, item.LastScreenError) = (MediaStatus.Blocked, item.ScreenedAt ?? now, null, null);
            if (actor is not null) (item.ReviewedBy, item.ReviewedAt) = (actor, now);
            RecordReview(item,actor,review,now);
            if (review is null) PhotoReviewWorkflows.Stage(db, item, actor, "escalate", "SPECIALIST_RESTRICTED", null, now);
            item.PreservationPendingAt = now; item.NextPreservationAt = now; item.PreservationLegacy = false;
            item.PreservationSourceKey = item.ObjectKey;
            Audit.Record(db, now, actor, actor is null ? "system" : "account", "media.blocked", "media", item.Id.ToString(), reason);
            await Swoovr.Api.Verification.PhotoVerificationEndpoints.ClosedByScreeningAsync(db, item, now, cancellationToken);
            await SaveModerationAsync(item,inspectionCompleted,false,true,now,cancellationToken); // Source, fact and inspection total precede effects.
            // PR 870 review: an approved photo or voice clip that is blocked leaves the profile at once; record that, as a rejection does.
            await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, actor is null ? ProfileChangeOrigin.System : ProfileChangeOrigin.Staff, cancellationToken);
        }
        await RecoverBlockedAsync(item.Id, now, cancellationToken);
    }

    /// <summary>A reviewer's refusal: off every profile, the object deleted unless a hold needs it.</summary>
    public async Task<bool> RejectAsync(MediaItem item, Guid reviewer, string? reason, DateTimeOffset now, CancellationToken cancellationToken,MediaReviewMetadata? review=null)
    {
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, item.AccountId, cancellationToken);
        now = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow();
        if (reviewer is { } staff && await PhotoReviewWorkflows.AckUntilAsync(db, staff, now, cancellationToken) is null) return false;
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (db.Entry(item).State == EntityState.Detached || item.RemovedAt is not null || item.Status is not (MediaStatus.Uncertain or MediaStatus.Passed)) return false;
        (item.Status, item.ReviewedBy, item.ReviewedAt, item.ReviewReason, item.NextScreenAt) = (MediaStatus.Rejected, reviewer, now, reason, null);
        item.RejectedRetainUntil = now + PhotoReviewPolicy.AppealWindow;
        RecordReview(item,reviewer,review,now);
        if (review is null) PhotoReviewWorkflows.Stage(db, item, reviewer, "reject", "LEGACY_REJECT", reason, now);
        Audit.Record(db, now, reviewer, "account", "media.rejected", "media", item.Id.ToString());
        await SaveModerationAsync(item,false,false,true,now,cancellationToken);
        await DeleteObjectIfAllowedAsync(item, now, cancellationToken);
        await AttachmentChangedAsync(item, now, cancellationToken);
        await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, ProfileChangeOrigin.Staff, cancellationToken);
        return true;
    }

    /// <summary>
    /// The member removes a photo. Blocked and rejected items keep their status (a blocked one stays evidence); the rest
    /// become Removed. The object goes unless a hold covers the account or hold status is unknown (then the sweep retries).
    /// </summary>
    public async Task RemoveAsync(MediaItem item, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Hide immediately, even while a classifier owns the source. Physical deletion waits for that lease.
        await db.MediaItems.Where(i => i.Id == item.Id && i.RemovedAt == null).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), cancellationToken);
        // #231: it leaves its albums at once too (album entries are metadata, never evidence).
        await db.PhotoAlbumItems.Where(e => e.MediaId == item.Id).ExecuteDeleteAsync(cancellationToken);
        Audit.Record(db, now, actor, "account", "media.removed", "media", item.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        queue.Enqueue(item.Id);
        await using var lease = await AccountLifecycleLease.TryAcquireMediaAsync(db, item.AccountId, cancellationToken);
        if (lease is null) return;
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (db.Entry(item).State != EntityState.Detached) await RemoveCoreAsync(item, now, cancellationToken);
    }

    /// <param name="origin">Issue 835 (D542): a removal finishes the member's own Remove unless a caller says otherwise.</param>
    private async Task RemoveCoreAsync(MediaItem item, DateTimeOffset now, CancellationToken cancellationToken, ProfileChangeOrigin origin = ProfileChangeOrigin.Member)
    {
        if (item.Status is MediaStatus.Pending or MediaStatus.Passed or MediaStatus.Uncertain) (item.Status, item.NextScreenAt) = (MediaStatus.Removed, null);
        await db.MediaPlacements.Where(p => p.MediaId == item.Id).ExecuteDeleteAsync(cancellationToken);
        await db.PhotoAlbumItems.Where(e => e.MediaId == item.Id).ExecuteDeleteAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (item.ObjectKey is not null) await DeleteObjectIfAllowedAsync(item, now, cancellationToken);
        await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, origin, cancellationToken);
    }

    /// <summary>A chat photo's state changed: the sender's chat shows it, and once it passed the recipient sees it (#41).</summary>
    private async Task AttachmentChangedAsync(MediaItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (item.Purpose is not (AttachmentPolicy.Purpose or HandoffPhotoPolicy.Purpose)) return;
        try { await Connections.MessagingEndpoints.AttachmentChangedAsync(services, item, now, cancellationToken); }
        catch (Exception error) when (error is DbUpdateException or InvalidOperationException)
        {
            log.LogWarning("Media {Id}: the chat wasn't told about the photo's state.", item.Id);
        }
    }

    private async Task DeleteSupersededCopyAsync(string key, CancellationToken cancellationToken)
    {
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        if (!await Store!.DeleteAsync(key, cancellationToken)) throw new IOException("Superseded media copy deletion failed.");
    }

    /// <summary>D427 (#530): a Photo Verified evidence photo 30 days after its decision. It's marked removed and its object
    /// deleted under the same rules as any other (held accounts and safety retention keep it).</summary>
    public async Task<bool> DeleteVerificationEvidenceAsync(MediaItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (item.Purpose != PhotoVerificationPolicy.Purpose || Store is null) return false;
        if (item.Status is MediaStatus.Passed or MediaStatus.Uncertain or MediaStatus.Rejected)
        { (item.Status, item.RemovedAt, item.RejectedRetainUntil) = (MediaStatus.Removed, item.RemovedAt ?? now, null); await db.SaveChangesAsync(cancellationToken); }
        return await DeleteObjectIfAllowedAsync(item, now, cancellationToken);
    }

    private async Task<bool> DeleteObjectIfAllowedAsync(MediaItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        await db.Entry(item).ReloadAsync(cancellationToken);
        if (db.Entry(item).State == EntityState.Detached || item.ObjectKey is null) return false;
        if (item.Status == MediaStatus.Rejected && item.RejectedRetainUntil is { } until && now < until) return false;
        var evidence = services.GetRequiredService<Evidence.EvidencePreservation>();
        if (await services.GetRequiredService<Retention.SafetyRetention>().MediaRequiredAsync(item, cancellationToken)) return false;
        var held = await evidence.TryHeldAccountsAsync(cancellationToken);
        var ownReleased = item.HoldId is { } hold && await db.LegalHolds.AnyAsync(h => h.Id == hold && h.Status == LegalHoldStatus.Released, cancellationToken);
        if (!MediaPolicy.MayDeleteObject(item, held, ownReleased) || !await Store!.DeleteAsync(item.ObjectKey!, cancellationToken)) return false;
        (item.ObjectKey, item.ObjectDeletedAt) = (null, now);
        Audit.Record(db, now, null, "system", "media.object-deleted", "media", item.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// The purge sweep (`accounts purge`): objects of removed, rejected and released-blocked items go unless held; removed
    /// rows go once their object has. Returns (deleted, kept), or null when hold status is unknown (nothing deleted).
    /// </summary>
    public async Task<(int Deleted, int Kept)?> SweepAsync(DateTimeOffset now, CancellationToken cancellationToken, bool deferredOnly = false, Guid? onlyAccount = null)
    {
        if (Store is null) return (0, 0);
        var evidence = services.GetRequiredService<Evidence.EvidencePreservation>();
        if (await evidence.TryHeldAccountsAsync(cancellationToken) is null) return null;
        await ExpireReportEvidenceAsync(now, cancellationToken, onlyAccount);
        await ExpireUnboundHandoffPhotosAsync(now, cancellationToken, onlyAccount);
        var (deleted, kept) = (0, 0);
        foreach (var item in await db.MediaItems.Where(i => i.ObjectKey != null && (onlyAccount == null || i.AccountId == onlyAccount)
                     && (deferredOnly ? i.RemovedAt != null && (i.Status == MediaStatus.Pending || i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain)
                         : i.RemovedAt != null || i.Status == MediaStatus.Removed || i.Status == MediaStatus.Rejected || i.Status == MediaStatus.Blocked)).ToListAsync(cancellationToken))
        {
            await using var lease = await AccountLifecycleLease.TryAcquireMediaAsync(db, item.AccountId, cancellationToken);
            if (lease is null) { kept++; continue; }
            await db.Entry(item).ReloadAsync(cancellationToken);
            if (db.Entry(item).State == EntityState.Detached || item.ObjectKey is null) continue;
            if (item.RemovedAt is not null && item.Status is MediaStatus.Pending or MediaStatus.Passed or MediaStatus.Uncertain)
                await RemoveCoreAsync(item, now, cancellationToken);
            if (item.ObjectKey is null || await DeleteObjectIfAllowedAsync(item, now, cancellationToken)) deleted++; else kept++;
        }
        if (!deferredOnly)
            foreach (var empty in await db.MediaItems.Where(i => i.Status == MediaStatus.Removed && i.ObjectKey == null && (onlyAccount == null || i.AccountId == onlyAccount)).ToListAsync(cancellationToken))
            {
                await using var lease = await AccountLifecycleLease.TryAcquireMediaAsync(db, empty.AccountId, cancellationToken);
                if (lease is null) continue;
                await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
                await db.Entry(empty).ReloadAsync(cancellationToken);
                if (db.Entry(empty).State == EntityState.Detached || empty.Status != MediaStatus.Removed || empty.ObjectKey != null) continue;
                var held = await evidence.TryHeldAccountsAsync(cancellationToken);
                if (held is null) return null;
                if (held.Contains(empty.AccountId) || await services.GetRequiredService<Retention.SafetyRetention>().MediaRequiredAsync(empty, cancellationToken)) continue;
                await db.MediaItems.Where(i => i.Id == empty.Id).ExecuteDeleteAsync(cancellationToken);
            }
        return (deleted, kept);
    }

    /// <summary>
    /// D499 (#86): report images that were never named in a report (past <see cref="ReportEvidencePolicy.PurgeAfter"/>), and
    /// named ones whose case content reached the end of its retention (D144, D216), are marked removed. The sweep then deletes
    /// each object and row under the usual rules: never while a hold covers the account or hold status is unknown, nor while
    /// case evidence or a sealed copy still names it. A blocked image is left to its own known-content route.
    /// </summary>
    public async Task<int> ExpireReportEvidenceAsync(DateTimeOffset now, CancellationToken cancellationToken, Guid? onlyAccount = null)
    {
        var unused = now - ReportEvidencePolicy.PurgeAfter;
        var ids = await db.MediaItems.Where(i => i.Purpose == ReportEvidencePolicy.Purpose && i.RemovedAt == null && i.Status != MediaStatus.Blocked
                && (onlyAccount == null || i.AccountId == onlyAccount)
                && (db.ReportAttachments.Any(a => a.MediaId == i.Id)
                    ? db.ReportAttachments.Any(a => a.MediaId == i.Id && db.Reports.Any(r => r.Id == a.ReportId && db.ModerationCases.Any(c => c.Id == r.CaseId && c.EvidencePurgedAt != null)))
                    : i.CreatedAt < unused))
            .Select(i => i.Id).Take(500).ToListAsync(cancellationToken);
        if (ids.Count == 0) return 0;
        var count = await db.MediaItems.Where(i => ids.Contains(i.Id) && i.RemovedAt == null && i.Status != MediaStatus.Blocked)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), cancellationToken);
        foreach (var id in ids) Audit.Record(db, now, null, "retention", "media.removed", "media", id.ToString(), "report-evidence-expired");
        await db.SaveChangesAsync(cancellationToken);
        return count;
    }

    /// <summary>
    /// D556 (#893): a photo uploaded for a bot request that no request thread names (the send failed, or the member closed the
    /// request before it was answered), past <see cref="HandoffPhotoPolicy.UnboundPurgeAfter"/>, is marked removed; the sweep then
    /// deletes it under the usual hold rules. A blocked one is left to its known-content route. Photos the thread names go with the
    /// thread (<c>BotHandoffRetention</c>).
    /// </summary>
    public async Task<int> ExpireUnboundHandoffPhotosAsync(DateTimeOffset now, CancellationToken cancellationToken, Guid? onlyAccount = null)
    {
        var unused = now - HandoffPhotoPolicy.UnboundPurgeAfter;
        // PR 926 review: only screened ones (a pending one awaits its known-content screening, which removes it if still unnamed).
        var ids = await db.MediaItems.Where(i => i.Purpose == HandoffPhotoPolicy.Purpose && i.RemovedAt == null && (i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain) && i.CreatedAt < unused
                && (onlyAccount == null || i.AccountId == onlyAccount) && !db.BotHandoffMessages.Any(m => m.MediaId == i.Id))
            .Select(i => i.Id).Take(500).ToListAsync(cancellationToken);
        if (ids.Count == 0) return 0;
        var count = await db.MediaItems.Where(i => ids.Contains(i.Id) && i.RemovedAt == null && (i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain))
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), cancellationToken);
        foreach (var id in ids) Audit.Record(db, now, null, "retention", "media.removed", "media", id.ToString(), "handoff-photo-unbound");
        await db.SaveChangesAsync(cancellationToken);
        return count;
    }

    /// <summary>Final deletion (D170): every item of the account leaves its profile; objects follow in the sweep unless held.</summary>
    public static async Task RemoveAllAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.MediaPlacements.Where(p => p.AccountId == account).ExecuteDeleteAsync(cancellationToken);
        // #231: albums (their entries and modes cascade) and the explicit media choices go with the profile.
        await db.PhotoAlbums.Where(a => a.AccountId == account).ExecuteDeleteAsync(cancellationToken);
        await db.ExplicitMediaPreferences.Where(p => p.AccountId == account).ExecuteDeleteAsync(cancellationToken);
        // D525: where the voice introduction showed (the clip itself is a media item, below).
        await db.VoiceIntroModes.Where(m => m.AccountId == account).ExecuteDeleteAsync(cancellationToken);
        // D532 (PR 884 review): a place cover belongs to the place, not to the staff member who added it, so it stays when
        // their account is deleted (staff remove covers on the place page).
        await db.MediaItems.Where(i => i.AccountId == account && i.Purpose != PlacePhotoPolicy.Purpose && (i.Status == MediaStatus.Pending || i.Status == MediaStatus.Passed || i.Status == MediaStatus.Uncertain))
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Removed).SetProperty(i => i.RemovedAt, now).SetProperty(i => i.NextScreenAt, (DateTimeOffset?)null), cancellationToken);
        await db.MediaItems.Where(i => i.AccountId == account && i.Purpose != PlacePhotoPolicy.Purpose && i.RemovedAt == null).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), cancellationToken);
    }

    /// <summary>D298: an independent Admin can clear a retained rejection only after a fresh complete screening pass.</summary>
    public async Task<bool> ReconsiderAsync(MediaItem item, Guid actor, string reason, DateTimeOffset now, CancellationToken token, bool notifyOutcome = true)
    {
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, item.AccountId, token);
        await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, item.AccountId, token);
        now = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow();
        await db.Entry(item).ReloadAsync(token);
        if (item.Status != MediaStatus.Rejected || item.RemovedAt is not null || item.ObjectKey is null || item.ObjectKey.StartsWith("evidence/") || item.RejectedRetainUntil is null || item.RejectedRetainUntil <= now || item.ReviewedBy == actor
            // PR 871 review: four-eyes; nobody reconsiders a photo they uploaded (a place cover's uploader is staff).
            || item.AccountId == actor || Store is null
            || !await db.Accounts.AnyAsync(a => a.Id == item.AccountId && a.Status == AccountStatus.Active, token)) return false;
        if (await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, token) is null) return false;
        // PR 884 review: a place photo that was replaced, withdrawn or removed is never reconsidered; nothing is staged or deleted.
        if (item.Purpose == PlacePhotoPolicy.Purpose && !await PlaceCoverReconsiderableAsync(item.Id, token)) return false;
        // Generic reconsideration must not bypass an appeal committed while it waited for account/media authority.
        if (notifyOutcome && await db.Set<MediaAppeal>().AnyAsync(a => a.MediaId == item.Id, token)) return false;
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        PhotoReviewWorkflows.Stage(db, item, actor, "reconsider-request", "RECONSIDER_REQUESTED", reason, now);
        Audit.Record(db, now, actor, "account", "media.reconsider-requested", "media", item.Id.ToString()); await db.SaveChangesAsync(token);
        var data = await Store.GetAsync(item.ObjectKey, token);
        if (data is null) { if (transaction is not null) await transaction.CommitAsync(token); return false; }
        // D525: a voice clip has no automatic screening; the independent Admin's decision is the review.
        var voice = item.Purpose == VoiceIntroPolicy.Purpose;
        var decision = voice ? new ScreeningDecision(ScreeningVerdict.Passed, VoiceIntroPolicy.ReviewSignal, false, [])
            : MediaScreeningPolicy.Decide(await screening.ScreenAsync(data, token), settings.RequireKnownContentCheck);
        now = services.GetService<TimeProvider>()?.GetUtcNow() ?? TimeProvider.System.GetUtcNow();
        if (decision.Verdict == ScreeningVerdict.Blocked)
        {
            item.Screener = screening.Name;
            item.KnownContentChecked = true; item.Status = MediaStatus.Blocked; item.ScreenedAt = now;
            // This is a new automated screening action; prior human attribution remains in decision history.
            item.ReviewedBy = null; item.ReviewedAt = null;
            item.PreservationPendingAt = now; item.NextPreservationAt = now; item.PreservationLegacy = false; item.PreservationSourceKey = item.ObjectKey;
            PhotoReviewWorkflows.Stage(db, item, actor, "escalate", "SPECIALIST_RESTRICTED", null, now);
            Audit.Record(db, now, actor, "account", "media.blocked", "media", item.Id.ToString(), "known-content-match-on-reconsideration");
            // Commit the blocked source/outbox first; the existing preservation worker retries the specialist workflow.
            await SaveModerationAsync(item, true, false, true, now, token);
            if (transaction is not null) await transaction.CommitAsync(token); return false;
        }
        if (decision.Verdict != ScreeningVerdict.Passed) { if (transaction is not null) await transaction.CommitAsync(token); return false; }
        if (item.RejectedRetainUntil <= now || await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, token) is null)
        { if (transaction is not null) await transaction.CommitAsync(token); return false; }
        // Keep the same private object key: source bytes cannot disappear between object operations and DB commit.
        // Approval restores the library item only; former mode placements are never silently republished.
        item.Screener = voice ? VoiceIntroPolicy.Screener : screening.Name;
        item.Status = MediaStatus.Passed; item.KnownContentChecked = decision.KnownContentChecked; item.ScreenedAt = now;
        // D525: one voice clip per member. Any other approved clip leaves in this same save (the sweep deletes its object).
        if (voice)
            foreach (var other in await db.MediaItems.Where(i => i.AccountId == item.AccountId && i.Id != item.Id && i.Purpose == VoiceIntroPolicy.Purpose
                         && i.Status == MediaStatus.Passed && i.RemovedAt == null).ToListAsync(token))
            {
                (other.Status, other.RemovedAt) = (MediaStatus.Removed, now);
                Audit.Record(db, now, item.AccountId, "account", "media.removed", "media", other.Id.ToString(), "replaced");
            }
        item.ReviewedBy = actor; item.ReviewedAt = now; item.RejectedRetainUntil = null;
        RecordReview(item, actor, new MediaReviewMetadata("APPROVED_AFTER_REVIEW", null), now);
        if (notifyOutcome) PhotoReviewWorkflows.Stage(db, item, actor, "reconsider-approved", "APPROVED_AFTER_REVIEW", null, now);
        // D532 (PR 871 review): a reconsidered place cover (an Admin's reconsideration or an approved appeal) is promoted exactly
        // as an approval is: under the place's cover lease it becomes the one cover and the previous cover is retired. It keeps
        // its object key (as every reconsidered photo does), so no copy is deleted before this transaction commits.
        if (item.Purpose == PlacePhotoPolicy.Purpose)
        {
            var retired = new List<MediaItem>();
            var promoted = await PlaceCoverPassedAsync(item, actor, item.ObjectKey!, item.ObjectKey!, now, false, token, reconsidering: true, deferred: retired);
            if (transaction is null) return promoted; // A caller's transaction (an appeal): the deferred sweep removes them after it commits.
            await transaction.CommitAsync(token);
            // PR 871 review: only now, after the commit, are the replaced covers' objects deleted.
            foreach (var gone in retired) await RemoveCoreAsync(gone, now, token, ProfileChangeOrigin.System);
            return promoted;
        }
        await SaveModerationAsync(item, false, false, false, now, token);
        // PR 870 review: a restored voice clip plays again in its chosen modes (and retires any other), so the profile version
        // is captured in the same transaction. A restored photo returns to the library only, so its capture records no change.
        await Profiles.ProfilePrivacy.CaptureAsync(db, item.AccountId, now, ProfileChangeOrigin.Staff, token);
        if (transaction is not null) await transaction.CommitAsync(token);
        await AttachmentChangedAsync(item, now, token); return true;
    }

    /// <summary>The bytes of a photo the member may export (never a refused one: those read the same as each other).</summary>
    public async Task<byte[]?> ExportBytesAsync(MediaItem item, CancellationToken cancellationToken) =>
        Store is null || item.ObjectKey is null || item.Purpose is PhotoVerificationPolicy.Purpose or ReportEvidencePolicy.Purpose or HandoffPhotoPolicy.Purpose || item.Status is MediaStatus.Blocked or MediaStatus.Rejected || item.ObjectKey.StartsWith("evidence/")
            ? null : await Store.GetAsync(item.ObjectKey, cancellationToken);

    /// <summary>Bytes for a signed link: a passed photo (member link) or an uncertain one (review link); never anything else.</summary>
    public async Task<byte[]?> ServeAsync(MediaItem item, string variant, CancellationToken cancellationToken)
    {
        // A case link (#41: a reported chat photo, for an admin with a recorded purpose) serves a passed or uncertain one,
        // even after delete for both while its object is kept; never a blocked one.
        // D424 (#530): a Photo Verified evidence photo is only ever served to staff deciding it, on its own link.
        if ((item.Purpose == PhotoVerificationPolicy.Purpose) != (variant == "verification")) return null;
        // D499 (#86): a reporter's image is only ever served to staff working its case, on a case link; never on a member,
        // shared-album, explicit, own-preview or any other link, so neither the reporter nor the reported member can load it.
        if (item.Purpose == ReportEvidencePolicy.Purpose && variant != "case") return null;
        // D556 (#893): a photo sent to the team in a bot request likewise, only to staff working the request. PR 926 review: on
        // its own handoff link (checked against that request at delivery, MfaEvidenceAccess), and that link serves nothing else,
        // so it never opens ordinary case evidence.
        if ((item.Purpose == HandoffPhotoPolicy.Purpose) != (variant == "handoff")) return null;
        // D525 (Q208): a voice clip only on a voice link (approved, for members who may see it), its owner's own link, or a
        // staff review, case or appeal link; never on a photo link. No photo is ever served on a voice link.
        if (item.Purpose == VoiceIntroPolicy.Purpose ? variant is not ("voice" or "voice-own" or "review" or "case" or "appeal") : variant is "voice" or "voice-own") return null;
        var allowed = variant switch
        {
            // D423 (PR 606/607 review): the recipient's explicit chat photo, checked again on every request (below).
            "explicit" => item is { Status: MediaStatus.Passed, RemovedAt: null, ContentRating: ContentRating.Explicit },
            "verification" => item is { RemovedAt: null, Status: MediaStatus.Uncertain or MediaStatus.Passed or MediaStatus.Rejected } && item.ObjectKey?.StartsWith("verification/") == true,
            "member" => item is { Status: MediaStatus.Passed, RemovedAt: null },
            "inspection" => MediaPolicy.ProfileInspectable(item),
            "case" or "handoff" => MediaPolicy.CaseReviewable(item),
            "appeal" => item is { Status: MediaStatus.Rejected, RemovedAt: null, RejectedRetainUntil: not null } && item.RejectedRetainUntil > DateTimeOffset.UtcNow,
            // #231: the owner's own rejected photo while it can be appealed (the link is only issued to the owner).
            "own" => MediaPolicy.OwnerPreview(item, DateTimeOffset.UtcNow),
            // D525: the member hears their own clip while it is checked, after it is approved, and while a refusal can be appealed.
            "voice" => item is { Status: MediaStatus.Passed, RemovedAt: null },
            "voice-own" => item is { RemovedAt: null, Status: MediaStatus.Uncertain or MediaStatus.Passed }
                || item is { Status: MediaStatus.Rejected, RemovedAt: null, RejectedRetainUntil: { } until } && until > DateTimeOffset.UtcNow,
            _ => item is { Status: MediaStatus.Uncertain, RemovedAt: null },
        };
        if (allowed && variant == "explicit") allowed = await Swoovr.Api.Connections.ExplicitChat.ServableAsync(db, item, cancellationToken);
        if (!allowed || Store is null || item.ObjectKey is null || item.ObjectKey.StartsWith("evidence/")) return null;
        return await Store.GetAsync(item.ObjectKey, cancellationToken);
    }
}

/// <summary>Screens new uploads at once and sweeps due pending ones every 30 seconds, each in its own scope.</summary>
public sealed class MediaScreeningWorker(IServiceScopeFactory scopes, MediaQueue queue, TimeProvider clock, ILogger<MediaScreeningWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sweep = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                try { if (await queue.Reader.WaitToReadAsync(wait.Token)) while (queue.Reader.TryRead(out var id)) await OneAsync(id, stoppingToken); }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
                if (clock.GetUtcNow() - sweep < TimeSpan.FromSeconds(30)) continue;
                sweep = clock.GetUtcNow();
                List<Guid> due;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                    // Only photos the attempt can act on: an inactive account's pending photo is skipped by ScreenAsync without
                    // moving its due time, so taking it here would let 20 of them starve every other retry.
                    due = await db.MediaItems.ScreenablePending(db)
                        .Where(i => i.NextScreenAt <= sweep)
                        .OrderBy(i => i.NextScreenAt).Select(i => i.Id).Take(20)
                        .ToListAsync(stoppingToken);
                }
                foreach (var id in due) await OneAsync(id, stoppingToken);
                await using (var recovery = scopes.CreateAsyncScope())
                {
                    var pipeline = recovery.ServiceProvider.GetRequiredService<MediaPipeline>();
                    await pipeline.RecoverBlockedSweepAsync(clock.GetUtcNow(), stoppingToken);
                    await pipeline.SweepAsync(clock.GetUtcNow(), stoppingToken, deferredOnly: true);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(exception, "Media screening sweep failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task OneAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        try { await scope.ServiceProvider.GetRequiredService<MediaPipeline>().ScreenAsync(id, clock.GetUtcNow(), cancellationToken); }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            log.LogError(exception, "Media {Id}: screening attempt failed; it stays pending.", id);
        }
    }
}

/// <summary>
/// Which pending photos the screening worker acts on: an Active account's, or one whose object is already sealed (it is
/// blocked regardless of the account). Others are paused on purpose while the account is locked, suspended or being
/// deleted. The worker sweep and the image processing status share this rule, so paused photos never count as a backlog.
/// </summary>
public static class MediaScreeningQueries
{
    public static IQueryable<MediaItem> Pending(this IQueryable<MediaItem> items) => items.Where(i => i.Status == MediaStatus.Pending && i.RemovedAt == null);
    public static IQueryable<MediaItem> ScreenablePending(this IQueryable<MediaItem> items, SwoovrDbContext db) => items.Pending()
        .Where(i => db.Accounts.Any(a => a.Id == i.AccountId && a.Status == AccountStatus.Active) || i.ObjectKey != null && i.ObjectKey.StartsWith("evidence/"));
}

public static class MediaSetup
{
    /// <summary>Registers the store, the screener, the pipeline and (with a database) the worker. Throws on settings refused outside Development.</summary>
    public static IServiceCollection AddSwoovrMedia(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, bool persistence)
    {
        var development = environment.IsDevelopment();
        if (!string.IsNullOrWhiteSpace(configuration["Media:Publication:BarrierDirectory"]))
        {
            if (!development) throw new InvalidOperationException("Media publication barriers are Development only.");
            if (configuration["Media:Publication:BarrierStage"] is { } stage && stage is not ("before-lease" or "after-read"))
                throw new InvalidOperationException("Unknown media publication barrier stage.");
        }
        if (configuration["Media:Preservation:Fault"] is { Length: > 0 } pause)
        {
            if (!development) throw new InvalidOperationException("Media preservation interruption hooks are Development only.");
            if (pause is not ("blocked-save" or "hold-create" or "object-sealed" or "capture-complete" or "capture-error")) throw new InvalidOperationException("Unknown media preservation interruption stage.");
        }
        var simulate = configuration["Media:Screening:Simulate"];
        var simulated = MediaScreeningPolicy.Simulated(simulate);
        if (simulated is not null && !development) throw new InvalidOperationException("Media:Screening:Simulate is for Development only.");
        var requireKnown = configuration.GetValue("Media:Screening:RequireKnownContentCheck", true);
        if (!requireKnown && !development) throw new InvalidOperationException("Media:Screening:RequireKnownContentCheck may be false in Development only.");
        var r2 = new R2Options(configuration["Media:R2:Endpoint"], configuration["Media:R2:Bucket"], configuration["Media:R2:AccessKeyId"], configuration["Media:R2:SecretAccessKey"]);
        var choice = configuration["Media:Store"] ?? (r2.Configured ? "r2" : development ? "local" : "none");
        var configured = false;
        if (choice == "r2" && r2.Configured)
        {
            services.AddSingleton(r2);
            services.AddHttpClient<IMediaStore, R2MediaStore>(http => http.Timeout = TimeSpan.FromSeconds(30));
            configured = true;
        }
        else if (choice == "local" && development)
        {
            var root = configuration["Media:Local:Path"] is { Length: > 0 } path ? path : Path.Combine(environment.ContentRootPath, ".local", "media");
            services.AddSingleton<IMediaStore>(new LocalMediaStore(root));
            configured = true;
        }
        services.AddSingleton(new MediaSettings(requireKnown, simulated is null ? null : simulate, configured));
        services.AddSingleton<IPhotoProcessor, PhotoProcessor>();
        // D525 (Q208): the pinned ffmpeg in the API image (containers/Dockerfile), or a configured absolute path. Without one, voice
        // clips answer "unavailable"; nothing pretends to process them.
        services.AddSingleton<IAudioProcessor>(new FfmpegAudioProcessor(new AudioProcessorOptions(AudioProcessorOptions.Find(configuration["Media:Audio:FfmpegPath"]),
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Media:Audio:TimeLimitSeconds", 20), 5, 120)),
            Math.Clamp(configuration.GetValue("Media:Audio:MemoryLimitMb", 512), 64, 2048) * 1024L * 1024)));
        if (simulated is { } verdict) services.AddSingleton<IMediaScreening>(new SimulatedScreening(verdict));
        else
        {
            var baseUrl = configuration["Media:Screening:BaseUrl"];
            services.AddSingleton(new ScreeningOptions(string.IsNullOrWhiteSpace(baseUrl) ? null : new Uri(baseUrl.TrimEnd('/') + "/"), configuration["Media:Screening:ApiKey"]));
            services.AddHttpClient<IMediaScreening, ImageModerationScreening>(http => http.Timeout = TimeSpan.FromSeconds(150));
        }
        services.AddSingleton<MediaQueue>();
        services.AddSingleton<ImageProcessingHealth>();
        services.AddScoped<MediaLinks>();
        services.AddScoped<MediaPipeline>();
        if (persistence && configuration.GetValue("Media:Screening:Worker", true)) services.AddHostedService<MediaScreeningWorker>();
        return services;
    }
}
