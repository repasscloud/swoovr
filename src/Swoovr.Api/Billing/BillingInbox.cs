using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Billing;

public enum BillingEventOutcome { Accepted, Duplicate, Refused, Ignored }

/// <summary>
/// Issue 790 (D566; B096–B098): takes in a provider event. Only one whose signature was checked, from this environment, is
/// kept, once, together with the job that will handle it; the caller can then answer the provider at once. The payload is
/// not stored: the job reads the provider's current state. The public address is <see cref="BillingWebhookEndpoints"/>.
/// </summary>
public sealed class BillingInbox(SwoovrDbContext db, IBillingEventVerifier verifier, TimeProvider clock)
{
    public const string JobKind = "event";

    public async Task<BillingEventOutcome> AcceptAsync(ReadOnlyMemory<byte> body, string? signature, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (verifier.Verify(body, signature, now) is not { } verified || verified.Environment != verifier.Environment
            || !Usable(verified.EventId, FinancialEntry.ReferenceMax) || !Usable(verified.Type, 128) || !Usable(verified.ObjectId, FinancialEntry.ReferenceMax))
            return BillingEventOutcome.Refused;
        if (!verifier.Handled.Contains(verified.Type)) return BillingEventOutcome.Ignored;
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Save other changes before taking in a billing event.");
        Task<bool> KnownAsync() => db.BillingEvents.AnyAsync(e => e.Provider == verifier.Provider && e.Environment == verifier.Environment && e.EventId == verified.EventId, cancellationToken);
        if (await KnownAsync()) return BillingEventOutcome.Duplicate;
        var received = new BillingEvent
        {
            Id = Guid.NewGuid(), Provider = verifier.Provider, Environment = verifier.Environment, EventId = verified.EventId, Type = verified.Type,
            ObjectId = verified.ObjectId, OccurredAt = verified.OccurredAt.ToUniversalTime(), ReceivedAt = now,
        };
        db.BillingEvents.Add(received);
        BillingJobRunner.Add(db, JobKind, received.Id, "event:" + received.Id.ToString("N"), now, now);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            // Another delivery of the same event may have been saved first; anything else is a real failure.
            db.ChangeTracker.Clear();
            if (!await KnownAsync()) throw;
            return BillingEventOutcome.Duplicate;
        }
        return BillingEventOutcome.Accepted;
    }

    private static bool Usable(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
}
