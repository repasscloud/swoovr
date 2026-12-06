using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Verification;

/// <summary>
/// D546 (issue 836): Photo Verified reverification and staff review of outdated or misleading photos.
/// <list type="bullet">
/// <item>Staff (Support or Admin) ask a member whose Photo Verified is current to verify again, from the account page or a
/// photo or impersonation case. The member gets a private notice, 14 days (DEFAULT) and one appeal. Verifying again with
/// the existing flow (D424) closes it; when the grace period ends with neither, the daily retention run ends the badge.
/// Behind <see cref="Switch"/> (Privacy Notice 0.27, Q229).</item>
/// <item>Staff send a published profile photo to the existing photo review queue as possibly outdated or misleading. It stays
/// published while it waits; the reviewer keeps it or takes it down with the ordinary decisions, notices and appeals.</item>
/// </list>
/// Every staff action is audited (ids and codes only). Nobody else is told anything; others only stop seeing the badge.
/// </summary>
public static class PhotoReverificationEndpoints
{
    public const string Switch = "Verification:PhotoVerified:Reverification:Enabled";
    private const string RequestedKey = "photo-reverify:", AppealKey = "photo-reverify-appeal:", EndedKey = "photo-reverify-ended:";

    public static bool Enabled(IConfiguration configuration) =>
        configuration.GetValue(PhotoVerificationEndpoints.Switch, false) && configuration.GetValue(Switch, false);

    /// <summary>The notification centre line for a reverification notice (kind PhotoVerified), by its dedupe key; null otherwise.</summary>
    public static string? NotificationTitle(string? dedupe) => dedupe switch
    {
        { } d when d.StartsWith(RequestedKey, StringComparison.Ordinal) => "Swoovr has asked you to verify your photos again. Open Verification to see what to do.",
        { } d when d.StartsWith(AppealKey, StringComparison.Ordinal) => "There is an update to your appeal about Photo Verified. Open Verification to see it.",
        { } d when d.StartsWith(EndedKey, StringComparison.Ordinal) => "Your Photo Verified badge has ended. Open Verification to see why and verify again.",
        _ => null,
    };

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization();

