using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Billing;

/// <summary>
/// D571 (issues 793, 795; B093, B098, B101–B105): copies what the provider says now into our records, and gives or ends the plan.
/// Nothing else gives a paid plan. The provider is read again under the member's account lock, so the last one to write also
/// read last, whatever order events arrive in. Doing it again changes nothing.
/// </summary>
public sealed class BillingSync(SwoovrDbContext db, IBillingProvider provider, BillingOperations operations, TimeProvider clock)
{
    public const string Disputed = "payment-disputed", Ended = "subscription-ended";

    /// <param name="missed">Also reads the refunds and disputes of payments already recorded, in case their own event was missed (B104).</param>
    public async Task SubscriptionAsync(string providerId, CancellationToken cancellationToken, bool missed = false)
    {
        // Another customer in the same Stripe account isn't ours to touch.
        if (await provider.SubscriptionAsync(providerId, cancellationToken) is not { } seen || await CustomerAsync(seen.CustomerId, cancellationToken) is not { } customer) return;
        await using (await AccountLifecycleLease.AcquireAsync(db, customer.AccountId, cancellationToken))
        {
            if (await provider.SubscriptionAsync(providerId, cancellationToken) is not { } current) return;
            var row = await db.BillingSubscriptions.SingleOrDefaultAsync(s => s.Provider == provider.Provider && s.Environment == provider.Environment && s.ProviderSubscriptionId == providerId, cancellationToken);
            // A checkout that was never paid leaves nothing here.
            if (row is null && current.Payments.Count == 0 && current.Billing is not (BillingState.Active or BillingState.PastDue)) return;
            if (current.Plan is not { } plan) throw new BillingJobException("unknown-price");
            var now = clock.GetUtcNow();
            if (row is null)
            {
                if (current.Billing is BillingState.Active or BillingState.PastDue && await db.BillingSubscriptions.AnyAsync(s => s.CustomerId == customer.Id && (s.State == BillingState.Active || s.State == BillingState.PastDue), cancellationToken))
                    throw new BillingJobException("second-subscription");
                row = new BillingSubscription { Id = Guid.NewGuid(), CustomerId = customer.Id, AccountId = customer.AccountId, Provider = provider.Provider, Environment = provider.Environment, ProviderSubscriptionId = providerId, CreatedAt = now };
                db.BillingSubscriptions.Add(row);
            }
            (row.ProviderPriceId, row.Tier, row.Interval, row.Currency, row.PriceMinor) = (current.PriceId, plan.Tier, plan.Interval, plan.Price.Currency, plan.Price.Minor);
            (row.ProviderState, row.State, row.Renews, row.PaidThrough, row.UpdatedAt) = (current.State, current.Billing, current.Renews, current.PaidThrough, now);
            foreach (var paid in current.Payments)
            {
                var entry = await EntryAsync(FinancialEntryKind.Payment, paid.Reference, cancellationToken);
                if (entry is not null && !missed) continue;
                var payment = await provider.PaymentAsync(paid.Reference, cancellationToken) ?? throw new BillingJobException("payment-not-found");
                if (entry is null) db.FinancialEntries.Add(entry = FinancialEntry.Payment(customer, row, paid.Amount, paid.Tax, paid.Discount, paid.Reference, paid.PaidAt, now, payment.Settlement));
                await RecordReturnsAsync(entry, payment, now, cancellationToken);
            }
            await db.SaveChangesAsync(cancellationToken);
            await AccessAsync(row, current, now, cancellationToken);
        }
        await StopRenewalAsync(customer.AccountId, cancellationToken);
    }

