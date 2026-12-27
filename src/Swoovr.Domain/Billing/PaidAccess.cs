namespace Swoovr.Domain;

/// <summary>D571 (B001, B101, B102): how long a paid subscription gives its plan. It depends only on what the provider confirmed as paid.</summary>
public static class PaidAccess
{
    /// <summary>B001: the plan stays for seven days after a renewal was due, while the provider tries again.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(7);

    /// <summary>Null when it gives nothing: nothing was ever paid, or the first payment isn't confirmed.</summary>
    public static DateTimeOffset? EndsAt(BillingState state, bool renews, DateTimeOffset? paidThrough, DateTimeOffset? endedAt) => (state, paidThrough) switch
    {
        (BillingState.Incomplete, _) or (_, null) => null,
        (BillingState.Ended, { } paid) => endedAt is { } ended && ended < paid ? ended : paid,
        (_, { } paid) => renews ? paid + Grace : paid,
    };
}
