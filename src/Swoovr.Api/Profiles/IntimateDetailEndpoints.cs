using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>
/// D473 part 2 (#663 §2, notice 0.23): the member's intimate details state, their separate consent to adding them (and its
/// withdrawal, which removes every intimate detail at once), and their "Show me intimate details" switch for viewing other
/// members' (Dating). The consent and the switch are independent of each other, of the sensitive identity consent, of
/// Receive explicit media (D428) and of the notice acknowledgement. Nothing here logs, audits or reports a detail's value.
/// </summary>
public static class IntimateDetailEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/me/intimate-details", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            return Results.Ok(await StateAsync(accounts.Db!, RestrictedDetails.From(accounts.Services), current!.Profile!, cancellationToken));
        });
        // Consent is given in its own dialog, with an unticked box: Agree must be true.
        api.MapPut("/me/intimate-details/consent", async (RestrictedConsentRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var restricted = RestrictedDetails.From(accounts.Services);
            if (!restricted.IntimateEnabled) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownProfileDetail, "Those profile details aren't available.");
            if (request?.Agree != true) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Tick the box to agree, or choose Not now.");
            var profile = current!.Profile!;
            // DEFAULT: only an ID Verified member can add intimate details, so only they are asked to agree to it.
            if (!IntimateDetailPolicy.IdVerified(profile))
                return Problem(StatusCodes.Status403Forbidden, ProblemCodes.IdVerificationRequired, "Only ID Verified members can add intimate details.");
            await RestrictedDetailEndpoints.GrantAsync(accounts.Db!, profile.AccountId, clock.GetUtcNow(), cancellationToken, RestrictedDetailConsents.Intimate);
            return Results.Ok(await StateAsync(accounts.Db!, restricted, profile, cancellationToken));
        });
        // Withdrawal always works, flag on or off, verified or not, and removes every intimate detail at once.
        api.MapDelete("/me/intimate-details/consent", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var profile = current!.Profile!;
            await RestrictedDetailEndpoints.WithdrawAsync(accounts.Db!, profile.AccountId, clock.GetUtcNow(), cancellationToken, RestrictedDetailConsents.Intimate, RestrictedDetails.From(accounts.Services));
            return Results.Ok(await StateAsync(accounts.Db!, RestrictedDetails.From(accounts.Services), profile, cancellationToken));
        });
        // "Show me intimate details" (Dating): on needs the flag and ID Verified now; off always works.
        api.MapPut("/me/intimate-details/viewing", async (IntimateViewingUpdate? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            if (request is null) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Choose on or off.");
            var (db, restricted) = (accounts.Db!, RestrictedDetails.From(accounts.Services));
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == current!.Profile!.AccountId, cancellationToken);
            var refusal = await SetViewingAsync(db, restricted, profile, request.Show, clock.GetUtcNow(), cancellationToken);
            return refusal ?? Results.Ok(await StateAsync(db, restricted, profile, cancellationToken));
        });
    }

    /// <summary>Sets "Show me intimate details"; a problem when it can't be turned on (flag off, not ID Verified now).</summary>
    public static async Task<IResult?> SetViewingAsync(SwoovrDbContext db, RestrictedDetails restricted, MemberProfile profile, bool show, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (show && !restricted.IntimateEnabled) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownProfileDetail, "Those profile details aren't available.");
        if (show && !IntimateDetailPolicy.IdVerified(profile))
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.IdVerificationRequired, "Only ID Verified members can see intimate details.");
        if (profile.ShowIntimateDetails == show) return null;
        profile.ShowIntimateDetails = show;
        // Ids only (no detail): the switch is the member's own preference, never shown to anyone else.
        Audit.Record(db, now, profile.AccountId, "account", "profile.intimate-viewing.changed", "account", profile.AccountId.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    public static async Task<IntimateDetailState> StateAsync(SwoovrDbContext db, RestrictedDetails restricted, MemberProfile profile, CancellationToken cancellationToken)
    {
        var consent = await RestrictedDetailEndpoints.ActiveAsync(db, profile.AccountId, cancellationToken, RestrictedDetailConsents.Intimate);
        var show = await db.MemberProfiles.AsNoTracking().Where(p => p.AccountId == profile.AccountId).Select(p => p.ShowIntimateDetails).SingleAsync(cancellationToken);
        return new(restricted.IntimateEnabled, IntimateDetailPolicy.IdVerified(profile), consent is not null, consent?.GrantedAt, consent?.NoticeVersion,
            restricted.IntimateEnabled && show && IntimateDetailPolicy.IdVerified(profile), show);
    }

    /// <summary>
    /// The profile view's decision for one viewer and one profile shown to them (blocks, reach and modes already passed):
    /// who may see the publisher's intimate details, or null for nobody (IntimateDetailPolicy.Audience). Live sanctions are
    /// read for both, so a restriction applies at once; "connected" is an accepted, unended Dating connection now.
    /// </summary>
    public static async Task<IntimateAudience?> AudienceAsync(SwoovrDbContext db, RestrictedDetails restricted, MemberProfile viewer, Enforcement viewerEnforcement,
        MemberProfile publisher, IReadOnlyCollection<string> shownModes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!restricted.IntimateEnabled || !shownModes.Contains(IntimateDetailPolicy.Mode)) return null;
        var sanctions = await db.Sanctions.AsNoTracking().Where(s => s.AccountId == publisher.AccountId && s.LiftedAt == null).ToListAsync(cancellationToken);
        var (low, high) = ConnectionRequest.Pair(viewer.AccountId, publisher.AccountId);
        var connected = await db.ConnectionRequests.AnyAsync(r => r.PairLow == low && r.PairHigh == high && r.ModeId == IntimateDetailPolicy.Mode
            && r.Status == ConnectionRequestStatus.Accepted && r.EndedAt == null, cancellationToken);
        // A block either way (checked again here, though the profile view already refuses one) means nothing intimate.
        if (await db.Blocks.AnyAsync(b => b.BlockerAccountId == viewer.AccountId && b.BlockedAccountId == publisher.AccountId
                || b.BlockerAccountId == publisher.AccountId && b.BlockedAccountId == viewer.AccountId, cancellationToken)) return null;
        return IntimateDetailPolicy.Audience(true, true, viewer, viewerEnforcement, publisher, Enforcement.For(sanctions, now), connected);
    }
}