    /// <summary>A refund or dispute, wherever it was made. The subscription is read again afterwards, so access is decided in one place only.</summary>
    public async Task PaymentAsync(string reference, CancellationToken cancellationToken)
    {
        if (await provider.PaymentAsync(reference, cancellationToken) is not { } seen || await CustomerAsync(seen.CustomerId, cancellationToken) is not { } customer) return;
        // Its subscription's event may still be on the way; this one is tried again later.
        if (await EntryAsync(FinancialEntryKind.Payment, reference, cancellationToken) is not { SubscriptionId: { } subscription }) throw new BillingJobException("payment-not-recorded");
        await using (await AccountLifecycleLease.AcquireAsync(db, customer.AccountId, cancellationToken))
        {
            if (await provider.PaymentAsync(reference, cancellationToken) is not { } current) return;
            var now = clock.GetUtcNow();
            await RecordReturnsAsync((await EntryAsync(FinancialEntryKind.Payment, reference, cancellationToken))!, current, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        await SubscriptionAsync(await db.BillingSubscriptions.Where(s => s.Id == subscription).Select(s => s.ProviderSubscriptionId).SingleAsync(cancellationToken), cancellationToken);
    }

    private async Task RecordReturnsAsync(FinancialEntry payment, ProviderPayment current, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var refund in current.Refunds)
            if (await EntryAsync(FinancialEntryKind.Refund, refund.Reference, cancellationToken) is null)
                db.FinancialEntries.Add(FinancialEntry.Linked(FinancialEntryKind.Refund, payment, -refund.Amount, -Share(payment, refund.Amount), refund.Reference, refund.At, now));
        foreach (var dispute in current.Disputes)
        {
            var taken = await EntryAsync(FinancialEntryKind.Dispute, dispute.Reference, cancellationToken);
            if (taken is null) db.FinancialEntries.Add(taken = FinancialEntry.Linked(FinancialEntryKind.Dispute, payment, -dispute.Amount, -Share(payment, dispute.Amount), dispute.Reference, dispute.At, now));
            if (dispute.Returned && await EntryAsync(FinancialEntryKind.DisputeReversal, dispute.Reference, cancellationToken) is null)
                db.FinancialEntries.Add(FinancialEntry.Linked(FinancialEntryKind.DisputeReversal, taken, dispute.Amount, Share(payment, dispute.Amount), dispute.Reference, now, now));
        }
    }

    /// <summary>The part of the payment's tax that goes back with this amount.</summary>
    private static Money Share(FinancialEntry payment, Money returned) => new Money(payment.TaxMinor, payment.Currency).Multiply((decimal)returned.Minor / payment.AmountMinor, MidpointRounding.ToZero);

    /// <summary>One plan row for each subscription. A disputed payment takes the plan away until the dispute is won (B010).</summary>
    private async Task AccessAsync(BillingSubscription row, ProviderSubscription current, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A deleted account keeps its financial records and gets nothing back.
        if (!await db.Accounts.AnyAsync(a => a.Id == row.AccountId && a.Status != AccountStatus.Deleted, cancellationToken)) return;
        var plan = await db.Entitlements.SingleOrDefaultAsync(e => e.BillingSubscriptionId == row.Id, cancellationToken);
        if (plan is not null) await db.Entry(plan).ReloadAsync(cancellationToken);
        var starts = plan?.StartsAt ?? current.StartedAt;
        var ends = PaidAccess.EndsAt(row.State, row.Renews, row.PaidThrough, current.EndedAt);
        if (ends <= starts) ends = null;
        if (plan is null && ends is null) return;
        (PlanTier, DateTimeOffset?, string?)? before = plan is null ? null : (plan.Tier, plan.EndsAt, plan.RevokedReason);
        if (plan is null) db.Entitlements.Add(plan = new Entitlement { Id = Guid.NewGuid(), AccountId = row.AccountId, Source = EntitlementSource.Paid, BillingSubscriptionId = row.Id, StartsAt = starts, Reason = "subscription", CreatedAt = now });
        plan.Tier = row.Tier;
        plan.EndsAt = ends ?? plan.EndsAt;
        var reason = await OpenDisputes(row.AccountId).AnyAsync(d => db.FinancialEntries.Any(p => p.Id == d.OriginalEntryId && p.SubscriptionId == row.Id), cancellationToken) ? Disputed : ends is null ? Ended : null;
        if (reason is null) (plan.RevokedAt, plan.RevokedReason) = (null, null);
        else if (plan.RevokedReason != reason) (plan.RevokedAt, plan.RevokedReason) = (now, reason);
        if (before != (plan.Tier, plan.EndsAt, plan.RevokedReason))
            Audit.Record(db, now, null, "system", "plan.paid", "account", row.AccountId.ToString(), $"{plan.Tier}:{row.State}:{reason ?? "until " + plan.EndsAt!.Value.ToString("yyyy-MM-dd")}");
        await db.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<FinancialEntry> OpenDisputes(Guid account) => db.FinancialEntries.Where(d => d.AccountId == account && d.Provider == provider.Provider && d.Environment == provider.Environment && d.Kind == FinancialEntryKind.Dispute
        && db.FinancialEntries.Where(w => w.OriginalEntryId == d.Id && w.Kind == FinancialEntryKind.DisputeReversal).Sum(w => w.AmountMinor) + d.AmountMinor < 0);

    /// <summary>
    /// B010: a disputed subscription doesn't renew; the dispute's own id is the operation's, so it is asked for once. B004, B116 (D572):
    /// nor does one whose account is being deleted or is gone. That is asked again until Stripe shows it.
    /// </summary>
    private async Task StopRenewalAsync(Guid account, CancellationToken cancellationToken)
    {
        var renewing = await (from d in OpenDisputes(account)
                              join p in db.FinancialEntries on d.OriginalEntryId equals p.Id
                              join s in db.BillingSubscriptions on p.SubscriptionId equals s.Id
                              where s.Renews && s.State != BillingState.Ended
                              select new { Operation = d.Id, s.ProviderSubscriptionId }).AsNoTracking().ToListAsync(cancellationToken);
        if (renewing.Count == 0)
            renewing = (await db.BillingSubscriptions.AsNoTracking().Where(s => s.AccountId == account && s.Provider == provider.Provider && s.Environment == provider.Environment && s.Renews && s.State != BillingState.Ended && db.Accounts.Any(a => a.Id == account && (a.Status == AccountStatus.PendingDeletion || a.Status == AccountStatus.Deleted)))
                .Select(s => s.ProviderSubscriptionId).ToListAsync(cancellationToken)).Select(id => new { Operation = Guid.NewGuid(), ProviderSubscriptionId = id }).ToList();
        db.ChangeTracker.Clear();
        foreach (var item in renewing)
        {
            try { if ((await operations.RunAsync(item.Operation, account, new SetRenewal(item.ProviderSubscriptionId, false), cancellationToken)).Open) throw new BillingJobException("renewal-not-stopped"); }
            catch (BillingBusyException) { throw new BillingJobException("account-busy"); }
        }
    }

    private Task<BillingCustomer?> CustomerAsync(string providerId, CancellationToken cancellationToken) => db.BillingCustomers.AsNoTracking()
        .SingleOrDefaultAsync(c => c.Provider == provider.Provider && c.Environment == provider.Environment && c.ProviderCustomerId == providerId, cancellationToken);

    private Task<FinancialEntry?> EntryAsync(FinancialEntryKind kind, string reference, CancellationToken cancellationToken) => db.FinancialEntries.AsNoTracking()
        .SingleOrDefaultAsync(e => e.Provider == provider.Provider && e.Environment == provider.Environment && e.Kind == kind && e.ProviderReference == reference, cancellationToken);
}

/// <summary>B097, B098: handles a stored event by finding what it is about and reading its current state.</summary>
public sealed class BillingEventHandler(SwoovrDbContext db, IBillingProvider provider, BillingSync sync) : IBillingJobHandler
{
    public string Kind => BillingInbox.JobKind;

    public async Task HandleAsync(BillingJob job, CancellationToken cancellationToken)
    {
        var item = await db.BillingEvents.AsNoTracking().SingleAsync(e => e.Id == job.SubjectId, cancellationToken);
        if (item.Provider != provider.Provider || item.Environment != provider.Environment) throw new BillingJobException("other-environment");
        var subject = await provider.SubjectAsync(item.Type, item.ObjectId, cancellationToken);
        if (subject.SubscriptionId is { } subscription) await sync.SubscriptionAsync(subscription, cancellationToken);
        if (subject.PaymentReference is { } payment) await sync.PaymentAsync(payment, cancellationToken);
    }
}

/// <summary>B104: reads a subscription again without an event, in case one was missed.</summary>
public sealed class SyncSubscriptionHandler(SwoovrDbContext db, BillingSync sync) : IBillingJobHandler
{
    public const string Name = "sync-subscription";
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);
    public string Kind => Name;

    public async Task HandleAsync(BillingJob job, CancellationToken cancellationToken) =>
        await sync.SubscriptionAsync(await db.BillingSubscriptions.Where(s => s.Id == job.SubjectId).Select(s => s.ProviderSubscriptionId).SingleAsync(cancellationToken), cancellationToken, missed: true);

    /// <summary>
    /// D576 (B004): the member has just asked to delete their account, so renewal is turned off now rather than at the next look
    /// (<see cref="AddDueAsync"/> still finds it if this isn't saved). Asking again after cancelling is a new job.
    /// </summary>
    public static async Task AddForDeletionAsync(SwoovrDbContext db, IBillingProvider provider, Account account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (account is not { Status: AccountStatus.PendingDeletion, DeletionRequestedAt: { } asked }) return;
        var renewing = await db.BillingSubscriptions.AsNoTracking().Where(s => s.AccountId == account.Id && s.Provider == provider.Provider && s.Environment == provider.Environment && s.Renews && s.State != BillingState.Ended).Select(s => s.Id).ToListAsync(cancellationToken);
        foreach (var id in renewing) BillingJobRunner.Add(db, Name, id, $"deletion:{id:N}:{asked.ToUnixTimeMilliseconds()}", now, now);
        if (renewing.Count > 0) await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>D573: how often, and for how long after its paid time, a subscription that ended is still read, for refunds and disputes whose events were missed.</summary>
    public static readonly TimeSpan EndedEvery = TimeSpan.FromDays(7), EndedFor = TimeSpan.FromDays(180);

    /// <summary>
    /// Adds a job for each current subscription whose paid period is over, that wasn't read for a day, or that still renews for an
    /// account being deleted, and for each recently ended one that wasn't read for a week. One each six hours at most. Only this
    /// provider's: it knows nothing of a store's subscriptions (D574).
    /// </summary>
    public static async Task<int> AddDueAsync(SwoovrDbContext db, IBillingProvider provider, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset recent = now - Every, day = now - TimeSpan.FromDays(1), week = now - EndedEvery, oldest = now - EndedFor;
        var due = await db.BillingSubscriptions.AsNoTracking().Where(s => s.Provider == provider.Provider && s.Environment == provider.Environment).Where(s => (s.State == BillingState.Active || s.State == BillingState.PastDue)
                && (s.UpdatedAt < recent && (s.PaidThrough < now || s.UpdatedAt < day) || s.Renews && db.Accounts.Any(a => a.Id == s.AccountId && (a.Status == AccountStatus.PendingDeletion || a.Status == AccountStatus.Deleted)))
                || s.State == BillingState.Ended && s.UpdatedAt < week && s.PaidThrough > oldest)
            // Current ones first, so ended ones never hold them up.
            .OrderBy(s => s.State == BillingState.Ended).ThenBy(s => s.UpdatedAt).Select(s => s.Id).Take(200).ToListAsync(cancellationToken);
        var added = 0;
        foreach (var id in due)
        {
            var key = $"sync:{id:N}:{now.ToUnixTimeSeconds() / (long)Every.TotalSeconds}";
            if (await db.BillingJobs.AnyAsync(j => j.Kind == Name && j.DedupeKey == key, cancellationToken)) continue;
            BillingJobRunner.Add(db, Name, id, key, now, now);
            try { await db.SaveChangesAsync(cancellationToken); added++; }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); } // Another replica added it first.
        }
        return added;
    }
}

/// <summary>Runs due billing jobs every few seconds, and looks for missed changes every 15 minutes. Only while billing is on.</summary>
public sealed class BillingWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillingWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var swept = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var taken = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (clock.GetUtcNow() - swept >= TimeSpan.FromMinutes(15))
                {
                    await SyncSubscriptionHandler.AddDueAsync(scope.ServiceProvider.GetRequiredService<SwoovrDbContext>(), scope.ServiceProvider.GetRequiredService<IBillingProvider>(), clock.GetUtcNow(), stoppingToken);
                    swept = clock.GetUtcNow();
                }
                taken = await scope.ServiceProvider.GetRequiredService<BillingJobRunner>().RunDueAsync(20, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested) { log.LogWarning("Billing worker pass failed: {Error}.", error.GetType().Name); }
            if (taken > 0) continue;
            try { await Task.Delay(TimeSpan.FromSeconds(3), clock, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