        admin.MapPost("/accounts/{id:guid}/photo-reverification", async (Guid id, PhotoReverificationRequestBody body, ClaimsPrincipal user, AccountResolver accounts,
            IConfiguration configuration, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            if (!Enabled(configuration)) return Unavailable();
            if (body.ReasonCode is not { } reason || !PhotoReverificationPolicy.Reasons.ContainsKey(reason))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose a reason.");
            var (db, actor) = (accounts.Db!, current!.Account!.Id);
            if (id == actor || await StaffAccessEndpoints.ExcludedAsync(db, actor, [id], token)) return StaffAccessEndpoints.Conflict();
            if (body.CaseId is { } caseId)
            {
                // From a case: only the case's own subject, a case with a photo or impersonation report, in a queue this staff
                // member may work.
                var item = await db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId, token);
                var impersonation = ReportPolicy.ImpersonationCategories.ToList();
                if (item is null || item.SubjectAccountId != id || item.Queue == CaseQueue.Admin && !current.Allows(AccountRole.Admin)
                    || !await db.Reports.AnyAsync(r => r.CaseId == caseId && (r.SubjectType == ReportSubject.Photo || impersonation.Contains(r.CategoryId)), token))
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "That case isn't a photo or impersonation report about this member.");
            }
            await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, id, token);
            var now = clock.GetUtcNow();
            var profile = await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == id, token);
            if (profile is null) return Results.NotFound();
            // Like appeals and the review queue: only admins act on staff-affiliated members.
            if (profile.Employee && !current.Allows(AccountRole.Admin)) return Results.Forbid();
            if (profile.Bot || !PhotoVerificationPolicy.Current(profile, now))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This member isn't Photo Verified.");
            if (await db.PhotoReverificationRequests.AnyAsync(r => r.AccountId == id && r.State == ReverificationState.Open, token))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "A request is already open.");
            var request = new PhotoReverificationRequest
            {
                Id = Guid.NewGuid(), AccountId = id, ReasonCode = reason, CaseId = body.CaseId, RequestedBy = actor, RequestedAt = now,
                DueAt = now + PhotoReverificationPolicy.Grace, State = ReverificationState.Open,
            };
            db.PhotoReverificationRequests.Add(request);
            Audit.Record(db, now, actor, "account", "verification.photoVerified.reverification-requested", "account", id.ToString(), reason);
            Notify(db, id, request.Id, RequestedKey, now);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException) { return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "A request is already open."); }
            return Results.Ok(AdminView(request));
        });

        admin.MapPost("/accounts/{id:guid}/photo-reverification/withdraw", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var (db, actor) = (accounts.Db!, current!.Account!.Id);
            if (id == actor || await StaffAccessEndpoints.ExcludedAsync(db, actor, [id], token)) return StaffAccessEndpoints.Conflict();
            if (!current.Allows(AccountRole.Admin) && await db.MemberProfiles.AnyAsync(p => p.AccountId == id && p.Employee, token)) return Results.Forbid();
            await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, id, token);
            var request = await db.PhotoReverificationRequests.SingleOrDefaultAsync(r => r.AccountId == id && r.State == ReverificationState.Open, token);
            if (request is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "No request is open.");
            var now = clock.GetUtcNow();
            Close(request, ReverificationState.Withdrawn, actor, now);
            Audit.Record(db, now, actor, "account", "verification.photoVerified.reverification-withdrawn", "account", id.ToString());
            await db.SaveChangesAsync(token);
            return Results.Ok(AdminView(request));
        });

        // D546: appeals of reverification requests, beside sanction appeals (Admin, Appeals, Photo Verified).
        admin.MapGet("/photo-reverification/appeals", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var (db, actor) = (accounts.Db!, current!.Account!.Id);
            var excluded = StaffAccessEndpoints.ExcludedSubjects(db, actor);
            var admin = current.Allows(AccountRole.Admin);
            var rows = await (from r in db.PhotoReverificationRequests join p in db.MemberProfiles on r.AccountId equals p.AccountId
                              where r.State == ReverificationState.Open && r.AppealStatus == ReverificationAppeal.Pending
                                    && r.RequestedBy != actor && r.AccountId != actor && !excluded.Contains(r.AccountId) && (admin || !p.Employee)
                              orderby r.AppealedAt
                              select new PhotoReverificationAppealItem(r.Id, r.AccountId, r.ReasonCode, r.AppealText, r.AppealedAt!.Value, r.DueAt)).Take(200).ToListAsync(token);
            return Results.Ok(rows);
        });

        admin.MapPost("/photo-reverification/{id:guid}/appeal-decision", async (Guid id, PhotoReverificationAppealDecision body, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            if (body.Outcome is not ("uphold" or "overturn")) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Uphold or overturn.");
            var (db, actor) = (accounts.Db!, current!.Account!.Id);
            var request = await db.PhotoReverificationRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, token);
            if (request is null) return Results.NotFound();
            // Decided by someone other than whoever asked, never about their own account or someone they're excluded from.
            if (request.RequestedBy == actor || request.AccountId == actor || await StaffAccessEndpoints.ExcludedAsync(db, actor, [request.AccountId], token))
                return StaffAccessEndpoints.Conflict();
            if (!current.Allows(AccountRole.Admin) && await db.MemberProfiles.AnyAsync(p => p.AccountId == request.AccountId && p.Employee, token)) return Results.Forbid();
            await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, request.AccountId, token);
            var tracked = await db.PhotoReverificationRequests.SingleAsync(r => r.Id == id, token);
            if (tracked is not { State: ReverificationState.Open, AppealStatus: ReverificationAppeal.Pending })
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This appeal has been decided.");
            var now = clock.GetUtcNow();
            (tracked.AppealDecidedBy, tracked.AppealDecidedAt) = (actor, now);
            if (body.Outcome == "overturn")
            {
                tracked.AppealStatus = ReverificationAppeal.Overturned;
                Close(tracked, ReverificationState.Withdrawn, actor, now);
            }
            else
            {
                tracked.AppealStatus = ReverificationAppeal.Upheld;
                // DEFAULT: the member always has at least 7 days after an upheld appeal.
                if (tracked.DueAt < now + PhotoReverificationPolicy.AfterUpheldAppeal) tracked.DueAt = now + PhotoReverificationPolicy.AfterUpheldAppeal;
            }
            Audit.Record(db, now, actor, "account", "verification.photoVerified.reverification-appeal-" + (body.Outcome == "overturn" ? "overturned" : "upheld"),
                "account", tracked.AccountId.ToString());
            Notify(db, tracked.AccountId, tracked.Id, AppealKey, now);
            await db.SaveChangesAsync(token);
            return Results.Ok(AdminView(tracked));
        });

        // D546: send a published profile photo to the photo review queue as possibly outdated or misleading.
        admin.MapPost("/media/{id:guid}/flag", async (Guid id, MediaFlagRequest body, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            if (body.Reason is not { } reason || !PhotoReverificationPolicy.FlagReasons.Contains(reason))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose outdated or misleading.");
            var (db, actor) = (accounts.Db!, current!.Account!.Id);
            // The same eligibility as the review queue (own media, conflicts and staff-affiliated members for Support excluded);
            // only a published profile photo (not chat, voice, evidence or album-only).
            var item = await PhotoReviewWorkflows.Eligible(db, actor, current.Allows(AccountRole.Admin)).AsNoTracking()
                .SingleOrDefaultAsync(i => i.Id == id && i.Status == MediaStatus.Passed && i.RemovedAt == null && i.Purpose == null && !i.AlbumOnly, token);
            if (item is null) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "That photo can't be sent to review.");
            if (body.CaseId is { } caseId && !await db.ModerationCases.AnyAsync(c => c.Id == caseId && c.SubjectAccountId == item.AccountId, token))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "That case isn't about this photo's owner.");
            var now = clock.GetUtcNow();
            if (await db.MediaReviewFlags.AnyAsync(f => f.MediaId == id && f.ResolvedAt == null, token))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "That photo is already waiting for review.");
            db.MediaReviewFlags.Add(new MediaReviewFlag { Id = Guid.NewGuid(), MediaId = id, AccountId = item.AccountId, Reason = reason, CaseId = body.CaseId, FlaggedBy = actor, FlaggedAt = now });
            Audit.Record(db, now, actor, "account", "media.flagged", "media", id.ToString(), reason);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException) { return Problem(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "That photo is already waiting for review."); }
            return Results.NoContent();
        });

        app.MapPost("/api/me/verification/photo/appeal", async (PhotoReverificationAppealRequest body, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, token);
            if (denied is not null) return denied;
            if (!Enabled(configuration)) return Unavailable();
            if (body.Text is { Length: > PhotoReverificationPolicy.AppealMax }) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Keep it under 2,000 characters.");
            var (db, profile) = (accounts.Db!, current!.Profile!);
            await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, profile.AccountId, token);
            var request = await db.PhotoReverificationRequests.SingleOrDefaultAsync(r => r.AccountId == profile.AccountId && r.State == ReverificationState.Open, token);
            if (request is null || !PhotoReverificationPolicy.CanAppeal(request)) return Problem(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "This can't be appealed.");
            var now = clock.GetUtcNow();
            (request.AppealText, request.AppealedAt, request.AppealStatus) = (string.IsNullOrWhiteSpace(body.Text) ? null : body.Text.Trim(), now, ReverificationAppeal.Pending);
            Audit.Record(db, now, profile.AccountId, "account", "verification.photoVerified.reverification-appealed", "account", profile.AccountId.ToString());
            await db.SaveChangesAsync(token);
            var fresh = await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == profile.AccountId, token);
            return Results.Ok(await PhotoVerificationEndpoints.ViewAsync(db, configuration, fresh, now, token));
        }).RequireAuthorization();
    }

    private static IResult Unavailable() => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.VerificationNotConfigured, "This isn't available yet.");

    private static void Notify(SwoovrDbContext db, Guid account, Guid request, string key, DateTimeOffset now) =>
        // Ids only; the wording is on the verification page. Centre only, like every Photo Verified notice (D454).
        db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = account, Kind = NotificationKind.PhotoVerified, SubjectId = request,
            DedupeKey = key + request.ToString("N"), CreatedAt = now, UpdatedAt = now });

    private static void Close(PhotoReverificationRequest request, ReverificationState state, Guid? by, DateTimeOffset now) =>
        (request.State, request.ClosedAt, request.ClosedBy) = (state, now, by);

    public static PhotoReverificationAdminView AdminView(PhotoReverificationRequest r) => new(r.Id, Wire(r.State), r.ReasonCode, r.CaseId, r.RequestedAt, r.DueAt, r.ClosedAt,
        r.AppealStatus is { } a ? Wire(a) : null, r.AppealedAt);

    private static string Wire<T>(T value) where T : struct, Enum => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>The member's own open request, while their badge stands; null otherwise (the view and the verification page).</summary>
    public static async Task<PhotoReverificationView?> MemberViewAsync(SwoovrDbContext db, MemberProfile profile, DateTimeOffset now, CancellationToken token)
    {
        if (!PhotoVerificationPolicy.Current(profile, now)) return null;
        var request = await db.PhotoReverificationRequests.AsNoTracking().SingleOrDefaultAsync(r => r.AccountId == profile.AccountId && r.State == ReverificationState.Open, token);
        return request is null ? null : new(request.DueAt, PhotoReverificationPolicy.Reasons[request.ReasonCode],
            request.AppealStatus is { } a ? Wire(a) : null, PhotoReverificationPolicy.CanAppeal(request));
    }

    /// <summary>The latest request for the account page (open, else the most recent closed one).</summary>
    public static async Task<PhotoReverificationAdminView?> LatestAsync(SwoovrDbContext db, Guid account, CancellationToken token)
    {
        var latest = await db.PhotoReverificationRequests.AsNoTracking().Where(r => r.AccountId == account)
            .OrderByDescending(r => r.State == ReverificationState.Open).ThenByDescending(r => r.RequestedAt).FirstOrDefaultAsync(token);
        return latest is null ? null : AdminView(latest);
    }

    /// <summary>A Photo Verified approval closes the member's open request (they verified again). Saved with the approval.</summary>
    public static async Task ReverifiedAsync(SwoovrDbContext db, Guid account, Guid? by, DateTimeOffset now, CancellationToken token)
    {
        foreach (var request in await db.PhotoReverificationRequests.Where(r => r.AccountId == account && r.State == ReverificationState.Open).ToListAsync(token))
        {
            Close(request, ReverificationState.Reverified, by, now);
            Audit.Record(db, now, by, "account", "verification.photoVerified.reverified", "account", account.ToString());
        }
    }

    /// <summary>The review queue resolved a flagged photo: kept, removed or escalated. Saved by the caller.</summary>
    public static async Task ResolveFlagsAsync(SwoovrDbContext db, Guid media, string outcome, Guid? by, DateTimeOffset now, CancellationToken token)
    {
        foreach (var flag in await db.MediaReviewFlags.Where(f => f.MediaId == media && f.ResolvedAt == null).ToListAsync(token))
            (flag.ResolvedAt, flag.ResolvedBy, flag.Outcome) = (now, by, outcome);
    }

    /// <summary>
    /// The daily retention run: an open request whose badge ended some other way (a changed photo, 12 months, a revoke) closes
    /// as ended; an open request past its grace period, with no appeal or photo waiting, ends the badge (only while the switch
    /// is on); a flag on a photo that left the profile closes; closed requests and resolved flags go 24 months after closing.
    /// </summary>
    public static async Task<int> RetainAsync(SwoovrDbContext db, IConfiguration configuration, DateTimeOffset now, CancellationToken token)
    {
        var open = await db.PhotoReverificationRequests.AsNoTracking().Where(r => r.State == ReverificationState.Open).Select(r => r.AccountId).ToListAsync(token);
        var lapsed = 0;
        foreach (var account in open)
        {
            await using var lease = await AccountLifecycleLease.AcquireMediaAsync(db, account, token);
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var request = await db.PhotoReverificationRequests.SingleOrDefaultAsync(r => r.AccountId == account && r.State == ReverificationState.Open, token);
            var profile = await db.MemberProfiles.SingleOrDefaultAsync(p => p.AccountId == account, token);
            if (request is null || profile is null) continue;
            await db.Entry(request).ReloadAsync(token);
            await db.Entry(profile).ReloadAsync(token);
            if (request.State != ReverificationState.Open) continue;
            if (!PhotoVerificationPolicy.Current(profile, now))
            {
                Close(request, ReverificationState.Ended, null, now);
                Audit.Record(db, now, null, "system", "verification.photoVerified.reverification-closed", "account", account.ToString());
            }
            else
            {
                var waiting = await db.PhotoVerificationAttempts.AnyAsync(a => a.AccountId == account && a.State == PhotoCheckState.Submitted, token);
                if (!Enabled(configuration) || !PhotoReverificationPolicy.Lapses(request, waiting, now)) continue;
                Close(request, ReverificationState.Lapsed, null, now);
                (profile.PhotoStatus, profile.PhotoVerifiedUntil) = (VerificationStatus.Expired, null);
                await db.PhotoVerificationMatches.Where(m => m.AccountId == account).ExecuteDeleteAsync(token);
                Audit.Record(db, now, null, "system", "verification.photoVerified.reverification-lapsed", "account", account.ToString());
                Notify(db, account, request.Id, EndedKey, now);
                lapsed++;
            }
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        await db.MediaReviewFlags.Where(f => f.ResolvedAt == null && db.MediaItems.Any(i => i.Id == f.MediaId && (i.RemovedAt != null || i.Status != MediaStatus.Passed)))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.ResolvedAt, now).SetProperty(f => f.Outcome, "closed"), token);
        var cutoff = now - PhotoReverificationPolicy.ClosedRetention;
        await db.PhotoReverificationRequests.Where(r => r.State != ReverificationState.Open && r.ClosedAt != null && r.ClosedAt <= cutoff).ExecuteDeleteAsync(token);
        await db.MediaReviewFlags.Where(f => f.ResolvedAt != null && f.ResolvedAt <= cutoff).ExecuteDeleteAsync(token);
        return lapsed;
    }
}
