using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Billing;

/// <summary>
/// Does one kind of billing work. A job can run more than once (a worker may stop after the work and before recording it),
/// so handling it again must be harmless. Throw to have it tried again later.
/// </summary>
public interface IBillingJobHandler
{
    string Kind { get; }
    Task HandleAsync(BillingJob job, CancellationToken cancellationToken);
}

/// <summary>Not done yet, with a short code for staff. Never put a member's or a provider's words in it.</summary>
public sealed class BillingJobException(string code) : Exception("Billing job not finished: " + code)
{
    public string Code { get; } = code;
}

/// <summary>
/// Issue 790 (D566; B099, B100): runs billing jobs from PostgreSQL. A worker takes a job on a lease, runs it with no database
/// transaction open, and records the result only while it still holds the lease. If it stops, the lease ends and another
/// worker takes over. After ten attempts a job waits on the failed list for a person. Nothing registers a worker yet; the
/// first real events do (#793).
/// </summary>
public sealed class BillingJobRunner(SwoovrDbContext db, IEnumerable<IBillingJobHandler> handlers, TimeProvider clock, ILogger<BillingJobRunner> log)
{
    /// <summary>Adds a job to the caller's own save, so the change and its follow-up are stored together or not at all.</summary>
    public static void Add(SwoovrDbContext db, string kind, Guid subject, string dedupe, DateTimeOffset due, DateTimeOffset now) =>
        db.BillingJobs.Add(new BillingJob { Id = Guid.NewGuid(), Kind = kind, SubjectId = subject, DedupeKey = dedupe, DueAt = due, CreatedAt = now });

    /// <summary>Takes and runs up to <paramref name="limit"/> due jobs, one after another. Returns how many it took.</summary>
    public async Task<int> RunDueAsync(int limit, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Billing jobs need a clean database context.");
        // Its worker stopped on the last attempt, so nobody recorded the failure.
        var start = clock.GetUtcNow();
        await db.BillingJobs.Where(j => j.CompletedAt == null && j.FailedAt == null && j.Attempts >= BillingJob.MaximumAttempts && j.LeasedUntil <= start)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.FailedAt, start).SetProperty(j => j.FailureCode, "worker-stopped")
                .SetProperty(j => j.LeaseId, (Guid?)null).SetProperty(j => j.LeasedUntil, (DateTimeOffset?)null), cancellationToken);
        var taken = 0;
        while (taken < limit && await TakeAsync(cancellationToken) is { } job)
        {
            taken++;
            await RunAsync(job, cancellationToken);
        }
        return taken;
    }

    /// <summary>Jobs that need a person, oldest first.</summary>
    public async Task<IReadOnlyList<BillingJob>> FailedAsync(int limit, CancellationToken cancellationToken) =>
        await db.BillingJobs.AsNoTracking().Where(j => j.FailedAt != null).OrderBy(j => j.FailedAt).ThenBy(j => j.Id).Take(limit).ToListAsync(cancellationToken);

    /// <summary>Sends a failed job round again from the start. The caller checks who may do this. False when it isn't on the failed list.</summary>
    public async Task<bool> RetryAsync(Guid job, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await db.BillingJobs.Where(j => j.Id == job && j.FailedAt != null).ExecuteUpdateAsync(u => u.SetProperty(j => j.FailedAt, (DateTimeOffset?)null)
            .SetProperty(j => j.FailureCode, (string?)null).SetProperty(j => j.Attempts, 0).SetProperty(j => j.DueAt, now), cancellationToken) == 1;
    }

    /// <summary>One statement takes one job, so two workers can't take the same one. The attempt counts from here, even if the worker then stops.</summary>
    private async Task<BillingJob?> TakeAsync(CancellationToken cancellationToken)
    {
        var (now, lease) = (clock.GetUtcNow(), Guid.NewGuid());
        var until = now + BillingJob.Lease;
        return (await db.BillingJobs.FromSqlInterpolated($"""
            UPDATE billing_jobs SET lease_id = {lease}, leased_until = {until}, attempts = attempts + 1
            WHERE id = (SELECT id FROM billing_jobs
                WHERE completed_at IS NULL AND failed_at IS NULL AND due_at <= {now} AND attempts < {BillingJob.MaximumAttempts} AND (leased_until IS NULL OR leased_until <= {now})
                ORDER BY due_at, id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING *
            """).AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault();
    }

    private async Task RunAsync(BillingJob job, CancellationToken cancellationToken)
    {
        string? failure = null;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            limit.CancelAfter(BillingJob.TimeLimit);
            try
            {
                if (handlers.SingleOrDefault(h => h.Kind == job.Kind) is { } handler) await handler.HandleAsync(job, limit.Token);
                else failure = "no-handler";
            }
            // Shutting down: the lease ends by itself and another worker takes the job.
            catch (Exception) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) { failure = error is BillingJobException known ? known.Code : error.GetType().Name; }
            finally { db.ChangeTracker.Clear(); }
        }
        var now = clock.GetUtcNow();
        var mine = db.BillingJobs.Where(j => j.Id == job.Id && j.LeaseId == job.LeaseId);
        if (failure is null)
        {
            await mine.ExecuteUpdateAsync(u => u.SetProperty(j => j.CompletedAt, now).SetProperty(j => j.FailureCode, (string?)null)
                .SetProperty(j => j.LeaseId, (Guid?)null).SetProperty(j => j.LeasedUntil, (DateTimeOffset?)null), cancellationToken);
            return;
        }
        var code = failure.Length <= BillingJob.CodeMax ? failure : failure[..BillingJob.CodeMax];
        var last = job.Attempts >= BillingJob.MaximumAttempts;
        var next = now + BillingJob.Wait(job.Attempts);
        await mine.ExecuteUpdateAsync(u => u.SetProperty(j => j.FailureCode, code).SetProperty(j => j.FailedAt, last ? now : (DateTimeOffset?)null)
            .SetProperty(j => j.DueAt, next).SetProperty(j => j.LeaseId, (Guid?)null).SetProperty(j => j.LeasedUntil, (DateTimeOffset?)null), cancellationToken);
        log.LogWarning("Billing job {Job} ({Kind}) not finished on attempt {Attempt}: {Code}.", job.Id, job.Kind, job.Attempts, code);
    }
}

/// <summary>
/// B095: every operation is saved with one of these, due shortly after, so one that was interrupted or got no clear answer
/// settles itself. When the operation is already finished there is nothing to do.
/// </summary>
public sealed class SettleOperationHandler(BillingOperations operations) : IBillingJobHandler
{
    public const string Name = "settle-operation";
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(2);
    public string Kind => Name;

    public async Task HandleAsync(BillingJob job, CancellationToken cancellationToken)
    {
        if (await operations.ResumeAsync(job.SubjectId, cancellationToken) is { Open: true }) throw new BillingJobException("operation-unsettled");
    }
}
