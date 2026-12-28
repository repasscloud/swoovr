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
        billing.MapPost("/find", FindAsync);
        app.MapGet("/api/admin/accounts/{id:guid}/billing", MemberAsync).RequireAuthorization();
    }

    /// <summary><see cref="BillingPermission.None"/> reads; anything else is a change. <paramref name="orSupport"/> lets Support and Admin in too, for what they may read (D575).</summary>
    public static async Task<(CurrentAccount? Actor, IResult? Denied)> AuthorizeAsync(ClaimsPrincipal user, AccountResolver resolver, BillingPermission needed, CancellationToken ct, bool orSupport = false)
    {
        var config = resolver.Services.GetRequiredService<IConfiguration>();
        if (!config.GetValue("Billing:Enabled", false)) return (null, Results.NotFound());
        var current = await resolver.ResolveAsync(user, ct);
        if (current is null) return (null, Results.Unauthorized());
        if (current.Account is null || resolver.Db is null) return (null, Problem(503, ProblemCodes.PersistenceUnavailable, "Accounts are unavailable."));
        await resolver.Db.Entry(current.Account).ReloadAsync(ct);
        var now = resolver.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (SessionRevocationPolicy.Refuses(current.Account.SessionsRevokedAt, current.Facts.AuthenticatedAt, user.FindFirstValue("iat"), now)) return (null, Results.Unauthorized());
        if (!current.AllowsBilling(needed) && !(orSupport && (current.Allows(AccountRole.Support) || current.Allows(AccountRole.Admin)))) return (null, Results.Forbid());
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
        // Test and live records can share a database: only this host's side is listed, as everywhere in billing (D575).
        var (db, here) = (resolver.Db!, resolver.Services.GetRequiredService<IBillingProvider>().Environment);
        var rows = db.RefundRequests.AsNoTracking().Where(r => !hidden.Contains(r.AccountId) && db.FinancialEntries.Any(e => e.Id == r.PaymentEntryId && e.Environment == here));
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

    /// <summary>
    /// D575 (issue 803): one member's billing. Support and Admin learn the plan, who bills it, its state and how long it is paid for, to
    /// answer a member; amounts, payments, refunds and provider references are for the Billing role.
    /// </summary>
    public static async Task<IResult> MemberAsync(Guid id, ClaimsPrincipal user, AccountResolver resolver, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.None, ct, orSupport: true); if (denied is not null) return denied;
        var (db, here, detailed) = (resolver.Db!, resolver.Services.GetRequiredService<IBillingProvider>().Environment, actor!.AllowsBilling(BillingPermission.None));
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor.Account!.Id, [id], ct)) return StaffAccessEndpoints.Conflict();
        // A deleted account's row goes after two years (D170); its financial records stay.
        if (!await db.Accounts.AnyAsync(a => a.Id == id && a.Realm == AccountRealm.Members, ct) && !await db.BillingCustomers.AnyAsync(c => c.AccountId == id && c.Environment == here, ct)) return Results.NotFound();
        var subscriptions = await db.BillingSubscriptions.AsNoTracking().Where(s => s.AccountId == id && s.Environment == here).ToListAsync(ct);
        var customers = detailed ? await db.BillingCustomers.AsNoTracking().Where(c => c.AccountId == id && c.Environment == here).OrderBy(c => c.CreatedAt).ToListAsync(ct) : [];
        var entries = detailed ? await db.FinancialEntries.AsNoTracking().Where(e => e.AccountId == id && e.Environment == here).OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.RecordedAt).Take(PageSize).ToListAsync(ct) : [];
        return Results.Ok(new StaffBillingView(id, detailed,
            subscriptions.OrderBy(s => s.State is BillingState.Active or BillingState.PastDue ? 0 : 1).ThenByDescending(s => s.CreatedAt).Select(s => new StaffSubscriptionView(s.Id, AccountEndpoints.Wire(s.Provider), AccountEndpoints.Wire(s.Tier), AccountEndpoints.Wire(s.State),
                s.Renews, s.PaidThrough, detailed ? AccountEndpoints.Wire(s.Interval) : null, detailed ? s.Currency : null, detailed ? s.PriceMinor : null, detailed ? s.ProviderSubscriptionId : null, detailed ? s.CreatedAt : null)).ToList(),
            customers.Select(c => new StaffCustomerView(AccountEndpoints.Wire(c.Provider), c.ProviderCustomerId)).ToList(),
            entries.Select(e => new StaffBillingEntryView(e.Id, AccountEndpoints.Wire(e.Kind), e.OccurredAt, e.Currency, e.AmountMinor, e.TaxMinor, AccountEndpoints.Wire(e.Provider), e.ProviderReference, e.OriginalEntryId)).ToList()));
    }

    /// <summary>
    /// D575: the Billing role has no member search, so it finds one member by an exact account id, email or provider reference (customer,
    /// subscription, payment, refund or dispute). It answers with the account id only.
    /// </summary>
    public static async Task<IResult> FindAsync(StaffBillingSearch request, ClaimsPrincipal user, AccountResolver resolver, CancellationToken ct)
    {
        var (actor, denied) = await AuthorizeAsync(user, resolver, BillingPermission.None, ct); if (denied is not null) return denied;
        var (db, here, asked) = (resolver.Db!, resolver.Services.GetRequiredService<IBillingProvider>().Environment, request.Query?.Trim() ?? "");
        if (asked.Length is 0 or > FinancialEntry.ReferenceMax) return Problem(400, ProblemCodes.InvalidRequest, "Enter an account ID, an email address or a payment provider's reference.");
        Guid? found = null;
        if (Guid.TryParse(asked, out var id))
            found = await db.Accounts.AnyAsync(a => a.Id == id && a.Realm == AccountRealm.Members, ct) || await db.BillingCustomers.AnyAsync(c => c.AccountId == id && c.Environment == here, ct) ? id : null;
        else if (EmailAddress.Normalise(asked) is { } email)
        {
            // An email address isn't unique, so two matches are never answered with one of them.
            var matches = await db.Accounts.Where(a => a.Realm == AccountRealm.Members && a.Email == email && a.Status != AccountStatus.Deleted).Select(a => a.Id).Take(2).ToListAsync(ct);
            if (matches.Count > 1) return Problem(409, ProblemCodes.BillingSharedEmail, "More than one member has this email address. Use the account ID or a payment provider's reference.");
            found = matches.Count == 1 ? matches[0] : null;
        }
        else
            found = await db.BillingCustomers.Where(c => c.Environment == here && c.ProviderCustomerId == asked).Select(c => (Guid?)c.AccountId).FirstOrDefaultAsync(ct)
                ?? await db.BillingSubscriptions.Where(s => s.Environment == here && s.ProviderSubscriptionId == asked).Select(s => (Guid?)s.AccountId).FirstOrDefaultAsync(ct)
                ?? await db.FinancialEntries.Where(e => e.Environment == here && e.ProviderReference == asked).Select(e => (Guid?)e.AccountId).FirstOrDefaultAsync(ct);
        if (found is not { } account) return Results.NotFound();
        return await StaffAccessEndpoints.ExcludedAsync(db, actor!.Account!.Id, [account], ct) ? StaffAccessEndpoints.Conflict() : Results.Ok(new StaffBillingFound(account));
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
