using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Moderation;

/// <summary>
/// D499 (#86): images a reporter attaches to a report. Upload first, then report, like chat photos: each image goes through
/// the malware check, quarantine and screening as a private <see cref="MediaItem"/> with the report-evidence purpose, owned
/// by the reporter. The reporter only ever gets its id and state back (never a link); the report names up to three, and
/// staff see them on the case under the restricted case-view rules. Unused uploads are purged by the media sweep.
/// Q212 (D517): off unless `Reports:Attachments:Enabled`; HostingPolicy refuses it outside local and UAT until a Privacy
/// Notice that covers report images is in force. While off these routes answer 404 and a report naming images is refused.
/// </summary>
public static class ReportAttachmentEndpoints
{
    public const string Switch = "Reports:Attachments:Enabled";

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue(Switch, false);

    public static void Map(RouteGroupBuilder routes)
    {
        // Q212 (D517): while the switch is off the routes don't exist as far as members can tell.
        var api = routes.MapGroup("").AddEndpointFilter(async (context, next) =>
            Enabled(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()) ? await next(context) : Unknown());
        api.MapPost("/me/report-attachments", async (HttpRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            // Reporting stays open to a member with pending policy steps or a photo restriction: safety comes first. The daily
            // cap still applies.
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, policyExempt: true);
            if (denied is not null) return denied;
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Images can't be added right now.");
            if (!request.HasFormContentType) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Send the image as a file.");
            if (request.ContentLength > MediaPolicy.MaxUploadBytes + 64 * 1024)
                return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Images can be up to 10 MB.");
            var (db, me, now) = (accounts.Db!, current!.Account!.Id, clock.GetUtcNow());
            if (await UploadsTodayAsync(db, me, now, cancellationToken) >= ReportEvidencePolicy.PerDay) return DailyLimit();
            IFormCollection form;
            try { form = await request.ReadFormAsync(cancellationToken); }
            catch (Exception exception) when (exception is InvalidDataException or IOException or BadHttpRequestException)
            { return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That upload couldn't be read."); }
            if (form.Files.GetFile("file") is not { } file) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Choose an image.");
            if (file.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Images can be up to 10 MB.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, cancellationToken);
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            await using var mediaLease = await AccountLifecycleLease.AcquireMediaAsync(db, me, cancellationToken);
            // Checked again under the member's media authority, so parallel uploads can't pass the daily cap.
            if (await UploadsTodayAsync(db, me, now, cancellationToken) >= ReportEvidencePolicy.PerDay) return DailyLimit();
            var (item, error) = await pipeline.UploadAsync(me, buffer.ToArray(), null, now, cancellationToken, purpose: ReportEvidencePolicy.Purpose);
            return error switch
            {
                MediaUploadError.None => Results.Accepted($"/api/me/report-attachments/{item!.Id}", new ReportAttachmentView(item.Id, ReportEvidencePolicy.ReporterState(item))),
                MediaUploadError.TooBig => Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Images can be up to 10 MB."),
                MediaUploadError.UnsupportedType => Problem(StatusCodes.Status415UnsupportedMediaType, ProblemCodes.PhotoUnsupported, "Use a JPEG, PNG or WebP image."),
                MediaUploadError.Animated => Problem(StatusCodes.Status415UnsupportedMediaType, ProblemCodes.PhotoUnsupported, "Animated images can't be used."),
                MediaUploadError.TooSmall => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, $"Images need to be at least {MediaPolicy.MinSide} pixels on each side."),
                MediaUploadError.TooLarge => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That image has too many pixels."),
                MediaUploadError.Malware => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.PhotoRefused, "That file can't be used. Choose a different image."),
                MediaUploadError.ScanUnsupported => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.PhotoRefused, "That image couldn't be checked. Choose a different image."),
                MediaUploadError.ScanUnavailable => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PhotoCheckUnavailable, "Images can't be checked right now. Try again in a few minutes."),
                _ => Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That image couldn't be read."),
            };
        }).DisableAntiforgery();

        // The reporter's own upload: its state only (checking, ready or unusable), never the image.
        api.MapGet("/me/report-attachments/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, policyExempt: true);
            if (denied is not null) return denied;
            var me = current!.Account!.Id;
            var item = await accounts.Db!.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.AccountId == me && i.Purpose == ReportEvidencePolicy.Purpose, cancellationToken);
            return item is null ? Unknown() : Results.Ok(new ReportAttachmentView(item.Id, ReportEvidencePolicy.ReporterState(item)));
        });

        // Removing an image before the report is sent. Once a report names it, it is case evidence and stays.
        api.MapDelete("/me/report-attachments/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken, policyExempt: true);
            if (denied is not null) return denied;
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Images can't be changed right now.");
            return await RemoveUnlinkedAsync(accounts.Db!, pipeline, current!.Account!.Id, id, clock, cancellationToken) switch
            {
                RemoveOutcome.Removed => Results.NoContent(),
                RemoveOutcome.InReport => Problem(StatusCodes.Status409Conflict, ProblemCodes.ReportAttachmentInvalid, "That image is already part of a report, so it stays with it."),
                _ => Unknown(),
            };
        });
    }

    public enum RemoveOutcome { Removed, InReport, Unknown }

    /// <summary>
    /// The reporter removes one of their own report images before sending (PR 757 review). PR 855 review (D518): an image they
    /// read as unusable always answers "removed", whether a report already carries it (a blocked one stays as evidence), it was
    /// removed before, or it is removed now, so removing never tells a blocked image from any other refusal. It holds the reporter's lifecycle
    /// lease, the same one a report submission holds while it checks and links its images, from the linked check through the
    /// removal: a removal that overlaps a submission waits for it, then finds the image linked and refuses. Once a report
    /// names an image it is case evidence and stays.
    /// </summary>
    public static async Task<RemoveOutcome> RemoveUnlinkedAsync(SwoovrDbContext db, MediaPipeline pipeline, Guid me, Guid id, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
        var item = await db.MediaItems.SingleOrDefaultAsync(i => i.Id == id && i.AccountId == me && i.Purpose == ReportEvidencePolicy.Purpose, cancellationToken);
        if (item is null) return RemoveOutcome.Unknown;
        await db.Entry(item).ReloadAsync(cancellationToken);
        var unusable = ReportEvidencePolicy.ReporterState(item) == "unusable";
        var linked = await db.ReportAttachments.AnyAsync(a => a.MediaId == id, cancellationToken);
        if (unusable && (linked || item.RemovedAt is not null)) return RemoveOutcome.Removed;
        if (linked) return RemoveOutcome.InReport;
        await pipeline.RemoveAsync(item, me, clock.GetUtcNow(), cancellationToken);
        return RemoveOutcome.Removed;
    }

    public static Task<int> UploadsTodayAsync(SwoovrDbContext db, Guid me, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == ReportEvidencePolicy.Purpose && i.CreatedAt > now - ReportEvidencePolicy.Day, cancellationToken);

    private static IResult DailyLimit() =>
        Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.ReportAttachmentLimit, $"You can add up to {ReportEvidencePolicy.PerDay} report images a day. Your report can still be sent without them.");

    private static IResult Unknown() => Problem(StatusCodes.Status404NotFound, ProblemCodes.ReportAttachmentInvalid, "That image isn't available.");

    /// <summary>
    /// The images a new report names, checked while the reporter's lifecycle lease is held. Every id must be the reporter's own
    /// report image, not already part of another report, at most three and none repeated; anything else fails the report with
    /// the neutral refusal. Of those, the ones that may go with it (<see cref="ReportEvidencePolicy.Linkable"/>: checking, usable
    /// or blocked, kept, within 24 hours) are returned in the order given; the rest are silently left out (D518, Q213), so the
    /// response never tells a blocked image from any other one that couldn't be used.
    /// </summary>
    public static async Task<(List<MediaItem>? Items, IResult? Error)> ForReportAsync(SwoovrDbContext db, Guid reporter, IReadOnlyList<Guid>? ids, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (ids is null || ids.Count == 0) return ([], null);
        if (!ReportEvidencePolicy.ValidShape(ids)) return (null, Invalid());
        var found = await db.MediaItems.AsNoTracking().Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken);
        var used = (await db.ReportAttachments.AsNoTracking().Where(a => ids.Contains(a.MediaId)).Select(a => a.MediaId).ToListAsync(cancellationToken)).ToHashSet();
        if (found.Count != ids.Count || !found.All(i => ReportEvidencePolicy.Own(i, reporter))) return (null, Invalid());
        // PR 855 review: an image the reporter reads as unusable that a report already carries (a blocked one) is left out again,
        // never refused, so naming it twice reads exactly like naming a refused or removed one twice.
        if (found.Any(i => used.Contains(i.Id) && ReportEvidencePolicy.ReporterState(i) != "unusable")) return (null, Invalid());
        return (ids.Select(id => found.Single(i => i.Id == id)).Where(i => !used.Contains(i.Id) && ReportEvidencePolicy.Linkable(i, reporter, now)).ToList(), null);
    }

    internal static IResult Invalid() => Problem(StatusCodes.Status400BadRequest, ProblemCodes.ReportAttachmentInvalid,
        "One of the images can't be added. Remove it and try again, or send the report without it.");

    /// <summary>
    /// The report's attachment rows and the case evidence that keeps them (retention, holds and sealing follow it). A blocked image
    /// is linked like any other (staff read it as "withheld", D499, and never open it).
    /// </summary>
    public static void Link(SwoovrDbContext db, Evidence.EvidenceKeys keys, Report report, Guid caseId, IReadOnlyList<MediaItem> items, DateTimeOffset now, System.Text.Json.JsonSerializerOptions json)
    {
        if (items.Count == 0) return;
        for (var n = 0; n < items.Count; n++) db.ReportAttachments.Add(new ReportAttachment { MediaId = items[n].Id, ReportId = report.Id, Position = n, LinkedAt = now });
        // D518 (Q213): a blocked image is due for its known-content route at once, now on the reported member's case. The report
        // runs it after committing (MediaPipeline.RecoverBlockedAsync); this makes the recovery sweep pick it up if that's interrupted.
        foreach (var blocked in items.Where(i => i.Status == MediaStatus.Blocked))
        {
            var tracked = db.MediaItems.Local.FirstOrDefault(i => i.Id == blocked.Id) ?? db.MediaItems.Attach(blocked).Entity;
            tracked.NextPreservationAt = now;
        }
        // Q206 (D521): the images' record is sealed with the rest of the report's evidence.
        Evidence.ReportEvidence.SealReport(db, keys, caseId, report.Id, "report-attachments", System.Text.Json.JsonSerializer.Serialize(new
        {
            Attachments = items.Select((i, n) => new { Position = n + 1, Photo = i.Id, PhotoSha256 = Convert.ToHexStringLower(i.Sha256), i.Width, i.Height, i.CreatedAt }).ToList(),
        }, json), items.Select(i => i.Id).ToArray(), now);
    }

    /// <summary>Each report's attachments with their state now, for the staff case page.</summary>
    public static async Task<Dictionary<Guid, List<CaseReportAttachmentView>>> ForCaseAsync(SwoovrDbContext db, IReadOnlyCollection<Guid> reports, CancellationToken cancellationToken)
    {
        var rows = await (from a in db.ReportAttachments.AsNoTracking()
                          where reports.Contains(a.ReportId)
                          join m in db.MediaItems.AsNoTracking() on a.MediaId equals m.Id into media
                          from m in media.DefaultIfEmpty()
                          orderby a.Position
                          select new { a.ReportId, a.MediaId, a.Position, Item = m }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.ReportId).ToDictionary(g => g.Key, g => g.Select(r => new CaseReportAttachmentView(r.MediaId, r.Position + 1, ReportEvidencePolicy.StaffState(r.Item))).ToList());
    }
}
