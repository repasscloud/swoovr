using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Billing;

/// <summary>
/// Issue 797 (D568; B069, B117): the staff side of billing. Every route needs the Billing role; a change also needs its own
/// permission, a recent sign-in with MFA, a reason and a confirmation. While billing is switched off (B127) none of them exist.
/// </summary>
public static class BillingStaffEndpoints
{
    public const int PageSize = 100;

    public static void Map(WebApplication app)
    {
        var billing = app.MapGroup("/api/admin/billing").RequireAuthorization();
        billing.MapGet("/refund-requests", ListAsync);
        billing.MapPost("/refund-requests", AskAsync);
        billing.MapPost("/refund-requests/{id:guid}/approve", ApproveAsync);
        billing.MapPost("/refund-requests/{id:guid}/reject", RejectAsync);
        billing.MapPost("/refund-requests/{id:guid}/withdraw", WithdrawAsync);
        billing.MapGet("/audit", AuditAsync);
    }

    /// <summary><see cref="BillingPermission.None"/> reads; anything else is a change.</summary>
    public static async Task<(CurrentAccount? Actor, IResult? Denied)> AuthorizeAsync(ClaimsPrincipal user, AccountResolver resolver, BillingPermission needed, CancellationToken ct)
    {
        var config = resolver.Services.GetRequiredService<IConfiguration>();
        if (!config.GetValue("Billing:Enabled", false)) return (null, Results.NotFound());
        var current = await resolver.ResolveAsync(user, ct);
        if (current is null) return (null, Results.Unauthorized());
        if (current.Account is null || resolver.Db is null) return (null, Problem(503, ProblemCodes.PersistenceUnavailable, "Accounts are unavailable."));
        await resolver.Db.Entry(current.Account).ReloadAsync(ct);
        var now = resolver.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (SessionRevocationPolicy.Refuses(current.Account.SessionsRevokedAt, current.Facts.AuthenticatedAt, user.FindFirstValue("iat"), now)) return (null, Results.Unauthorized());
        if (!current.AllowsBilling(needed)) return (null, Results.Forbid());
        if (needed == BillingPermission.None) return (current, null);
        if (!current.RecentlyAuthenticated(now)) return (null, Problem(403, ProblemCodes.StaleSession, "Sign in again with MFA before changing billing."));
        return await MfaElevationService.HasAsync(current, user, resolver.Db, config, now, ct) ? (current, null) : (null, MfaElevationService.Required());
    }

