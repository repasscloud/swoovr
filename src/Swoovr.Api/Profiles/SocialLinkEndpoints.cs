using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>A refusal from the social-link services: the HTTP status, a stable code and member- or staff-safe text.</summary>
public sealed record SocialLinkProblem(int Status, string Code, string Message)
{
    public IResult Result() => Problem(Status, Code, Message);
}

/// <summary>The staff member acting: account id and the moderation role they act with (Support, Trust &amp; Safety or Admin).</summary>
public sealed record SocialLinkStaff(Guid Id, AccountRole Role)
{
    public bool Admin => Role == AccountRole.Admin;
    /// <summary>DEFAULT (D539): reinstating a disabled platform needs Trust &amp; Safety or Admin; Support can disable, not reinstate.</summary>
    public bool MayReinstate => Role is AccountRole.Admin or AccountRole.TrustSafety;
}

/// <summary>
/// Issue 818 (D539): members' social links and websites. Off unless <c>Profiles:SocialLinks:Enabled</c> (HostingPolicy refuses
/// it outside local and UAT until a Privacy Notice revision covers external links, Q222). Off: nothing can be added or
/// changed and nothing is shown to anyone; a member can still remove a link and it stays in their export.
///
/// Every rule is decided here on every read and write: the platform × mode matrix (SocialLinkPolicy.Platforms), strict
/// canonical destinations, websites only for members ID Verified now, explicit modes with their own visibility, a human
/// approval of the exact current revision before anyone else sees a link, and staff platform restrictions that survive
/// deleting and re-adding a link.
/// </summary>
public static class SocialLinkEndpoints
{
    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>(SocialLinkWire.Switch);
    /// <summary>The re-review interval in days (Q222.2 A: 365 when not configured); 0 or a negative value turns periodic re-review off.</summary>
    public static int ReviewDays(IConfiguration configuration) => Math.Max(0, configuration.GetValue<int?>(SocialLinkWire.ReviewDays) ?? SocialLinkWire.DefaultReviewDays);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/me/social-links", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await OwnAsync(accounts.Db!, current!.Profile!.AccountId, Enabled(configuration), cancellationToken));
        });
        api.MapPut("/me/social-links/{platform}", async (string platform, SocialLinkUpdate? update, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var problem = await SaveAsync(db, current!.Profile!.AccountId, platform, update, Enabled(configuration), clock.GetUtcNow(), cancellationToken);
            return problem?.Result() ?? Results.Ok(await OwnAsync(db, current.Profile.AccountId, true, cancellationToken));
        });
        // Removing always works, switch on or off; a platform restriction stays.
        api.MapDelete("/me/social-links/{platform}", async (string platform, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            await RemoveAsync(db, current!.Profile!.AccountId, platform, clock.GetUtcNow(), cancellationToken);
            return Results.Ok(await OwnAsync(db, current.Profile.AccountId, Enabled(configuration), cancellationToken));
        });
        api.MapPost("/me/social-links/{platform}/appeal", async (string platform, SocialLinkAppeal? request, ClaimsPrincipal user, AccountResolver accounts,
            IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var problem = await AppealAsync(db, current!.Profile!.AccountId, platform, request?.Text, Enabled(configuration), clock.GetUtcNow(), cancellationToken);
            return problem?.Result() ?? Results.Ok(await OwnAsync(db, current.Profile.AccountId, true, cancellationToken));
        });

        // Staff (Support or higher; an escalated link or an appeal of an admin's decision needs Admin). Conflicts of interest apply.
        var staff = app.MapGroup("/api/admin/social-links").RequireAuthorization();
        staff.MapGet("", async (string? view, string? platform, string? mode, string? q, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await QueueAsync(accounts.Db!, current!.Account!.Id, view, platform, mode, q, ReviewDays(configuration), clock.GetUtcNow(), cancellationToken));
        });
        // Codex P2 on PR 885: every platform disabled for a member, whether or not a link still exists, so it can always be reinstated.
        staff.MapGet("/restrictions", async (string? platform, string? q, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await RestrictionsAsync(accounts.Db!, current!.Account!.Id, platform, q, cancellationToken));
        });
        staff.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var owner = await db.SocialLinks.AsNoTracking().Where(l => l.Id == id).Select(l => (Guid?)l.AccountId).SingleOrDefaultAsync(cancellationToken);
            if (owner is null) return Results.NotFound();
            if (await StaffAccessEndpoints.ExcludedAsync(db, current!.Account!.Id, [owner.Value], cancellationToken)) return StaffAccessEndpoints.Conflict();
            var actor = new SocialLinkStaff(current.Account.Id, current.StaffRole);
            Audit.Record(db, clock.GetUtcNow(), actor.Id, "account", "social-link.viewed", "social-link", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return await DetailAsync(db, actor, id, ReviewDays(configuration), clock.GetUtcNow(), cancellationToken) is { } detail ? Results.Ok(detail) : Results.NotFound();
        });
        staff.MapPost("/{id:guid}/decide", async (Guid id, SocialLinkDecisionRequest? request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var actor = new SocialLinkStaff(current!.Account!.Id, current.StaffRole);
            var problem = await DecideAsync(db, actor, id, request, clock.GetUtcNow(), cancellationToken);
            if (problem is not null) return problem.Result();
            return Results.Ok(await DetailAsync(db, actor, id, ReviewDays(configuration), clock.GetUtcNow(), cancellationToken));
        });
        staff.MapPost("/{id:guid}/appeal", async (Guid id, SocialLinkAppealDecision? request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var actor = new SocialLinkStaff(current!.Account!.Id, current.StaffRole);
            var problem = await DecideAppealAsync(db, actor, id, request, clock.GetUtcNow(), cancellationToken);
            if (problem is not null) return problem.Result();
            return Results.Ok(await DetailAsync(db, actor, id, ReviewDays(configuration), clock.GetUtcNow(), cancellationToken));
        });
        var platforms = app.MapGroup("/api/admin/accounts/{account:guid}/social-platforms").RequireAuthorization();
        platforms.MapPost("/{platform}/disable", async (Guid account, string platform, SocialPlatformRestrictionRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var problem = await DisableAsync(accounts.Db!, new(current!.Account!.Id, current.StaffRole), account, platform, request, clock.GetUtcNow(), cancellationToken);
            return problem?.Result() ?? Results.Ok(new SocialPlatformState(platform, true));
        });
        platforms.MapPost("/{platform}/reinstate", async (Guid account, string platform, SocialPlatformReinstateRequest? request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var problem = await ReinstateAsync(accounts.Db!, new(current!.Account!.Id, current.StaffRole), account, platform, request?.Reason, clock.GetUtcNow(), cancellationToken);
            return problem?.Result() ?? Results.Ok(new SocialPlatformState(platform, false));
        });
    }

    private static SocialLinkProblem Bad(string message, string code = ProblemCodes.InvalidSocialLink) => new(StatusCodes.Status400BadRequest, code, message);
    private static readonly SocialLinkProblem Off = new(StatusCodes.Status404NotFound, ProblemCodes.SocialLinkUnavailable, "Social links aren't available.");
    private static SocialLinkProblem Disabled(SocialPlatform p) => new(StatusCodes.Status403Forbidden, ProblemCodes.SocialPlatformDisabled,
        $"{p.Label} links are turned off for your profile. Ask Support to review it if you think this is a mistake.");

    public static Task<bool> RestrictedAsync(SwoovrDbContext db, Guid account, string platform, CancellationToken cancellationToken) =>
        db.SocialPlatformRestrictions.AnyAsync(r => r.AccountId == account && r.Platform == platform && r.LiftedAt == null, cancellationToken);

    /// <summary>The member's own links and what each platform allows them. Off: no platforms or links are offered.</summary>
    public static async Task<MySocialLinks> OwnAsync(SwoovrDbContext db, Guid account, bool enabled, CancellationToken cancellationToken)
    {
        var profile = await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == account, cancellationToken);
        var verified = IdVerificationPolicy.Current(profile);
        if (!enabled) return new(false, verified, [], []);
        var restricted = (await db.SocialPlatformRestrictions.AsNoTracking().Where(r => r.AccountId == account && r.LiftedAt == null).Select(r => r.Platform).ToListAsync(cancellationToken)).ToHashSet();
        var links = await db.SocialLinks.AsNoTracking().Include(l => l.Modes).Where(l => l.AccountId == account).ToListAsync(cancellationToken);
        return new(true, verified,
            SocialLinkPolicy.Platforms.Select(p => new SocialPlatformView(p.Id, p.Label, p.Kind, p.Modes, p.Website, restricted.Contains(p.Id))).ToList(),
            links.OrderBy(l => SocialLinkPolicy.Platforms.ToList().FindIndex(p => p.Id == l.Platform)).Select(l => Mine(l, restricted.Contains(l.Platform))).ToList());
    }

    private static MySocialLinkView Mine(SocialLink l, bool restricted)
    {
        var status = restricted ? "disabled" : SocialLinkPolicy.Wire(l.Status);
        var appealPending = l.AppealedRevision == l.Revision && l.AppealAgainst is not null;
        var canAppeal = !restricted && l.Status is SocialLinkStatus.Rejected or SocialLinkStatus.Removed && l.ReviewedBy is not null && l.AppealedRevision != l.Revision;
        return new(l.Id, l.Platform, l.Url, l.Handle, l.Revision, status,
            restricted ? "Staff turned this platform off for your profile." : l.Status is SocialLinkStatus.Rejected or SocialLinkStatus.Removed ? SocialLinkPolicy.MemberReason(l.ReasonCode) : null,
            Modes(l), canAppeal, appealPending, l.SubmittedAt, l.ReviewedAt);
    }

    private static List<SocialLinkModeView> Modes(SocialLink l) =>
        l.Modes.OrderBy(m => ConnectionModeIds.All.ToList().IndexOf(m.ModeId)).Select(m => new SocialLinkModeView(m.ModeId, SocialLinkPolicy.Wire(m.Visibility))).ToList();

    /// <summary>
    /// Adds or changes one platform's link. A new destination is a new revision: it waits for a human and the old published
    /// one is withdrawn at once. Changing only modes or visibility keeps the approval (the matrix still applies).
    /// </summary>
    public static async Task<SocialLinkProblem?> SaveAsync(SwoovrDbContext db, Guid account, string platformId, SocialLinkUpdate? update, bool enabled, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!enabled) return Off;
        if (SocialLinkPolicy.Find(platformId) is not { } platform) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That platform isn't supported.");
        if (update is null) return Bad("Enter a link and choose where it shows.");
        // Modes: explicit, each allowed by the matrix, no repeats; an omitted visibility takes that mode's default.
        var chosen = new List<SocialLinkMode>();
        foreach (var m in update.Modes ?? [])
        {
            if (!ConnectionModeIds.All.Contains(m.Mode) || chosen.Any(c => c.ModeId == m.Mode)) return Bad("Choose each mode once.", ProblemCodes.SocialModeNotAllowed);
            if (!platform.Allows(m.Mode)) return Bad($"{platform.Label} can't be shown in that mode.", ProblemCodes.SocialModeNotAllowed);
            SocialLinkVisibility? visibility = m.Visibility is null ? SocialLinkPolicy.DefaultVisibility(m.Mode) : SocialLinkPolicy.Visibility(m.Visibility);
            if (visibility is null) return Bad("Choose who can see it.");
            chosen.Add(new SocialLinkMode { ModeId = m.Mode, Visibility = visibility.Value });
        }
        var (url, handle, refusal) = SocialLinkPolicy.Canonicalise(platform.Id, update.Value);
        if (refusal != SocialLinkRefusal.None) return Bad(SocialLinkPolicy.Explain(refusal, platform));
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        if (await RestrictedAsync(db, account, platform.Id, cancellationToken)) return Disabled(platform);
        if (platform.Website && !IdVerificationPolicy.Current(await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == account, cancellationToken)))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.IdVerificationRequired, "Only ID Verified members can add a website.");
        var link = await db.SocialLinks.Include(l => l.Modes).SingleOrDefaultAsync(l => l.AccountId == account && l.Platform == platform.Id, cancellationToken);
        var changed = false;
        if (link is null)
        {
            link = new SocialLink { Id = Guid.NewGuid(), AccountId = account, Platform = platform.Id, Url = url!, Handle = handle, Revision = 1, Status = SocialLinkStatus.Pending,
                SubmittedAt = now, UpdatedAt = now };
            db.SocialLinks.Add(link);
            changed = true;
        }
        else if (link.Url != url || link.Status is SocialLinkStatus.Removed or SocialLinkStatus.Rejected && link.ReviewedBy is null)
        {
            // A new destination: fresh human review, and the old approval no longer publishes anything. The same after staff
            // reinstated a disabled platform: submitting again (even the same address) is reviewed afresh, never a dead end.
            (link.Url, link.Handle, link.Revision, link.Status, link.ApprovedRevision, link.SubmittedAt, link.ReviewedAt, link.ReviewedBy, link.ReasonCode, link.Escalated)
                = (url!, handle, link.Revision + 1, SocialLinkStatus.Pending, null, now, null, null, null, false);
            (link.AppealAgainst, link.AppealText, link.AppealedAt) = (null, null, null);
            changed = true;
        }
        link.UpdatedAt = now;
        db.SocialLinkModes.RemoveRange(link.Modes.Where(m => chosen.All(c => c.ModeId != m.ModeId)));
        foreach (var c in chosen)
        {
            if (link.Modes.FirstOrDefault(m => m.ModeId == c.ModeId) is { } existing) existing.Visibility = c.Visibility;
            else link.Modes.Add(new SocialLinkMode { LinkId = link.Id, ModeId = c.ModeId, Visibility = c.Visibility });
        }
        // Ids only in the audit: never the destination.
        Audit.Record(db, now, account, "account", changed ? "social-link.submitted" : "social-link.settings-changed", "social-link", link.Id.ToString(), platform.Id);
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    public static async Task RemoveAsync(SwoovrDbContext db, Guid account, string platformId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        var link = await db.SocialLinks.SingleOrDefaultAsync(l => l.AccountId == account && l.Platform == platformId, cancellationToken);
        if (link is null) return;
        db.SocialLinks.Remove(link);
        Audit.Record(db, now, account, "account", "social-link.removed-by-member", "social-link", link.Id.ToString(), link.Platform);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>One appeal per rejected or removed revision, for a second human review by someone else. It never publishes by itself.</summary>
    public static async Task<SocialLinkProblem?> AppealAsync(SwoovrDbContext db, Guid account, string platformId, string? text, bool enabled, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!enabled) return Off;
        var body = text?.Trim();
        if (body is { Length: > SocialLinkPolicy.AppealMax }) return Bad("Keep it under 1,000 characters.");
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        var link = await db.SocialLinks.SingleOrDefaultAsync(l => l.AccountId == account && l.Platform == platformId, cancellationToken);
        if (link is null) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That link isn't there.");
        if (await RestrictedAsync(db, account, platformId, cancellationToken)) return Disabled(SocialLinkPolicy.Find(platformId)!);
        if (link.Status is not (SocialLinkStatus.Rejected or SocialLinkStatus.Removed) || link.ReviewedBy is null)
            return new(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "Only a rejected or removed link can be appealed.");
        if (link.AppealedRevision == link.Revision) return new(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "You've already appealed this link.");
        (link.AppealedRevision, link.AppealedAt, link.AppealText, link.AppealAgainst, link.UpdatedAt) = (link.Revision, now, string.IsNullOrEmpty(body) ? null : body, link.ReviewedBy, now);
        Audit.Record(db, now, account, "account", "social-link.appealed", "social-link", link.Id.ToString(), link.Platform);
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    /// <summary>
    /// What one viewer sees of a profile's links, per shown mode. The caller (the profile view) has already decided the viewer
    /// may see the profile in these modes (blocks, hidden profiles, reach). Off: nothing for anyone.
    /// </summary>
    public static async Task<Dictionary<string, List<ProfileSocialLinkView>>> ShownAsync(SwoovrDbContext db, bool enabled, MemberProfile viewer, MemberProfile owner,
        IReadOnlyCollection<string> shownModes, CancellationToken cancellationToken)
    {
        var shown = new Dictionary<string, List<ProfileSocialLinkView>>();
        if (!enabled || owner.Bot) return shown;
        var links = await db.SocialLinks.AsNoTracking().Include(l => l.Modes)
            .Where(l => l.AccountId == owner.AccountId && l.Status == SocialLinkStatus.Approved && l.ApprovedRevision == l.Revision).ToListAsync(cancellationToken);
        if (links.Count == 0) return shown;
        var restricted = (await db.SocialPlatformRestrictions.AsNoTracking().Where(r => r.AccountId == owner.AccountId && r.LiftedAt == null).Select(r => r.Platform)
            .ToListAsync(cancellationToken)).ToHashSet();
        var self = viewer.AccountId == owner.AccountId;
        var (low, high) = ConnectionRequest.Pair(viewer.AccountId, owner.AccountId);
        var connected = self ? [] : (await db.ConnectionRequests.AsNoTracking()
            .Where(r => r.PairLow == low && r.PairHigh == high && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null).Select(r => r.ModeId).ToListAsync(cancellationToken)).ToHashSet();
        // A block either way means nothing, though the profile view already refuses one.
        if (!self && await db.Blocks.AnyAsync(b => b.BlockerAccountId == viewer.AccountId && b.BlockedAccountId == owner.AccountId
                || b.BlockerAccountId == owner.AccountId && b.BlockedAccountId == viewer.AccountId, cancellationToken)) return shown;
        var ownerVerified = IdVerificationPolicy.Current(owner);
        var viewerVerified = IdVerificationPolicy.Current(viewer);
        foreach (var mode in shownModes)
        {
            var visible = links.Where(l => SocialLinkPolicy.Shows(l, mode, restricted.Contains(l.Platform), ownerVerified, self, connected.Contains(mode), viewerVerified))
                .OrderBy(l => SocialLinkPolicy.Platforms.ToList().FindIndex(p => p.Id == l.Platform))
                .Select(l => { var p = SocialLinkPolicy.Find(l.Platform)!; return new ProfileSocialLinkView(l.Id, p.Id, p.Label, p.Kind, l.Url, l.Handle); }).ToList();
            if (visible.Count > 0) shown[mode] = visible;
        }
        return shown;
    }

    private static readonly string[] Views = ["pending", "appeals", "reported", "due", "escalated", "approved", "rejected", "removed", "all"];

    /// <summary>
    /// The review queue: waiting (new or changed), appeals, reported, due for periodic re-review, escalated, decided. Members the
    /// acting staff member is excluded from (conflicts of interest) never appear. Every view, filter and search runs in the
    /// database before the 500-row limit, most urgent first (escalated, then appeals, then the longest waiting).
    /// </summary>
    public static async Task<List<StaffSocialLinkView>> QueueAsync(SwoovrDbContext db, Guid staff, string? view, string? platform, string? mode, string? q, int reviewDays,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        view = Views.Contains(view) ? view : "pending";
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        var query = db.SocialLinks.AsNoTracking().Include(l => l.Modes).Where(l => !excluded.Contains(l.AccountId));
        if (SocialLinkPolicy.Find(platform) is { } p) query = query.Where(l => l.Platform == p.Id);
        if (mode is not null && ConnectionModeIds.All.Contains(mode)) query = query.Where(l => l.Modes.Any(m => m.ModeId == mode));
        var reported = await OpenReportsAsync(db, cancellationToken);
        var reportedKeys = reported.Keys.ToList();
        var dueBefore = now.AddDays(-Math.Max(reviewDays, 0));
        query = view switch
        {
            "pending" => query.Where(l => l.Status == SocialLinkStatus.Pending && !l.Escalated),
            "appeals" => query.Where(l => l.AppealAgainst != null && l.AppealedRevision == l.Revision),
            "reported" => query.Where(l => reportedKeys.Contains(l.Id)),
            "escalated" => query.Where(l => l.Escalated),
            "approved" => query.Where(l => l.Status == SocialLinkStatus.Approved),
            "due" => reviewDays > 0
                ? query.Where(l => l.Status == SocialLinkStatus.Approved && l.ApprovedRevision == l.Revision && l.ReviewedAt != null && l.ReviewedAt <= dueBefore)
                : query.Where(_ => false),
            "rejected" => query.Where(l => l.Status == SocialLinkStatus.Rejected),
            "removed" => query.Where(l => l.Status == SocialLinkStatus.Removed),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var exact = Guid.TryParse(term, out var g) ? g : (Guid?)null;
            query = query.Where(l => (exact != null && l.AccountId == exact)
                || EF.Functions.ILike(l.Url, pattern, "\\")
                || db.MemberProfiles.Any(m => m.AccountId == l.AccountId && m.DisplayName != null && EF.Functions.ILike(m.DisplayName, pattern, "\\"))
                || (l.ReviewedBy != null && db.Accounts.Any(a => a.Id == l.ReviewedBy && ((a.RegisteredFirstName != null && EF.Functions.ILike(a.RegisteredFirstName, pattern, "\\"))
                    || (a.RegisteredLastName != null && EF.Functions.ILike(a.RegisteredLastName, pattern, "\\")) || (a.Email != null && EF.Functions.ILike(a.Email, pattern, "\\"))))));
        }
        var rows = await query.OrderByDescending(l => l.Escalated).ThenByDescending(l => l.AppealAgainst != null && l.AppealedRevision == l.Revision)
            .ThenBy(l => l.SubmittedAt).ThenBy(l => l.Id).Take(500).ToListAsync(cancellationToken);
        var accounts = rows.Select(l => l.AccountId).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(m => accounts.Contains(m.AccountId)).ToDictionaryAsync(m => m.AccountId, m => m.DisplayName, cancellationToken);
        var restricted = await db.SocialPlatformRestrictions.AsNoTracking().Where(r => accounts.Contains(r.AccountId) && r.LiftedAt == null)
            .Select(r => new { r.AccountId, r.Platform }).ToListAsync(cancellationToken);
        var reviewers = await StaffNamesAsync(db, rows.Where(l => l.ReviewedBy is not null).Select(l => l.ReviewedBy!.Value), cancellationToken);
        return rows.Select(l => Staff(l, names.GetValueOrDefault(l.AccountId), reviewers, reported.GetValueOrDefault(l.Id),
            restricted.Any(r => r.AccountId == l.AccountId && r.Platform == l.Platform), reviewDays, now)).ToList();
    }

    /// <summary>Open reports (case not closed) per social link.</summary>
    private static async Task<Dictionary<Guid, int>> OpenReportsAsync(SwoovrDbContext db, CancellationToken cancellationToken)
    {
        var reportedIds = await db.Reports.AsNoTracking().Where(r => r.SubjectType == ReportSubject.SocialLink)
            .Join(db.ModerationCases.AsNoTracking().Where(c => c.Status != CaseStatus.Closed), r => r.CaseId, c => c.Id, (r, _) => r.SubjectRef).ToListAsync(cancellationToken);
        return reportedIds.Select(r => Guid.TryParse(r, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).GroupBy(g => g).ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>
    /// Issue 889: how many links need a person in Waiting, Appeals, Reported, Re-review due and Escalated, for the Admin navigation
    /// badge and the tab counts. The same filters as <see cref="QueueAsync"/> (the persistence checks compare them), the same
    /// conflict-of-interest exclusion, and one query over the links that are in any of those views (plus the open-report lookup).
    /// </summary>
    public static async Task<StaffSocialLinkCounts> CountsAsync(SwoovrDbContext db, Guid staff, int reviewDays, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        var reportedKeys = (await OpenReportsAsync(db, cancellationToken)).Keys.ToList();
        var dueOn = reviewDays > 0;
        var dueBefore = now.AddDays(-Math.Max(reviewDays, 0));
        var flags = await db.SocialLinks.AsNoTracking().Where(l => !excluded.Contains(l.AccountId))
            .Select(l => new
            {
                Waiting = l.Status == SocialLinkStatus.Pending && !l.Escalated,
                Appeal = l.AppealAgainst != null && l.AppealedRevision == l.Revision,
                Reported = reportedKeys.Contains(l.Id),
                Due = dueOn && l.Status == SocialLinkStatus.Approved && l.ApprovedRevision == l.Revision && l.ReviewedAt != null && l.ReviewedAt <= dueBefore,
                l.Escalated,
            })
            .Where(f => f.Waiting || f.Appeal || f.Reported || f.Due || f.Escalated).ToListAsync(cancellationToken);
        return new(flags.Count(f => f.Waiting), flags.Count(f => f.Appeal), flags.Count(f => f.Reported), flags.Count(f => f.Due), flags.Count(f => f.Escalated), flags.Count);
    }

    /// <summary>
    /// Active platform restrictions, newest first, for members the staff member has no conflict with, independent of any link
    /// (the member may have removed it). Filtered and searched in the database before the limit.
    /// </summary>
    public static async Task<List<StaffSocialRestrictionRow>> RestrictionsAsync(SwoovrDbContext db, Guid staff, string? platform, string? q, CancellationToken cancellationToken)
    {
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        var query = db.SocialPlatformRestrictions.AsNoTracking().Where(r => r.LiftedAt == null && !excluded.Contains(r.AccountId));
        if (SocialLinkPolicy.Find(platform) is { } p) query = query.Where(r => r.Platform == p.Id);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var exact = Guid.TryParse(term, out var g) ? g : (Guid?)null;
            query = query.Where(r => (exact != null && r.AccountId == exact)
                || db.MemberProfiles.Any(m => m.AccountId == r.AccountId && m.DisplayName != null && EF.Functions.ILike(m.DisplayName, pattern, "\\")));
        }
        var rows = await query.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Take(500).ToListAsync(cancellationToken);
        var accounts = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.MemberProfiles.AsNoTracking().Where(m => accounts.Contains(m.AccountId)).ToDictionaryAsync(m => m.AccountId, m => m.DisplayName, cancellationToken);
        var links = (await db.SocialLinks.AsNoTracking().Where(l => accounts.Contains(l.AccountId)).Select(l => new { l.AccountId, l.Platform }).ToListAsync(cancellationToken))
            .Select(l => (l.AccountId, l.Platform)).ToHashSet();
        var staffNames = await StaffNamesAsync(db, rows.Select(r => r.CreatedBy), cancellationToken);
        return rows.Select(r => new StaffSocialRestrictionRow(r.AccountId, names.GetValueOrDefault(r.AccountId), links.Contains((r.AccountId, r.Platform)),
            new StaffSocialRestrictionView(r.Id, r.Platform, r.ReasonCode, r.Note, staffNames.GetValueOrDefault(r.CreatedBy) ?? "Staff", r.CreatedAt, null, null, null))).ToList();
    }

    private static StaffSocialLinkView Staff(SocialLink l, string? name, IReadOnlyDictionary<Guid, string> reviewers, int reports, bool restricted, int reviewDays, DateTimeOffset now) =>
        new(l.Id, l.AccountId, name, l.Platform, l.Url, l.Revision, SocialLinkPolicy.Wire(l.Status), Modes(l), l.SubmittedAt, l.ReviewedAt,
            l.ReviewedBy is { } by ? reviewers.GetValueOrDefault(by) ?? "Staff" : null, l.ReasonCode, l.Escalated, l.AppealAgainst is not null && l.AppealedRevision == l.Revision,
            l.AppealAgainst is not null && l.AppealedRevision == l.Revision ? l.AppealText : null, reports, restricted, SocialLinkPolicy.DueForReview(l, reviewDays, now));

    private static async Task<Dictionary<Guid, string>> StaffNamesAsync(SwoovrDbContext db, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        var rows = await db.Accounts.AsNoTracking().Where(a => list.Contains(a.Id)).Select(a => new { a.Id, a.RegisteredFirstName, a.RegisteredLastName, a.Email }).ToListAsync(cancellationToken);
        return rows.ToDictionary(a => a.Id, a => string.Join(" ", new[] { a.RegisteredFirstName, a.RegisteredLastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } n ? n : a.Email ?? "Staff");
    }

    public static async Task<StaffSocialLinkDetail?> DetailAsync(SwoovrDbContext db, SocialLinkStaff actor, Guid id, int reviewDays, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var link = await db.SocialLinks.AsNoTracking().Include(l => l.Modes).SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (link is null) return null;
        var decisions = await db.SocialLinkDecisions.AsNoTracking().Where(d => d.AccountId == link.AccountId && d.Platform == link.Platform).OrderByDescending(d => d.At).Take(100).ToListAsync(cancellationToken);
        var restrictions = await db.SocialPlatformRestrictions.AsNoTracking().Where(r => r.AccountId == link.AccountId && r.Platform == link.Platform).OrderByDescending(r => r.CreatedAt).ToListAsync(cancellationToken);
        var linkRef = link.Id.ToString();
        var reports = await (from r in db.Reports.AsNoTracking() where r.SubjectType == ReportSubject.SocialLink && r.SubjectRef == linkRef
                             orderby r.CreatedAt descending select new { r.Id, r.CaseId, r.CategoryId, r.CreatedAt }).Take(50).ToListAsync(cancellationToken);
        var names = await StaffNamesAsync(db, decisions.Select(d => d.ActorAccountId).Concat(restrictions.Select(r => r.CreatedBy)).Concat(restrictions.Where(r => r.LiftedBy != null).Select(r => r.LiftedBy!.Value))
            .Concat(link.ReviewedBy is { } by ? [by] : []), cancellationToken);
        var name = await db.MemberProfiles.AsNoTracking().Where(m => m.AccountId == link.AccountId).Select(m => m.DisplayName).SingleOrDefaultAsync(cancellationToken);
        var open = await db.Reports.AsNoTracking().Where(r => r.SubjectType == ReportSubject.SocialLink && r.SubjectRef == linkRef)
            .Join(db.ModerationCases.AsNoTracking().Where(c => c.Status != CaseStatus.Closed), r => r.CaseId, c => c.Id, (r, _) => r.Id).CountAsync(cancellationToken);
        var isRestricted = restrictions.Any(r => r.LiftedAt is null);
        var appealOpen = link.AppealAgainst is not null && link.AppealedRevision == link.Revision;
        return new(Staff(link, name, names, open, isRestricted, reviewDays, now),
            decisions.Select(d => new StaffSocialLinkDecisionView(d.Action, d.Revision, d.ReasonCode, d.Note, names.GetValueOrDefault(d.ActorAccountId) ?? "Staff", d.At)).ToList(),
            reports.Select(r => new StaffSocialReportView(r.Id, r.CaseId, r.CategoryId, null, link.Revision, r.CreatedAt)).ToList(),
            restrictions.Select(r => new StaffSocialRestrictionView(r.Id, r.Platform, r.ReasonCode, r.Note, names.GetValueOrDefault(r.CreatedBy) ?? "Staff", r.CreatedAt, r.LiftedAt,
                r.LiftedBy is { } l ? names.GetValueOrDefault(l) ?? "Staff" : null, r.LiftReason)).ToList(),
            !isRestricted && SocialLinkPolicy.MayDecide(actor.Admin, link.Escalated),
            !isRestricted && appealOpen && link.AppealAgainst != actor.Id && (actor.Admin || !link.Escalated && !await AppealedByAdminAsync(db, link, cancellationToken)));
    }

    /// <summary>
    /// Codex P1 on PR 885: whether the decision under appeal was made with admin authority (recorded on the decision row when it
    /// was made). An admin's decision is reviewed on appeal by another admin, never by Support, even after Escalated is cleared.
    /// </summary>
    private static Task<bool> AppealedByAdminAsync(SwoovrDbContext db, SocialLink link, CancellationToken cancellationToken) =>
        db.SocialLinkDecisions.AsNoTracking()
            .Where(d => d.LinkId == link.Id && d.Revision == link.Revision && d.ActorAccountId == link.AppealAgainst && (d.Action == "reject" || d.Action == "remove" || d.Action == "platform-disabled"))
            .OrderByDescending(d => d.At).Select(d => d.ByAdmin).FirstOrDefaultAsync(cancellationToken);

    private static readonly SocialLinkProblem Stale = new(StatusCodes.Status409Conflict, ProblemCodes.SocialLinkStale, "The member changed this link. Reload and review the latest one.");

    /// <summary>
    /// approve, reject (reason), remove (reason; unpublishes an approved link) or escalate (to an admin). Every decision names
    /// the exact revision; a stale one fails. Approving re-checks the matrix-independent rules: a website needs its owner ID
    /// Verified now, and a disabled platform can't be approved. The member gets a centre notification (no staff note).
    /// </summary>
    public static async Task<SocialLinkProblem?> DecideAsync(SwoovrDbContext db, SocialLinkStaff actor, Guid id, SocialLinkDecisionRequest? request, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (request?.Action is not ("approve" or "reject" or "remove" or "escalate")) return Bad("Choose approve, reject, remove or escalate.", ProblemCodes.InvalidRequest);
        var note = request.Note?.Trim();
        if (note is { Length: > SocialLinkPolicy.NoteMax }) return Bad("Keep the note under 1,000 characters.", ProblemCodes.InvalidRequest);
        if (request.Action is "reject" or "remove" && !SocialLinkPolicy.ValidReason(request.ReasonCode)) return Bad("Choose a reason.", ProblemCodes.InvalidRequest);
        if (request.Action == "escalate" && string.IsNullOrEmpty(note)) return Bad("Say why you're escalating it.", ProblemCodes.InvalidRequest);
        var owner = await db.SocialLinks.AsNoTracking().Where(l => l.Id == id).Select(l => (Guid?)l.AccountId).SingleOrDefaultAsync(cancellationToken);
        if (owner is null) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That link isn't there any more.");
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor.Id, [owner.Value], cancellationToken))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.ConflictOfInterest, "A conflict of interest keeps you away from this member's records.");
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, owner.Value, cancellationToken);
        var link = await db.SocialLinks.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (link is null) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That link isn't there any more.");
        if (link.Revision != request.Revision) return Stale;
        if (!SocialLinkPolicy.MayDecide(actor.Admin, link.Escalated)) return new(StatusCodes.Status403Forbidden, ProblemCodes.InvalidRequest, "An admin decides escalated links.");
        if (link.AppealAgainst is not null && link.AppealedRevision == link.Revision)
            return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This link has an appeal waiting. Decide the appeal instead.");
        var platform = SocialLinkPolicy.Find(link.Platform)!;
        if (await RestrictedAsync(db, link.AccountId, link.Platform, cancellationToken))
            return new(StatusCodes.Status409Conflict, ProblemCodes.SocialPlatformDisabled, "This platform is disabled for the member. Reinstate it first.");
        switch (request.Action)
        {
            case "approve":
                if (link.Status is not (SocialLinkStatus.Pending or SocialLinkStatus.Approved))
                    return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Only a waiting link (or a re-review of an approved one) can be approved.");
                if (platform.Website && !IdVerificationPolicy.Current(await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == link.AccountId, cancellationToken)))
                    return new(StatusCodes.Status409Conflict, ProblemCodes.IdVerificationRequired, "The member isn't ID Verified now, so a website can't be approved.");
                (link.Status, link.ApprovedRevision, link.ReasonCode, link.Escalated) = (SocialLinkStatus.Approved, link.Revision, null, false);
                break;
            case "reject":
                if (link.Status != SocialLinkStatus.Pending) return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Only a waiting link can be rejected. Remove an approved one.");
                (link.Status, link.ApprovedRevision, link.ReasonCode, link.Escalated) = (SocialLinkStatus.Rejected, null, request.ReasonCode, false);
                break;
            case "remove":
                if (link.Status != SocialLinkStatus.Approved) return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "Only an approved link can be removed.");
                (link.Status, link.ApprovedRevision, link.ReasonCode, link.Escalated) = (SocialLinkStatus.Removed, null, request.ReasonCode, false);
                break;
            default:
                if (link.Escalated) return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "This link is already escalated.");
                link.Escalated = true;
                break;
        }
        if (request.Action != "escalate") (link.ReviewedAt, link.ReviewedBy) = (now, actor.Id);
        link.UpdatedAt = now;
        db.SocialLinkDecisions.Add(new SocialLinkDecision { Id = Guid.NewGuid(), LinkId = link.Id, AccountId = link.AccountId, Platform = link.Platform, Revision = link.Revision,
            Action = request.Action, ReasonCode = request.Action is "reject" or "remove" ? request.ReasonCode : null, Note = string.IsNullOrEmpty(note) ? null : note, ActorAccountId = actor.Id, ByAdmin = actor.Admin, At = now });
        Audit.Record(db, now, actor.Id, "account", "social-link." + request.Action, "social-link", link.Id.ToString(), link.Platform + ":" + link.Revision);
        if (request.Action != "escalate") Notify(db, link, now);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return Stale; }
        return null;
    }

    /// <summary>A second human review: uphold or overturn, by anyone authorised but the reviewer whose decision is appealed (and Admin when that was an admin).</summary>
    public static async Task<SocialLinkProblem?> DecideAppealAsync(SwoovrDbContext db, SocialLinkStaff actor, Guid id, SocialLinkAppealDecision? request, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (request?.Outcome is not ("uphold" or "overturn")) return Bad("Choose uphold or overturn.", ProblemCodes.InvalidRequest);
        var note = request.Note?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > SocialLinkPolicy.NoteMax) return Bad("Record a note (up to 1,000 characters).", ProblemCodes.InvalidRequest);
        var owner = await db.SocialLinks.AsNoTracking().Where(l => l.Id == id).Select(l => (Guid?)l.AccountId).SingleOrDefaultAsync(cancellationToken);
        if (owner is null) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That link isn't there any more.");
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor.Id, [owner.Value], cancellationToken))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.ConflictOfInterest, "A conflict of interest keeps you away from this member's records.");
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, owner.Value, cancellationToken);
        var link = await db.SocialLinks.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (link is null) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That link isn't there any more.");
        if (link.Revision != request.Revision) return Stale;
        if (link.AppealAgainst is not { } against || link.AppealedRevision != link.Revision) return new(StatusCodes.Status409Conflict, ProblemCodes.AppealNotAllowed, "No appeal is waiting.");
        if (against == actor.Id) return new(StatusCodes.Status403Forbidden, ProblemCodes.AppealNotAllowed, "Someone other than the original reviewer decides the appeal.");
        if (link.Escalated && !actor.Admin) return new(StatusCodes.Status403Forbidden, ProblemCodes.InvalidRequest, "An admin decides escalated links.");
        if (!actor.Admin && await AppealedByAdminAsync(db, link, cancellationToken))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.AppealNotAllowed, "An admin made this decision, so another admin decides the appeal.");
        var platform = SocialLinkPolicy.Find(link.Platform)!;
        if (await RestrictedAsync(db, link.AccountId, link.Platform, cancellationToken))
            return new(StatusCodes.Status409Conflict, ProblemCodes.SocialPlatformDisabled, "This platform is disabled for the member. Reinstate it first.");
        if (request.Outcome == "overturn")
        {
            if (platform.Website && !IdVerificationPolicy.Current(await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == link.AccountId, cancellationToken)))
                return new(StatusCodes.Status409Conflict, ProblemCodes.IdVerificationRequired, "The member isn't ID Verified now, so a website can't be approved.");
            (link.Status, link.ApprovedRevision, link.ReasonCode) = (SocialLinkStatus.Approved, link.Revision, null);
        }
        // The appeal is decided either way; AppealedRevision stays, so the same revision can't be appealed twice.
        (link.AppealAgainst, link.ReviewedAt, link.ReviewedBy, link.UpdatedAt, link.Escalated) = (null, now, actor.Id, now, false);
        var action = request.Outcome == "overturn" ? "appeal-overturned" : "appeal-upheld";
        db.SocialLinkDecisions.Add(new SocialLinkDecision { Id = Guid.NewGuid(), LinkId = link.Id, AccountId = link.AccountId, Platform = link.Platform, Revision = link.Revision,
            Action = action, ReasonCode = link.ReasonCode, Note = note, ActorAccountId = actor.Id, ByAdmin = actor.Admin, At = now });
        Audit.Record(db, now, actor.Id, "account", "social-link." + action, "social-link", link.Id.ToString(), link.Platform + ":" + link.Revision);
        Notify(db, link, now);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return Stale; }
        return null;
    }

    /// <summary>
    /// Disables one platform for one member in every mode at once, independently of any link: its link stops showing
    /// everywhere (it is unpublished as removed) and the member can't add, change, resubmit or appeal it while this stands.
    /// </summary>
    public static async Task<SocialLinkProblem?> DisableAsync(SwoovrDbContext db, SocialLinkStaff actor, Guid account, string platformId, SocialPlatformRestrictionRequest? request,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (SocialLinkPolicy.Find(platformId) is not { } platform) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That platform isn't supported.");
        if (!SocialLinkPolicy.ValidReason(request?.ReasonCode)) return Bad("Choose a reason.", ProblemCodes.InvalidRequest);
        var note = request!.Note?.Trim();
        if (note is { Length: > SocialLinkPolicy.NoteMax }) return Bad("Keep the note under 1,000 characters.", ProblemCodes.InvalidRequest);
        if (!await db.Accounts.AnyAsync(a => a.Id == account && a.Realm == AccountRealm.Members, cancellationToken)) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidRequest, "No such member.");
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor.Id, [account], cancellationToken))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.ConflictOfInterest, "A conflict of interest keeps you away from this member's records.");
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        if (await RestrictedAsync(db, account, platform.Id, cancellationToken)) return new(StatusCodes.Status409Conflict, ProblemCodes.SocialPlatformDisabled, "It's already disabled.");
        db.SocialPlatformRestrictions.Add(new SocialPlatformRestriction { Id = Guid.NewGuid(), AccountId = account, Platform = platform.Id, ReasonCode = request.ReasonCode!,
            Note = string.IsNullOrEmpty(note) ? null : note, CreatedBy = actor.Id, CreatedAt = now });
        if (await db.SocialLinks.SingleOrDefaultAsync(l => l.AccountId == account && l.Platform == platform.Id, cancellationToken) is { } link)
        {
            if (link.Status is SocialLinkStatus.Approved or SocialLinkStatus.Pending)
                (link.Status, link.ApprovedRevision, link.ReasonCode, link.ReviewedAt, link.ReviewedBy) = (SocialLinkStatus.Removed, null, request.ReasonCode, now, actor.Id);
            (link.AppealAgainst, link.Escalated, link.UpdatedAt) = (null, false, now);
            db.SocialLinkDecisions.Add(new SocialLinkDecision { Id = Guid.NewGuid(), LinkId = link.Id, AccountId = account, Platform = platform.Id, Revision = link.Revision,
                Action = "platform-disabled", ReasonCode = request.ReasonCode, Note = string.IsNullOrEmpty(note) ? null : note, ActorAccountId = actor.Id, ByAdmin = actor.Admin, At = now });
            Notify(db, link, now);
        }
        Audit.Record(db, now, actor.Id, "account", "social-platform.disabled", "account", account.ToString(), platform.Id);
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    /// <summary>Staff reinstatement with a reason (Trust &amp; Safety or Admin, DEFAULT). Nothing is republished: a link needs a fresh human approval.</summary>
    public static async Task<SocialLinkProblem?> ReinstateAsync(SwoovrDbContext db, SocialLinkStaff actor, Guid account, string platformId, string? reason, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!actor.MayReinstate) return new(StatusCodes.Status403Forbidden, ProblemCodes.InvalidRequest, "Trust & Safety or an admin reinstates a platform.");
        if (SocialLinkPolicy.Find(platformId) is not { } platform) return new(StatusCodes.Status404NotFound, ProblemCodes.InvalidSocialLink, "That platform isn't supported.");
        var why = reason?.Trim();
        if (string.IsNullOrEmpty(why) || why.Length > SocialLinkPolicy.NoteMax) return Bad("Record a reason (up to 1,000 characters).", ProblemCodes.InvalidRequest);
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor.Id, [account], cancellationToken))
            return new(StatusCodes.Status403Forbidden, ProblemCodes.ConflictOfInterest, "A conflict of interest keeps you away from this member's records.");
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        var restriction = await db.SocialPlatformRestrictions.SingleOrDefaultAsync(r => r.AccountId == account && r.Platform == platform.Id && r.LiftedAt == null, cancellationToken);
        if (restriction is null) return new(StatusCodes.Status409Conflict, ProblemCodes.InvalidRequest, "That platform isn't disabled.");
        (restriction.LiftedAt, restriction.LiftedBy, restriction.LiftReason) = (now, actor.Id, why);
        if (await db.SocialLinks.SingleOrDefaultAsync(l => l.AccountId == account && l.Platform == platform.Id, cancellationToken) is { } link)
        {
            // Nothing is republished; an unpublished link is released from its last review, so submitting again (even the same
            // address) is a fresh review rather than a dead end. No appeal then: there is nothing left to appeal.
            if (link.Status is SocialLinkStatus.Removed or SocialLinkStatus.Rejected) (link.ReviewedBy, link.AppealAgainst, link.UpdatedAt) = (null, null, now);
            db.SocialLinkDecisions.Add(new SocialLinkDecision { Id = Guid.NewGuid(), LinkId = link.Id, AccountId = account, Platform = platform.Id, Revision = link.Revision,
                Action = "platform-reinstated", Note = why, ActorAccountId = actor.Id, ByAdmin = actor.Admin, At = now });
        }
        Audit.Record(db, now, actor.Id, "account", "social-platform.reinstated", "account", account.ToString(), platform.Id);
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    /// <summary>One centre item per link (updated in place), opening the member's profile editor at Social links. No URL, reason or note in it.</summary>
    private static void Notify(SwoovrDbContext db, SocialLink link, DateTimeOffset now)
    {
        var key = "social-link:" + Guid.NewGuid().ToString("N");
        db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = link.AccountId, Kind = NotificationKind.SocialLinkDecision, SubjectId = link.Id, DedupeKey = key,
            CreatedAt = now, UpdatedAt = now });
    }
}
