using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Billing;

public enum RefundOutcome { Done, NotFound, Invalid, TooMuch, Changed, Forbidden, Conflict }

/// <summary>
/// Issue 797 (D568; B069–B074): asks for, approves, rejects and withdraws refunds. It sends nothing: #798 does, and only for an
/// approved request. Every step holds the member's account lock, so requests made at the same moment are added up one after
/// another, and saves its audit entry with the change. The caller checks the permission and the sign-in.
/// </summary>
public sealed class RefundRequests(SwoovrDbContext db, TimeProvider clock)
{
    public async Task<(RefundOutcome Outcome, RefundRequest? Request)> AskAsync(Guid id, Guid paymentEntry, long amountMinor, string reason, string caseNumber, Guid actor, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty || amountMinor <= 0 || !StaffAccountEndpoints.ValidReason(reason) || !RefundPolicy.ValidCase(caseNumber)) return (RefundOutcome.Invalid, null);
        var payment = await db.FinancialEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == paymentEntry && e.Kind == FinancialEntryKind.Payment, cancellationToken);
        if (payment is null) return (RefundOutcome.NotFound, null);
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor, [payment.AccountId], cancellationToken)) return (RefundOutcome.Conflict, null);
        Money amount;
        try { amount = new(amountMinor, payment.Currency); } catch (ArgumentException) { return (RefundOutcome.Invalid, null); }
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, payment.AccountId, cancellationToken);
        // The id comes from the form, so a repeated submission finds its own request instead of making another.
        if (await db.RefundRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken) is { } existing)
            return existing.PaymentEntryId == paymentEntry && existing.AmountMinor == amountMinor && existing.RequestedBy == actor && existing.Reason == reason && existing.CaseNumber == caseNumber
                ? (RefundOutcome.Done, existing) : (RefundOutcome.Changed, null);
        if (await LeftAsync(payment, null, cancellationToken) < amount.Minor) return (RefundOutcome.TooMuch, null);
        var now = clock.GetUtcNow();
        // The approved catalogue's rates join with #791; until then a payment that didn't settle in AUD always needs approval.
        var (aud, rate, source) = RefundPolicy.ToAud(amount, payment, cataloguePerAud: null);
        var approval = RefundPolicy.NeedsApproval(aud, await RecentAsync(payment.AccountId, now, cancellationToken));
        var request = new RefundRequest
        {
            Id = id, PaymentEntryId = payment.Id, CustomerId = payment.CustomerId, AccountId = payment.AccountId, Currency = amount.Currency, AmountMinor = amount.Minor, Reason = reason, CaseNumber = caseNumber,
            AudMinor = aud, AudRate = rate, RateSource = source, ApprovalNeeded = approval, State = approval ? RefundRequestState.AwaitingApproval : RefundRequestState.Approved, RequestedBy = actor, RequestedAt = now,
        };
        db.RefundRequests.Add(request);
        db.BillingAudit.Add(BillingAuditEntry.For(request, actor, "refund.requested", reason, null, payment.ProviderReference, now));
        await db.SaveChangesAsync(cancellationToken);
        return (RefundOutcome.Done, request);
    }

    public Task<(RefundOutcome Outcome, RefundRequest? Request)> ApproveAsync(Guid id, string reason, Guid actor, bool root, CancellationToken cancellationToken) =>
        DecideAsync(id, reason, actor, "refund.approved", RefundRequestState.Approved, async (request, payment) =>
        {
            if (request.State != RefundRequestState.AwaitingApproval) return RefundOutcome.Changed;
            if (RefundPolicy.Approves(actor, root, request.RequestedBy, await AnotherApproverAsync(request, actor, cancellationToken)) is not { } alone) return RefundOutcome.Forbidden;
            // Money may have gone back another way since it was asked for.
            if (await LeftAsync(payment, request.Id, cancellationToken) < request.AmountMinor) return RefundOutcome.TooMuch;
            request.SoleApprover = alone;
            return RefundOutcome.Done;
        }, cancellationToken);

    /// <summary>Another person's request; the person who asked withdraws it instead.</summary>
    public Task<(RefundOutcome Outcome, RefundRequest? Request)> RejectAsync(Guid id, string reason, Guid actor, CancellationToken cancellationToken) =>
        DecideAsync(id, reason, actor, "refund.rejected", RefundRequestState.Rejected, (request, _) => Task.FromResult(
            request.State != RefundRequestState.AwaitingApproval ? RefundOutcome.Changed : request.RequestedBy == actor ? RefundOutcome.Forbidden : RefundOutcome.Done), cancellationToken);

    /// <summary>Only the person who asked, and only before it is sent.</summary>
    public Task<(RefundOutcome Outcome, RefundRequest? Request)> WithdrawAsync(Guid id, string reason, Guid actor, CancellationToken cancellationToken) =>
        DecideAsync(id, reason, actor, "refund.withdrawn", RefundRequestState.Withdrawn, async (request, _) =>
            request.RequestedBy != actor ? RefundOutcome.Forbidden
            : request.State is not (RefundRequestState.AwaitingApproval or RefundRequestState.Approved) || await db.BillingOperations.AnyAsync(o => o.Id == request.Id, cancellationToken) ? RefundOutcome.Changed
            : RefundOutcome.Done, cancellationToken);

    private async Task<(RefundOutcome, RefundRequest?)> DecideAsync(Guid id, string reason, Guid actor, string action, RefundRequestState state,
        Func<RefundRequest, FinancialEntry, Task<RefundOutcome>> rule, CancellationToken cancellationToken)
    {
        if (!StaffAccountEndpoints.ValidReason(reason)) return (RefundOutcome.Invalid, null);
        if (await db.RefundRequests.AsNoTracking().Where(r => r.Id == id).Select(r => (Guid?)r.AccountId).SingleOrDefaultAsync(cancellationToken) is not { } account) return (RefundOutcome.NotFound, null);
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor, [account], cancellationToken)) return (RefundOutcome.Conflict, null);
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, account, cancellationToken);
        var request = await db.RefundRequests.SingleAsync(r => r.Id == id, cancellationToken);
        await db.Entry(request).ReloadAsync(cancellationToken);
        var payment = await db.FinancialEntries.AsNoTracking().SingleAsync(e => e.Id == request.PaymentEntryId, cancellationToken);
        var outcome = await rule(request, payment);
        if (outcome != RefundOutcome.Done) return (outcome, null);
        var (before, now) = (request.State, clock.GetUtcNow());
        (request.State, request.DecidedBy, request.DecidedAt) = (state, actor, now);
        db.BillingAudit.Add(BillingAuditEntry.For(request, actor, action, reason, before, payment.ProviderReference, now));
        await db.SaveChangesAsync(cancellationToken);
        return (RefundOutcome.Done, request);
    }

    /// <summary>What is left of a payment after refunds already made, open or lost disputes and refunds asked for, other than <paramref name="except"/>.</summary>
    private async Task<long> LeftAsync(FinancialEntry payment, Guid? except, CancellationToken cancellationToken)
    {
        var made = await UnrequestedAsync(payment.AccountId, null, payment.Id, cancellationToken);
        // Money the bank has already taken back can't also be refunded, except what a won dispute returned.
        var disputes = db.FinancialEntries.Where(d => d.OriginalEntryId == payment.Id && d.Kind == FinancialEntryKind.Dispute);
        var disputed = -await disputes.SumAsync(d => d.AmountMinor, cancellationToken)
            - await db.FinancialEntries.Where(w => w.Kind == FinancialEntryKind.DisputeReversal && disputes.Any(d => d.Id == w.OriginalEntryId)).SumAsync(w => w.AmountMinor, cancellationToken);
        var asked = await db.RefundRequests.Where(r => r.PaymentEntryId == payment.Id && r.Id != except && (r.State == RefundRequestState.AwaitingApproval || r.State == RefundRequestState.Approved))
            .SumAsync(r => r.AmountMinor, cancellationToken);
        return payment.AmountMinor - asked - disputed - made.Sum(e => Math.Abs(e.AmountMinor));
    }

    /// <summary>
    /// Every refund to the member in the window, in Australian cents. A request counts from when it was asked for, while it is
    /// still to be sent, and for 30 days after it was; refunds made another way count from their own date.
    /// </summary>
    private async Task<List<long?>> RecentAsync(Guid account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - RefundPolicy.Window;
        var sent = from o in db.BillingOperations
                   join e in db.FinancialEntries on new { o.Provider, o.Environment, Reference = o.ProviderReference } equals new { e.Provider, e.Environment, Reference = (string?)e.ProviderReference }
                   where e.AccountId == account && e.Kind == FinancialEntryKind.Refund
                   select new { o.Id, e.OccurredAt };
        var amounts = await db.RefundRequests.Where(r => r.AccountId == account && (r.State == RefundRequestState.AwaitingApproval || r.State == RefundRequestState.Approved)
                && (r.RequestedAt > since || !sent.Any(s => s.Id == r.Id) || sent.Any(s => s.Id == r.Id && s.OccurredAt > since)))
            .Select(r => r.AudMinor).ToListAsync(cancellationToken);
        amounts.AddRange((await UnrequestedAsync(account, since, null, cancellationToken)).Select(e => e.Currency == "AUD" ? e.AmountMinor : e.SettlementCurrency == "AUD" ? e.SettlementMinor : null));
        return amounts;
    }

    /// <summary>Ledger refunds that didn't come from a request, such as one made in the provider's own dashboard. A sent request counts once, as the request.</summary>
    private Task<List<FinancialEntry>> UnrequestedAsync(Guid account, DateTimeOffset? since, Guid? payment, CancellationToken cancellationToken) =>
        db.FinancialEntries.AsNoTracking().Where(e => e.AccountId == account && e.Kind == FinancialEntryKind.Refund && (since == null || e.OccurredAt > since) && (payment == null || e.OriginalEntryId == payment)
            && !db.BillingOperations.Any(o => o.Provider == e.Provider && o.Environment == e.Environment && o.ProviderReference == e.ProviderReference && db.RefundRequests.Any(r => r.Id == o.Id))).ToListAsync(cancellationToken);

    /// <summary>Whether someone else can approve now: an active staff account with the permission and no conflict with this member.</summary>
    private async Task<bool> AnotherApproverAsync(RefundRequest request, Guid actor, CancellationToken cancellationToken)
    {
        var holders = await db.RoleGrants.AsNoTracking().Where(g => g.Role == AccountRole.Billing && g.AccountId != actor && g.BillingPermissions != null
            && db.Accounts.Any(a => a.Id == g.AccountId && a.Realm == AccountRealm.Staff && a.Status == AccountStatus.Active && !a.MfaResetPending)).ToListAsync(cancellationToken);
        foreach (var holder in holders.Where(g => g.BillingPermissions!.Value.HasFlag(BillingPermission.ApproveRefunds)))
            if (!await StaffAccessEndpoints.ExcludedAsync(db, holder.AccountId, [request.AccountId], cancellationToken)) return true;
        return false;
    }
}