    /// <summary>Newest first. For the next page, <paramref name="before"/> is the last request of this one, so requests made at the same moment are never skipped.</summary>
    public static async Task<IResult> ListAsync(string? state, Guid? account, Guid? before, ClaimsPrincipal user, AccountResolver resolver, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.None, ct); if (denied is not null) return denied;
        // Members this person must be kept away from (D197) are left out before the page is cut.
        var hidden = await StaffAccessEndpoints.ExcludedAccountsAsync(resolver.Db!, actor!.Account!.Id, ct);
        var rows = resolver.Db!.RefundRequests.AsNoTracking().Where(r => !hidden.Contains(r.AccountId));
        if (state is not null)
        {
            if (Array.Find(Enum.GetNames<RefundRequestState>(), n => Wire(n) == state) is not { } name) return Invalid();
            var wanted = Enum.Parse<RefundRequestState>(name); rows = rows.Where(r => r.State == wanted);
        }
        if (account is { } member)
        {
            if (await StaffAccessEndpoints.ExcludedAsync(resolver.Db!, actor!.Account!.Id, [member], ct)) return StaffAccessEndpoints.Conflict();
            rows = rows.Where(r => r.AccountId == member);
        }
        if (before is { } earlier)
        {
            var last = await resolver.Db!.RefundRequests.AsNoTracking().Where(r => r.Id == earlier && !hidden.Contains(r.AccountId)).Select(r => (DateTimeOffset?)r.RequestedAt).SingleOrDefaultAsync(ct);
            if (last is not { } at) return Invalid();
            rows = rows.Where(r => r.RequestedAt < at || r.RequestedAt == at && r.Id.CompareTo(earlier) > 0);
        }
        var page = await rows.OrderByDescending(r => r.RequestedAt).ThenBy(r => r.Id).Take(PageSize).ToListAsync(ct);
        return Results.Ok(page.Select(View).ToList());
    }

    public static async Task<IResult> AskAsync(RefundAsk request, ClaimsPrincipal user, AccountResolver resolver, TimeProvider clock, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.Refunds, ct); if (denied is not null) return denied;
        return request.Confirm ? Answer(await new RefundRequests(resolver.Db!, clock).AskAsync(request.Id, request.PaymentEntryId, request.AmountMinor, request.Reason, request.CaseNumber, actor!.Account!.Id, ct)) : Invalid();
    }

    public static async Task<IResult> ApproveAsync(Guid id, RefundDecision request, ClaimsPrincipal user, AccountResolver resolver, TimeProvider clock, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.ApproveRefunds, ct); if (denied is not null) return denied;
        return request.Confirm ? Answer(await new RefundRequests(resolver.Db!, clock).ApproveAsync(id, request.Reason, actor!.Account!.Id, actor.IsRootAdmin, ct)) : Invalid();
    }

    public static async Task<IResult> RejectAsync(Guid id, RefundDecision request, ClaimsPrincipal user, AccountResolver resolver, TimeProvider clock, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.ApproveRefunds, ct); if (denied is not null) return denied;
        return request.Confirm ? Answer(await new RefundRequests(resolver.Db!, clock).RejectAsync(id, request.Reason, actor!.Account!.Id, ct)) : Invalid();
    }

    public static async Task<IResult> WithdrawAsync(Guid id, RefundDecision request, ClaimsPrincipal user, AccountResolver resolver, TimeProvider clock, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.Refunds, ct); if (denied is not null) return denied;
        return request.Confirm ? Answer(await new RefundRequests(resolver.Db!, clock).WithdrawAsync(id, request.Reason, actor!.Account!.Id, ct)) : Invalid();
    }

    public static async Task<IResult> AuditAsync(Guid? account, long? before, ClaimsPrincipal user, AccountResolver resolver, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.None, ct); if (denied is not null) return denied;
        // Members this person must be kept away from (D197) are left out before the page is cut.
        var hidden = await StaffAccessEndpoints.ExcludedAccountsAsync(resolver.Db!, actor!.Account!.Id, ct);
        var rows = resolver.Db!.BillingAudit.AsNoTracking().Where(r => !hidden.Contains(r.AccountId));
        if (account is { } member)
        {
            if (await StaffAccessEndpoints.ExcludedAsync(resolver.Db!, actor!.Account!.Id, [member], ct)) return StaffAccessEndpoints.Conflict();
            rows = rows.Where(a => a.AccountId == member);
        }
        if (before is { } earlier) rows = rows.Where(a => a.Id < earlier);
        var page = await rows.OrderByDescending(a => a.Id).Take(PageSize).ToListAsync(ct);
        return Results.Ok(page.Select(a => new BillingAuditView(a.Id, a.At, a.ActorAccountId, a.AccountId, a.Action, a.RefundRequestId, a.Reason, a.CaseNumber,
            a.Before is null ? null : Wire(a.Before), Wire(a.After), a.Currency, a.AmountMinor, a.SoleApprover, a.ProviderReference)).ToList());
    }

    private static IResult Answer((RefundOutcome Outcome, RefundRequest? Request) result) => result.Outcome switch
    {
        RefundOutcome.Done => Results.Ok(View(result.Request!)),
        RefundOutcome.NotFound => Results.NotFound(),
        RefundOutcome.TooMuch => Problem(409, ProblemCodes.RefundTooMuch, "That is more than is left of this payment."),
        RefundOutcome.Changed => Problem(409, ProblemCodes.RecordChanged, "This refund request changed. Reload before trying again."),
        RefundOutcome.Forbidden => Problem(403, ProblemCodes.RefundNeedsAnother, "Another person must decide this refund."),
        RefundOutcome.Conflict => StaffAccessEndpoints.Conflict(),
        _ => Invalid(),
    };

    private static RefundRequestView View(RefundRequest r) => new(r.Id, r.AccountId, r.PaymentEntryId, r.Currency, r.AmountMinor, r.Reason, r.CaseNumber, r.AudMinor, r.AudRate, Wire(r.RateSource.ToString()),
        r.ApprovalNeeded, Wire(r.State.ToString()), r.RequestedBy, r.RequestedAt, r.DecidedBy, r.DecidedAt, r.SoleApprover);
    private static string Wire(string name) => char.ToLowerInvariant(name[0]) + name[1..];
    private static IResult Invalid() => Problem(400, ProblemCodes.InvalidRequest, "Check the amount, reason, support case and confirmation.");
}
