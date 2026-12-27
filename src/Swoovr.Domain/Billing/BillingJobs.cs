namespace Swoovr.Domain;

/// <summary>
/// B097: a provider event whose signature was checked, kept once. Only what kind it is and which provider object it is about:
/// the payload is not stored, and whoever handles it reads the provider's current state, so the order of arrival never
/// matters (B098). Its job is saved with it.
/// </summary>
public sealed class BillingEvent
{
    public Guid Id { get; init; }
    public BillingProvider Provider { get; init; }
    public BillingEnvironment Environment { get; init; }
    public string EventId { get; init; } = "";
    public string Type { get; init; } = "";
    /// <summary>The provider object it is about, such as a subscription id.</summary>
    public string ObjectId { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
}

/// <summary>What a genuine event says about itself.</summary>
public sealed record VerifiedBillingEvent(BillingEnvironment Environment, string EventId, string Type, string ObjectId, DateTimeOffset OccurredAt);

/// <summary>
/// B096: proves that a message came from the provider, from its exact bytes and signature, or returns null. Stripe's joins
/// with #793; each environment has its own secret.
/// </summary>
public interface IBillingEventVerifier
{
    BillingProvider Provider { get; }
    BillingEnvironment Environment { get; }
    /// <summary>The kinds of event that change something here. Others are answered and dropped.</summary>
    IReadOnlySet<string> Handled { get; }
    VerifiedBillingEvent? Verify(ReadOnlyMemory<byte> body, string? signature, DateTimeOffset now);
}

/// <summary>
/// B099, B100: work that must happen after a billing change. The row is saved with the change it follows, so neither can
/// exist without the other. It holds ids only.
/// </summary>
public sealed class BillingJob
{
    public const int KindMax = 32, DedupeMax = 128, CodeMax = 64, MaximumAttempts = 10;
    /// <summary>How long a worker may hold a job. One that stops loses it, and another takes over.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    /// <summary>A job is given up just before its lease ends, so two workers never hold it at once.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(4);

    public Guid Id { get; init; }
    public string Kind { get; init; } = "";
    /// <summary>What it is about: an event, an operation or another billing row, depending on the kind.</summary>
    public Guid SubjectId { get; init; }
    public string DedupeKey { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset DueAt { get; set; }
    public int Attempts { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>Set after the last attempt: it waits for a person.</summary>
    public DateTimeOffset? FailedAt { get; set; }
    public string? FailureCode { get; set; }

    /// <summary>30 seconds, then doubling, at most six hours.</summary>
    public static TimeSpan Wait(int attempts) => TimeSpan.FromSeconds(Math.Min(TimeSpan.FromHours(6).TotalSeconds, 30 * Math.Pow(2, Math.Max(0, attempts - 1))));
}
