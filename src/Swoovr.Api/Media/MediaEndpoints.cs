using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Media;

/// <summary>
/// Photos (D201, D203; policy §5, §6, §10). Members upload into quarantine and choose a main photo and per-mode photos;
/// others see approved photos only, through short-lived signed links made after the profile rules allowed the view.
/// Admins review uncertain photos (blurred by default, every view with a recorded purpose and in the sensitive-access
/// log). A blocked photo has no route at all for anyone.
/// </summary>
public static class MediaEndpoints
{
    public static void Map(WebApplication app)
    {
        PhotoReviewWorkflows.Map(app);
        ImageProcessingStatusEndpoints.Map(app);
        PhotoAlbumEndpoints.Map(app);
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/me/photos", async (HttpRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            // D325: a restriction that names photo uploads stops new profile photos.
            if (current!.Enforcement.NoPhotoUploads) return RestrictedProblem(current.Enforcement, "photos", "You can't add photos right now.");
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
            if (!request.HasFormContentType) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Send the photo as a file.");
            if (request.ContentLength > MediaPolicy.MaxUploadBytes + 64 * 1024)
                return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            if (await db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == null && i.CreatedAt > now - TimeSpan.FromHours(1), cancellationToken) >= MediaPolicy.UploadsPerHour)
                return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.UploadLimit, "You've uploaded a lot of photos in the last hour. Try again later.");
            if (await db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == null && i.RemovedAt == null && i.Status != MediaStatus.Removed, cancellationToken) >= MediaPolicy.MaxKept)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.PhotoLimit, $"You can keep up to {MediaPolicy.MaxKept} photos. Delete one first.");
            IFormCollection form;
            try { form = await request.ReadFormAsync(cancellationToken); }
            catch (Exception exception) when (exception is InvalidDataException or IOException or BadHttpRequestException)
            { return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That upload couldn't be read."); }
            if (form.Files.GetFile("file") is not { } file) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Choose a photo.");
            if (file.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            Guid? replaces = null;
            if (form.TryGetValue("replaces", out var value) && value.ToString() is { Length: > 0 } text)
            {
                if (!Guid.TryParse(text, out var id) || !await db.MediaItems.AnyAsync(i => i.Id == id && i.AccountId == me && i.Purpose == null && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly, cancellationToken))
                    return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't yours to replace.");
                replaces = id;
            }
            // #231: optionally straight into one of the member's private albums (never together with a replacement).
            Guid? album = null;
            if (form.TryGetValue("album", out var albumValue) && albumValue.ToString() is { Length: > 0 } albumText)
            {
                if (replaces is not null || !Guid.TryParse(albumText, out var albumId))
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidAlbum, "Choose one of your albums.");
                album = albumId;
            }
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, cancellationToken);
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            await using var libraryLease = await AccountLifecycleLease.AcquireMediaAsync(db, me, cancellationToken);
            // Recheck under the same media authority used by removal/placement; parallel uploads cannot exceed the library.
            if (await db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == null && i.RemovedAt == null && i.Status != MediaStatus.Removed, cancellationToken) >= MediaPolicy.MaxKept)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.PhotoLimit, $"You can keep up to {MediaPolicy.MaxKept} photos. Delete one first.");
            if (await db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == null && i.CreatedAt > now - TimeSpan.FromHours(1), cancellationToken) >= MediaPolicy.UploadsPerHour)
                return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.UploadLimit, "You've uploaded a lot of photos in the last hour. Try again later.");
            if (album is { } target)
            {
                if (!await db.PhotoAlbums.AnyAsync(a => a.Id == target && a.AccountId == me, cancellationToken))
                    return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownAlbum, "That album isn't available.");
                if (await db.PhotoAlbumItems.CountAsync(e => e.AlbumId == target, cancellationToken) >= PhotoAlbumPolicy.MaxPhotos)
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumFull, $"An album holds up to {PhotoAlbumPolicy.MaxPhotos} photos.");
            }
            var (item, error) = await pipeline.UploadAsync(me, buffer.ToArray(), replaces, now, cancellationToken, album: album);
            return error == MediaUploadError.None ? Results.Accepted($"/api/me/photos/{item!.Id}", View(item, [], null)) : UploadProblem(error);
        }).DisableAntiforgery();
        api.MapGet("/me/photos", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            return denied ?? Results.Ok(await OwnAsync(accounts.Db!, accounts.Services.GetRequiredService<MediaLinks>(), current!.Profile!.AccountId, clock.GetUtcNow(), cancellationToken));
        });
        api.MapDelete("/me/photos/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var me = current!.Profile!.AccountId;
            var item = await accounts.Db!.MediaItems.SingleOrDefaultAsync(i => i.Id == id && i.AccountId == me && i.Purpose == null && i.RemovedAt == null, cancellationToken);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't available.");
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
            await pipeline.RemoveAsync(item, me, clock.GetUtcNow(), cancellationToken);
            return Results.Ok(await OwnAsync(accounts.Db!, accounts.Services.GetRequiredService<MediaLinks>(), me, clock.GetUtcNow(), cancellationToken));
        });
        // D463 (#569): a caption for one of the member's own profile photos (not a chat photo or an adult album photo). Screened
        // like About me; contact details are refused. Shown only with the photo, to people who can already see it.
        api.MapPut("/me/photos/{id:guid}/caption", async (Guid id, PhotoCaptionUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var caption = PhotoCaptionPolicy.Clean(update.Caption);
            switch (PhotoCaptionPolicy.Check(caption))
            {
                case PictureTextError.None: break;
                case PictureTextError.ContactDetails:
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.ProfileTextContact, "Remove phone numbers, email addresses, links and handles, then try again.");
                default:
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile, $"Keep a caption to {PhotoCaptionPolicy.Max} characters on one line.");
            }
            var item = await db.MediaItems.SingleOrDefaultAsync(i => i.Id == id && i.AccountId == me && i.Purpose == null && i.RemovedAt == null && !i.AlbumOnly, cancellationToken);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't available.");
            if (item.Caption != caption)
            {
                item.CaptionRevision = caption is null ? null
                    : accounts.Services.GetRequiredService<Swoovr.Api.Moderation.TextHarmQueue>().Enqueue(me, TextHarmSource.PhotoCaption, item.Id, null, caption, now);
                item.Caption = caption;
                // The audit says the caption changed, never what it says.
                Audit.Record(db, now, me, "account", "photo.caption.updated", "media", item.Id.ToString(), caption is null ? "removed" : "set");
                await db.SaveChangesAsync(cancellationToken);
                await Swoovr.Api.Profiles.ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, cancellationToken);
            }
            return Results.Ok(await OwnAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), me, now, cancellationToken));
        });
        api.MapPut("/me/photos/placement", async (PhotoPlacementUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var modes = await db.ConnectionModes.Where(m => m.Available).Select(m => m.Id).ToListAsync(cancellationToken);
            var ids = update.MediaIds ?? [];
            if (update.Scope is null || !MediaPolicy.ValidScope(update.Scope, modes) || ids.Distinct().Count() != ids.Count)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidPlacement, "Choose one mode and distinct photos from your library.");
            await using var mediaLease = await AccountLifecycleLease.AcquireMediaAsync(db, me, cancellationToken);
            var max = MediaPolicy.ModeLimit(await Moderation.Entitlements.TierAsync(db, current.Profile!, now, cancellationToken));
            var stored = await db.MediaPlacements.Where(p => p.AccountId == me && p.Scope == update.Scope).Select(p => p.MediaId).ToListAsync(cancellationToken);
            if (!MediaPolicy.PlacementAllowed(ids, stored, max) || update.MainMediaId is { } main && !ids.Contains(main))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidPlacement, $"Choose up to {max} photos, including an optional main from that gallery. Existing excess photos can be reordered or removed.");
            var approved = await db.MediaItems.Where(i => ids.Contains(i.Id) && i.AccountId == me && i.Purpose == null && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly).Select(i => i.Id).ToListAsync(cancellationToken);
            if (approved.Count != ids.Count)
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.PhotoNotApproved, "Only your approved photos can be shown.");
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.MediaPlacements.Where(p => p.AccountId == me && p.Scope == update.Scope).ExecuteDeleteAsync(cancellationToken);
            db.MediaPlacements.AddRange(ids.Select((id, i) => new MediaPlacement { AccountId = me, Scope = update.Scope, Position = i, MediaId = id, IsMain = update.MainMediaId == id }));
            Audit.Record(db, now, me, "account", "media.placed", "connection-mode", update.Scope, $"photos:{ids.Count}");
            await db.SaveChangesAsync(cancellationToken);
            await Profiles.ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(await OwnAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), me, now, cancellationToken));
        });

        // The signed link itself is the permission (made only after the viewer's access was checked); no session needed,
        // so an <img> in the browser or the app can load it. Blocked items are never served, whatever the link says.
        app.MapGet("/api/media/{token}", async (string token, HttpContext context, IServiceProvider services, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (services.GetService<SwoovrDbContext>() is not { } db) return Results.NotFound();
            var links = services.GetRequiredService<MediaLinks>();
            if (links.Key is null || MediaPolicy.ReadLink(links.Key, token, clock.GetUtcNow()) is not var (id, variant)) return Results.NotFound();
            // D470 (#653): a shared-album link names the share item; the share's gate is checked again now, for every photo served.
            var item = variant == "share" ? await Connections.MessagingEndpoints.SharedPhotoAsync(db, id, cancellationToken) : await db.MediaItems.FindAsync([id], cancellationToken);
            if (item is null) return Results.NotFound();
            if (await MfaEvidenceAccess.CheckAsync(item.Id,item.AccountId,variant,context.User,services.GetRequiredService<AccountResolver>(),clock.GetUtcNow(),cancellationToken) is { } denied) return denied;
            if (await services.GetRequiredService<MediaPipeline>().ServeAsync(item, variant == "share" ? "member" : variant, cancellationToken) is not { } bytes) return Results.NotFound();
            context.Response.Headers.CacheControl = MfaEvidenceAccess.StaffVariant(variant) || variant is "explicit" or "share" ? "no-store" : "private, max-age=300";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            // D525: the stored type (a voice clip is audio/mp4); photos are image/jpeg as before.
            return Results.File(bytes, item.ContentType is "audio/mp4" ? "audio/mp4" : "image/jpeg", enableRangeProcessing: item.ContentType is "audio/mp4");
        });

        var admin = app.MapGroup("/api/admin/media").RequireAuthorization();
        admin.MapGet("/review", async (int? page, string? reason, string? kind, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            if (page is < 1 or > 100000 || reason?.Length > 64 || kind is not (null or "profile" or "attachment" or "voice" or "flagged")) return Problem(400, "invalid-review-filter", "Choose a valid review filter and page.");
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            var eligible = PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin));
            // D546 (issue 836): a published profile photo staff flagged as outdated or misleading waits here too (kind "flagged"),
            // still published until someone decides it.
            var flagged = db.MediaReviewFlags.Where(f => f.ResolvedAt == null).Select(f => f.MediaId);
            var query = eligible.Where(i => (i.Status == MediaStatus.Uncertain || i.Status == MediaStatus.Passed && flagged.Contains(i.Id)) && i.RemovedAt == null);
            // D525 (Q208): voice introductions wait here too, as kind "voice".
            if (kind is not null) query = kind == "attachment" ? query.Where(i => i.Purpose == "attachment") : kind == "voice" ? query.Where(i => i.Purpose == VoiceIntroPolicy.Purpose)
                : kind == "flagged" ? query.Where(i => i.Status == MediaStatus.Passed) : query.Where(i => i.Purpose == null);
            if (reason is not null) query = query.Where(i => i.Signals != null && i.Signals.Contains("\"reason\":\"" + reason + "\""));
            var p = page ?? 1; var total = await query.CountAsync(cancellationToken);
            var items = await query.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Skip((p - 1) * 25).Take(25).ToListAsync(cancellationToken);
            var pending = eligible.Where(i => i.Status == MediaStatus.Pending && i.RemovedAt == null);
            var since = now.AddDays(-30); var ids = eligible.Select(i => i.Id);
            var counts = await db.Set<MediaDecisionRecord>().Where(d => d.At >= since && ids.Contains(d.MediaId) && d.Decision != "escalate").GroupBy(d => d.Code).Select(g => new { Code = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Code, g => g.Count, cancellationToken);
            // #231: whether each photo went straight into an album it is still in, and whether its owner is ID Verified.
            var owners = items.Select(i => i.AccountId).Distinct().ToList();
            var verified = (await db.MemberProfiles.Where(m => owners.Contains(m.AccountId) && m.IdStatus == VerificationStatus.Verified && m.DobCheck == DobCheck.None && m.NameCheck == NameCheck.None).Select(m => m.AccountId).ToListAsync(cancellationToken)).ToHashSet();
            var itemIds = items.Select(i => i.Id).ToList();
            var flags = await db.MediaReviewFlags.Where(f => f.ResolvedAt == null && itemIds.Contains(f.MediaId)).ToDictionaryAsync(f => f.MediaId, f => f.Reason, cancellationToken);
            var inAlbums = (await db.PhotoAlbumItems.Where(e => itemIds.Contains(e.MediaId)).Select(e => new { e.AlbumId, e.MediaId }).ToListAsync(cancellationToken))
                .Select(e => (e.AlbumId, e.MediaId)).ToHashSet();
            // D423 (#546): a photo sent straight to chat has its own destination.
            string Destination(MediaItem i) => i.Purpose == AttachmentPolicy.Purpose ? "chat" : i.Purpose == VoiceIntroPolicy.Purpose ? "voice" : i.Purpose == PlacePhotoPolicy.Purpose ? "place" : i.AlbumId is { } home && inAlbums.Contains((home, i.Id)) ? "album" : "library";
            return Results.Ok(new MediaReviewQueue(items.Select(i => new MediaReviewItem(i.Id, i.AccountId, i.CreatedAt, SignalReason(i.Signals), Signals(i.Signals), i.Screener ?? "unknown", i.KnownContentChecked, i.Purpose,
                Destination(i), verified.Contains(i.AccountId), i.Status == MediaStatus.Passed ? flags.GetValueOrDefault(i.Id) : null)).ToList(),
                await pending.CountAsync(cancellationToken), await pending.CountAsync(i => i.CreatedAt < now.AddHours(-1), cancellationToken), MediaReviewReasons.All.Select(ReasonView).ToList(), counts, since, p, total, 25,
                await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, cancellationToken), PhotoReviewPolicy.NoticeVersion, PhotoReviewPolicy.Notice));
        });
        admin.MapPost("/{id:guid}/view", async (Guid id, MediaViewRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            if (await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, cancellationToken) is null) return PhotoReviewWorkflows.AckRequired();
            if (request.Purpose?.Trim() is not { Length: > 0 and <= MediaPolicy.PurposeMax } purpose)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PurposeRequired, "Say why you need to look at this photo.");
            // Only uncertain photos can be looked at; a blocked one reads as not found (procedure §4).
            // D546 (issue 836): or a published photo staff flagged for review.
            var item = await PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin)).SingleOrDefaultAsync(i => i.Id == id && i.RemovedAt == null
                && (i.Status == MediaStatus.Uncertain || i.Status == MediaStatus.Passed && db.MediaReviewFlags.Any(f => f.MediaId == i.Id && f.ResolvedAt == null)), cancellationToken);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't waiting for review.");
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, item.AccountId, cancellationToken);
            if (!await PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin)).AnyAsync(i => i.Id == id, cancellationToken))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't waiting for review.");
            now = clock.GetUtcNow();
            if (await StaffAccessEndpoints.ExcludedAsync(db, actor, [item.AccountId], cancellationToken)) return StaffAccessEndpoints.Conflict();
            if (await PhotoReviewWorkflows.ReviewLinkAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), actor, item.Id, "review", now, cancellationToken) is not { } link)
                return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photo links aren't configured.");
            db.MediaReviewViews.Add(new MediaReviewView { MediaId = item.Id, ActorAccountId = actor, Purpose = purpose, At = now });
            Audit.Record(db, now, actor, "account", "media.viewed", "media", item.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(link with { Kind = MediaReviewLink.KindOf(item.Purpose) });
        });
        // #41: a reported chat photo (issue 467: or a reported profile photo), for an admin working the case: only a photo the case's evidence names, never a blocked
        // one, with a recorded purpose (media_review_views, the audit and the sensitive-access log), conflict rules applied.
        admin.MapPost("/{id:guid}/case-view", async (Guid id, MediaCaseViewRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminOnlyAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            if (request.Purpose?.Trim() is not { Length: > 0 and <= MediaPolicy.PurposeMax } purpose || request.CaseId is not { } caseId)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PurposeRequired, "Say which case and why you need to look at this photo.");
            await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
            // Q206 (D521): sealed rows name their media in media_ids; legacy plain rows are still searched.
            var named = await db.CaseEvidence.AnyAsync(e => e.CaseId == caseId && e.MediaIds != null && e.MediaIds.Contains(id), cancellationToken)
                || (await db.CaseEvidence.Where(e => e.CaseId == caseId && e.Snapshot != null).Select(e => e.Snapshot!).ToListAsync(cancellationToken)).Any(s => s.Contains(id.ToString()));
            // Issue 467 (Codex, PR 471): a profile photo (no purpose) only when this case holds a photo report naming exactly it.
            var reportedProfilePhoto = named && await db.Reports.AnyAsync(r => r.CaseId == caseId && r.SubjectType == ReportSubject.Photo && r.SubjectRef == id.ToString(), cancellationToken)
                // Issue 840 (D537): or a profile photo an impersonation report on this case pointed to (its sealed claimed-photos reference names it).
                || named && await db.CaseEvidence.AnyAsync(e => e.CaseId == caseId && e.Kind == Swoovr.Api.Moderation.ImpersonationReports.EvidenceKind && e.MediaIds != null && e.MediaIds.Contains(id), cancellationToken);
            // D525 (Q208): a voice introduction only when this case holds a voice report naming exactly it.
            var reportedVoice = named && await db.Reports.AnyAsync(r => r.CaseId == caseId && r.SubjectType == ReportSubject.Voice && r.SubjectRef == id.ToString(), cancellationToken);
            // D499 (#86): a reporter's image only on the case its report belongs to (the evidence names it and the link row agrees).
            var reportImage = named && await db.ReportAttachments.AnyAsync(a => a.MediaId == id && db.Reports.Any(r => r.Id == a.ReportId && r.CaseId == caseId), cancellationToken);
            var item = named ? await db.MediaItems.SingleOrDefaultAsync(i => i.Id == id && (i.Purpose == AttachmentPolicy.Purpose || reportedProfilePhoto && i.Purpose == null
                || reportImage && i.Purpose == ReportEvidencePolicy.Purpose || reportedVoice && i.Purpose == VoiceIntroPolicy.Purpose) && i.ObjectKey != null, cancellationToken) : null;
            if (item is null || !MediaPolicy.CaseReviewable(item)) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't part of this case's evidence.");
            if (await StaffAccessEndpoints.ExcludedAsync(db, actor, await Retention.SafetyRetention.CaseAccountsAsync(db, caseId, cancellationToken), cancellationToken)) return StaffAccessEndpoints.Conflict();
            if (accounts.Services.GetRequiredService<MediaLinks>().For(item.Id, "case", now) is not { } link)
                return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photo links aren't configured.");
            db.MediaReviewViews.Add(new MediaReviewView { MediaId = item.Id, ActorAccountId = actor, Purpose = purpose, At = now });
            Audit.Record(db, now, actor, "account", "media.viewed", "media", item.Id.ToString(), "case");
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new MediaReviewLink(item.Id, link, now + MediaPolicy.LinkLifetime, MediaReviewLink.KindOf(item.Purpose)));
        });
        admin.MapPost("/{id:guid}/decision", async (Guid id, MediaDecision request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var (db, now, actor) = (accounts.Db!, clock.GetUtcNow(), current!.Account!.Id);
            if (await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, cancellationToken) is null) return PhotoReviewWorkflows.AckRequired();
            var review=MediaReviewReasons.Create(request.Decision,request.ReasonCode,request.Reason);
            if(review is null)return Problem(StatusCodes.Status400BadRequest,ProblemCodes.InvalidDecision,"Choose a matching reason. Other rejection needs notes; approval notes are not supported.");
            // Uncertain photos are decided here; an approved photo can still be taken down (reject) or escalated.
            var item = await PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin)).SingleOrDefaultAsync(i => i.Id == id && i.RemovedAt == null
                && (i.Status == MediaStatus.Uncertain || i.Status == MediaStatus.Passed && (request.Decision != "approve" || db.MediaReviewFlags.Any(f => f.MediaId == i.Id && f.ResolvedAt == null))), cancellationToken);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't waiting for a decision.");
            if (await StaffAccessEndpoints.ExcludedAsync(db, actor, [item.AccountId], cancellationToken)) return StaffAccessEndpoints.Conflict();
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, item.AccountId, cancellationToken);
            if (!await PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin)).AnyAsync(i => i.Id == id, cancellationToken))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't waiting for a decision.");
            now = clock.GetUtcNow();
            if (await PhotoReviewWorkflows.AckUntilAsync(db, actor, now, cancellationToken) is null) return PhotoReviewWorkflows.AckRequired();
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
            // D546 (issue 836): keeping a flagged, published photo closes the flag and changes nothing else; the member isn't told.
            if (request.Decision == "approve" && item.Status == MediaStatus.Passed)
            {
                if (!await db.MediaReviewFlags.AnyAsync(f => f.MediaId == item.Id && f.ResolvedAt == null, cancellationToken) || review.Code is "APPROVED_ALBUM_EXPLICIT" or "APPROVED_CHAT_EXPLICIT")
                    return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo isn't waiting for a decision.");
                await Swoovr.Api.Verification.PhotoReverificationEndpoints.ResolveFlagsAsync(db, item.Id, "kept", actor, now, cancellationToken);
                Audit.Record(db, now, actor, "account", "media.flag-kept", "media", item.Id.ToString(), review.Code);
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(new { item.Id, state = "approved" });
            }
            // #231 (owner, 6 November 2026; supersedes D178): an adult photo may be approved for private albums only, when it was
            // uploaded into an album it is still in and its owner is ID Verified. It is marked before it passes, so it is never
            // visible as an ordinary library photo.
            var albumApproval = review.Code == "APPROVED_ALBUM_EXPLICIT";
            if (albumApproval)
            {
                var owner = await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == item.AccountId, cancellationToken);
                var inAlbum = item.AlbumId is { } home && await db.PhotoAlbumItems.AnyAsync(e => e.AlbumId == home && e.MediaId == item.Id, cancellationToken);
                if (owner is null || !inAlbum || item.Status != MediaStatus.Uncertain || !ExplicitMediaPolicy.AlbumApprovalAllowed(item, owner))
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumApprovalNotAllowed,
                        "Only a photo uploaded into a private album by an ID Verified member can be approved for albums only.");
                await db.MediaItems.Where(i => i.Id == item.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AlbumOnly, true).SetProperty(i => i.ContentRating, ContentRating.Explicit), cancellationToken);
            }
            // D423 (#546): an adult photo sent straight to chat, from an ID Verified sender, is rated explicit before it passes; it
            // then reaches the recipient only if they may receive it now (MessagingEndpoints.AttachmentChangedAsync).
            var chatExplicit = review.Code == "APPROVED_CHAT_EXPLICIT";
            if (chatExplicit)
            {
                var sender = await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == item.AccountId, cancellationToken);
                if (item.Purpose != AttachmentPolicy.Purpose || item.Status != MediaStatus.Uncertain || sender is null || !ExplicitMediaPolicy.Allowed(sender))
                    return Problem(StatusCodes.Status409Conflict, ProblemCodes.AlbumApprovalNotAllowed,
                        "Only a chat photo from an ID Verified member can be approved as adult content.");
                await db.MediaItems.Where(i => i.Id == item.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ContentRating, ContentRating.Explicit), cancellationToken);
            }
            var applied = request.Decision switch
            {
                "approve" => await pipeline.PassAsync(item, actor, now, cancellationToken,review),
                "reject" => await pipeline.RejectAsync(item, actor, review.Notes, now, cancellationToken,review),
                _ => await pipeline.BlockAsync(item, actor, "escalated-by-reviewer", now, cancellationToken,review),
            };
            if (!applied && chatExplicit)
                await db.MediaItems.Where(i => i.Id == item.Id && i.Status != MediaStatus.Passed).ExecuteUpdateAsync(u => u.SetProperty(i => i.ContentRating, ContentRating.Standard), cancellationToken);
            if (!applied && albumApproval)
                await db.MediaItems.Where(i => i.Id == item.Id && i.Status != MediaStatus.Passed).ExecuteUpdateAsync(u => u.SetProperty(i => i.AlbumOnly, false).SetProperty(i => i.ContentRating, ContentRating.Standard), cancellationToken);
            if (!applied) return Problem(StatusCodes.Status409Conflict, ProblemCodes.UnknownPhoto, "That photo isn't waiting for a decision.");
            // D546 (issue 836): a decision on a flagged photo closes its flag.
            if (request.Decision != "approve")
            {
                await Swoovr.Api.Verification.PhotoReverificationEndpoints.ResolveFlagsAsync(db, item.Id, request.Decision == "reject" ? "removed" : "escalated", actor, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
            return Results.Ok(new { item.Id, state = request.Decision switch { "approve" => "approved", "reject" => "rejected", _ => "escalated" } });
        });
    }

    private static async Task<(CurrentAccount? Current, IResult? Denied)> AdminOnlyAsync(ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken)
    {
        var current = await accounts.ResolveAsync(user, cancellationToken);
        if (current is null) return (null, Results.Unauthorized());
        if (current.Account is null) return (null, Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PersistenceUnavailable, "Accounts are not available."));
        return current.Allows(AccountRole.Admin) ? (current, null) : (null, Results.Forbid());
    }

    private static MediaReviewReasonView ReasonView(MediaReviewReasonDefinition reason)=>new(reason.Code,reason.Decision,reason.Code switch
    {
        "APPROVED_STANDARD"=>"Meets current photo rules","APPROVED_NON_EXPLICIT"=>"Non-explicit image permitted by current rules",
        "APPROVED_AFTER_REVIEW"=>"Acceptable after manual review","APPROVED_ALBUM_EXPLICIT"=>"Adult content — private albums only (ID Verified owner, album upload)","APPROVED_CHAT_EXPLICIT"=>"Adult content — chat, delivered only to a recipient who accepts it (ID Verified sender)","APPROVED_FALSE_POSITIVE"=>"Automated flag cleared after review",
        "REJECT_EXPLICIT_NO_ID"=>"Explicit content not allowed without ID verification","REJECT_EXPLICIT_BETA"=>"Explicit content not allowed here","REJECT_MISLEADING"=>"Misleading: may not show the member as they are","REJECT_IMPERSONATION"=>"Impersonation or unauthorised image use",
        "REJECT_PRIVACY"=>"Prohibited personal or location information","REJECT_VIOLENCE"=>"Graphic violence or disturbing content",
        "REJECT_HATE"=>"Hate or prohibited extremist imagery","REJECT_SPAM"=>"Spam or prohibited promotion","REJECT_IMAGE_QUALITY"=>"Technical or image-quality requirements",
        "REJECT_OTHER"=>"Other violation — notes required","ESCALATE_CHILD_SAFETY"=>"Child-safety concern — specialist review",
        "ESCALATE_NON_CONSENSUAL"=>"Possible non-consensual image abuse — specialist review","ESCALATE_OTHER"=>"Uncertain serious concern — specialist review",
        "LEGACY_APPROVE"=>"Uncategorised legacy-client approval","LEGACY_REJECT"=>"Uncategorised legacy-client rejection","LEGACY_ESCALATE"=>"Uncategorised legacy-client escalation",
        _=>reason.Code,
    },reason.RequiresNotes,reason.Selectable);

    private static string SignalReason(string? signals) => Read(signals, "reason") ?? "unknown";

    private static IReadOnlyList<string> Signals(string? signals)
    {
        if (signals is null) return [];
        using var document = System.Text.Json.JsonDocument.Parse(signals);
        var list = new List<string>();
        if (document.RootElement.TryGetProperty("detections", out var detections))
            foreach (var d in detections.EnumerateArray()) list.Add($"{d.GetProperty("label").GetString()} {d.GetProperty("score").GetDouble():0.00}");
        if (document.RootElement.TryGetProperty("nsfw", out var nsfw) && nsfw.ValueKind == System.Text.Json.JsonValueKind.True) list.Add("NSFW threshold met");
        return list;
    }

    private static string? Read(string? json, string name)
    {
        if (json is null) return null;
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>The refusal for a failed photo upload, the same for a member's own photo and an Admin's bot photo (issue 763).</summary>
    public static IResult UploadProblem(MediaUploadError error) => error switch
    {
        MediaUploadError.TooBig => Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB."),
        MediaUploadError.UnsupportedType => Problem(StatusCodes.Status415UnsupportedMediaType, ProblemCodes.PhotoUnsupported, "Use a JPEG, PNG or WebP photo."),
        MediaUploadError.Animated => Problem(StatusCodes.Status415UnsupportedMediaType, ProblemCodes.PhotoUnsupported, "Animated images can't be used."),
        MediaUploadError.TooSmall => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, $"Photos need to be at least {MediaPolicy.MinSide} pixels on each side."),
        MediaUploadError.TooLarge => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That photo has too many pixels."),
        MediaUploadError.Malware => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.PhotoRefused, "That file can't be used. Choose a different photo."),
        MediaUploadError.ScanUnsupported => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.PhotoRefused, "That photo couldn't be checked. Choose a different photo."),
        MediaUploadError.ScanUnavailable => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PhotoCheckUnavailable, "Photos can't be checked right now. Try again in a few minutes."),
        _ => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That photo couldn't be read."),
    };

    private static MyPhotoView View(MediaItem item, IReadOnlyList<string> scopes, string? link, string? preview = null) =>
        new(item.Id, MediaPolicy.MemberState(item.Status), item.Status == MediaStatus.Passed ? link : null, item.CreatedAt, scopes, item.ReplacesId,
            item.AlbumOnly, item.AlbumId, preview, item.Caption);

    public static async Task<MyPhotosView> OwnAsync(SwoovrDbContext db, MediaLinks links, Guid me, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var items = await db.MediaItems.Where(i => i.AccountId == me && i.Purpose == null && i.RemovedAt == null && i.Status != MediaStatus.Removed).OrderByDescending(i => i.CreatedAt).ToListAsync(cancellationToken);
        var places = await db.MediaPlacements.Where(p => p.AccountId == me).OrderBy(p => p.Position).ToListAsync(cancellationToken);
        var modes = places.Where(p => p.Scope != MediaPolicy.Main).GroupBy(p => p.Scope)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(p => p.MediaId).ToList());
        var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == me, cancellationToken);
        var tier = await Moderation.Entitlements.TierAsync(db, profile, now, cancellationToken);
        var mains = places.Where(p => p.Scope != MediaPolicy.Main && p.IsMain).GroupBy(p => p.Scope).ToDictionary(g => g.Key, g => g.First().MediaId);
        // #231: private albums, in creation order; entries in their own order.
        var albums = await db.PhotoAlbums.Where(a => a.AccountId == me).OrderBy(a => a.CreatedAt).ToListAsync(cancellationToken);
        var albumIds = albums.Select(a => a.Id).ToList();
        var entries = await db.PhotoAlbumItems.Where(e => albumIds.Contains(e.AlbumId)).OrderBy(e => e.Position).ToListAsync(cancellationToken);
        var albumModes = await db.PhotoAlbumModes.Where(m => albumIds.Contains(m.AlbumId)).ToListAsync(cancellationToken);
        // Issue 431 (D389): "contains explicit" is worked out here from the live photos, so deleting the last explicit one clears it at once.
        var explicitIds = (await db.MediaItems.Where(i => i.AccountId == me && i.ContentRating == ContentRating.Explicit && i.RemovedAt == null && i.Status == MediaStatus.Passed)
            .Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();
        // D470 (#653): who each album is shared with now (shares not stopped, in chats still open to both).
        var shares = await (from s in db.AlbumShares
                            where albumIds.Contains(s.AlbumId) && s.OwnerAccountId == me && s.StoppedAt == null
                            join p in db.MemberProfiles on s.RecipientAccountId equals p.AccountId
                            orderby s.CreatedAt
                            select new { s.Id, s.AlbumId, s.CreatedAt, s.ConversationId, p.DisplayName }).ToListAsync(cancellationToken);
        var albumViews = albums.Select(a => new PhotoAlbumView(a.Id, a.Name, entries.Where(e => e.AlbumId == a.Id).Select(e => e.MediaId).ToList(),
            albumModes.Where(m => m.AlbumId == a.Id).Select(m => m.ModeId).Order().ToList(), a.CreatedAt,
            entries.Any(e => e.AlbumId == a.Id && explicitIds.Contains(e.MediaId)),
            shares.Where(s => s.AlbumId == a.Id).Select(s => new AlbumShareView(s.Id, s.DisplayName ?? "A member", s.CreatedAt, s.ConversationId)).ToList())).ToList();
        // #231: the owner's own not-approved photo, while it can still be appealed, through an owner-only link (never a blocked one).
        string? Preview(MediaItem i) => MediaPolicy.OwnerPreview(i, now) ? links.For(i.Id, "own", now) : null;
        return new(items.Select(i => View(i, places.Where(p => p.MediaId == i.Id && p.Scope != MediaPolicy.Main).Select(p => p.Scope).ToList(), links.For(i.Id, "member", now), Preview(i))).ToList(),
            null, modes, MediaPolicy.ModeLimit(tier), MediaPolicy.MaxKept, mains, Wire(tier), albumViews, PhotoAlbumPolicy.MaxAlbums, PhotoAlbumPolicy.MaxPhotos,
            ExplicitMediaPolicy.Allowed(profile));
    }

    /// <summary>
    /// Approved photos of people the viewer is already allowed to see: each account's main photo and its photos for the
    /// given modes. Placements only ever point at approved photos, and the status is checked again here.
    /// </summary>
    public static async Task<(Dictionary<(Guid, string), PhotoView> Main, Dictionary<(Guid, string), List<PhotoView>> Modes)> PhotosAsync(SwoovrDbContext db, MediaLinks links,
        IReadOnlyCollection<Guid> accounts, IReadOnlyCollection<string> modes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = await (from p in db.MediaPlacements join i in db.MediaItems on p.MediaId equals i.Id
                          where accounts.Contains(p.AccountId) && modes.Contains(p.Scope)
                                && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly
                          orderby p.Position select new { p.AccountId, p.Scope, p.MediaId, p.IsMain, p.Position, i.CreatedAt, i.Caption }).ToListAsync(cancellationToken);
        var limits = await LimitsAsync(db, accounts, now, cancellationToken);
        var visible = rows.GroupBy(r => (r.AccountId, r.Scope)).SelectMany(g => g.Take(limits.GetValueOrDefault(g.Key.AccountId, MediaPolicy.ModeLimit(PlanTier.Free)))).ToList();
        // Issue 475 (D399): the upload time travels with the photo. D424 (#530): a public photo matched by a Photo Verified
        // approval carries that date (matches exist only while the badge stands; a changed photo never has one).
        var ids = visible.Select(r => r.MediaId).Distinct().ToList();
        // PR 608/610 review: only while the account's Photo Verified from the photo check still stands (never after a revoke).
        // D469 (#656): and only before its 12-month end, even if the retention run hasn't recorded the expiry yet
        // (PhotoVerificationPolicy.Current, inlined for the query).
        var verified = await (from m in db.PhotoVerificationMatches join p in db.MemberProfiles on m.AccountId equals p.AccountId
                              where ids.Contains(m.MediaId) && p.PhotoStatus == VerificationStatus.Verified && !p.PhotoManual
                                    && (p.PhotoVerifiedUntil == null || p.PhotoVerifiedUntil > now)
                              select new { m.MediaId, m.VerifiedAt }).ToDictionaryAsync(m => m.MediaId, m => m.VerifiedAt, cancellationToken);
        // D546 (issue 836): other members get how long ago as a band, never the date.
        PhotoView? View(Guid id, DateTimeOffset uploaded, string? caption) => links.For(id, "member", now) is { } link
            ? new PhotoView(id, link, uploaded, null, caption, verified.TryGetValue(id, out var at) ? PhotoReverificationPolicy.Band(at, now) : null) : null;
        var main = visible.Where(r => r.IsMain).GroupBy(r => (r.AccountId, r.Scope))
            .Select(g => (g.Key, Photo: View(g.First().MediaId, g.First().CreatedAt, g.First().Caption))).Where(r => r.Photo is not null).ToDictionary(r => r.Key, r => r.Photo!);
        var perMode = visible.GroupBy(r => (r.AccountId, r.Scope)).ToDictionary(g => g.Key, g => g.Select(r => View(r.MediaId, r.CreatedAt, r.Caption)).OfType<PhotoView>().ToList());
        return (main, perMode);
    }

    /// <summary>Tier limits are resolved once per batch from the existing entitlement policy, including founder rights.</summary>
    public static async Task<Dictionary<Guid, int>> LimitsAsync(SwoovrDbContext db, IReadOnlyCollection<Guid> accounts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var profiles = await db.MemberProfiles.Where(p => accounts.Contains(p.AccountId)).ToListAsync(cancellationToken);
        var grants = await db.Entitlements.Where(e => accounts.Contains(e.AccountId) && e.RevokedAt == null).ToListAsync(cancellationToken);
        return profiles.ToDictionary(p => p.AccountId, p => MediaPolicy.ModeLimit(EntitlementPolicy.Effective(grants.Where(e => e.AccountId == p.AccountId), p.FoundingMember, p.FounderEntitlementFrom, now)));
    }
}
