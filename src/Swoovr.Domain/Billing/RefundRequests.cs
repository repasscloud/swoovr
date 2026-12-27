namespace Swoovr.Domain;

/// <summary>Approved means it may be sent, not that it was: sending is a billing operation with the request's id (#798).</summary>
public enum RefundRequestState { AwaitingApproval, Approved, Rejected, Withdrawn }

/// <summary>Where the rate to Australian dollars came from (B071). Unknown always needs approval.</summary>
public enum RefundRateSource { SameCurrency, Settlement, Catalogue, Unknown }

/// <summary>
/// Issue 797 (D568; B069–B073): one staff request to refund all or part of one payment. It holds ids, amounts, a short reason
/// code and a support case number, never a member's words. Like the ledger it has no foreign key to accounts.
/// </summary>
public sealed class RefundRequest
{
    public Guid Id { get; init; }
    public Guid PaymentEntryId { get; init; }
    public Guid CustomerId { get; init; }
    public Guid AccountId { get; init; }
    public string Currency { get; init; } = "";
    public long AmountMinor { get; init; }
    public string Reason { get; init; } = "";
    public string CaseNumber { get; init; } = "";
    /// <summary>The amount in Australian cents, rounded up, and the rate used (dollars per unit); both null when no rate is known.</summary>
    public long? AudMinor { get; init; }
    public decimal? AudRate { get; init; }
    public RefundRateSource RateSource { get; init; }
    public bool ApprovalNeeded { get; init; }
    public RefundRequestState State { get; set; }
    public Guid RequestedBy { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    /// <summary>The owner approved their own request because nobody else could (Q237).</summary>
    public bool SoleApprover { get; set; }
    public uint Revision { get; set; }
}

/// <summary>
/// B074: one line of the financial audit. The database refuses any change or removal, so it isn't part of the 24-month
/// operational audit (D262). Ids, codes and amounts only.
/// </summary>
public sealed class BillingAuditEntry
{
    public const int ActionMax = 64, ReasonMax = 80, StateMax = 64;

    public long Id { get; init; }
    public DateTimeOffset At { get; init; }
    public Guid ActorAccountId { get; init; }
    public Guid AccountId { get; init; }
    public string Action { get; init; } = "";
    public Guid? RefundRequestId { get; init; }
    public string Reason { get; init; } = "";
    public string? CaseNumber { get; init; }
    public string? Before { get; init; }
    public string After { get; init; } = "";
    public string? Currency { get; init; }
    public long? AmountMinor { get; init; }
    public bool SoleApprover { get; init; }
    public string? ProviderReference { get; init; }

    public static BillingAuditEntry For(RefundRequest request, Guid actor, string action, string reason, RefundRequestState? before, string? providerReference, DateTimeOffset now) => new()
    {
        At = now, ActorAccountId = actor, AccountId = request.AccountId, Action = action, RefundRequestId = request.Id, Reason = reason, CaseNumber = request.CaseNumber,
        Before = before?.ToString(), After = request.State.ToString(), Currency = request.Currency, AmountMinor = request.AmountMinor, SoleApprover = request.SoleApprover, ProviderReference = providerReference,
    };
}

public static class RefundPolicy
{
    /// <summary>B070: AUD 100, counted over every refund to one member in a rolling 30 days (Q237, D562).</summary>
    public const long LimitAudMinor = 100_00;
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);
    public const int CaseMax = 18;

    /// <summary>
    /// B071: the provider's recorded rate for this payment when it settled in Australian dollars, otherwise the approved
    /// catalogue rate (units per dollar). Part of a cent counts as a whole one, so rounding never avoids approval.
    /// </summary>
    public static (long? AudMinor, decimal? Rate, RefundRateSource Source) ToAud(Money refund, FinancialEntry payment, decimal? cataloguePerAud)
    {
        if (refund.Currency == "AUD") return (refund.Minor, 1m, RefundRateSource.SameCurrency);
        if (payment is { SettlementCurrency: "AUD", SettlementRate: > 0 and var rate }) return (Cents(refund.Amount * rate), rate, RefundRateSource.Settlement);
        if (cataloguePerAud is > 0 and var units) return (Cents(refund.Amount / units), 1m / units, RefundRateSource.Catalogue);
        return (null, null, RefundRateSource.Unknown);
    }

    /// <summary>True when this refund and the others in the window come to more than the limit, or any amount can't be converted.</summary>
    public static bool NeedsApproval(long? thisAudMinor, IEnumerable<long?> others)
    {
        if (thisAudMinor is not { } total) return true;
        foreach (var other in others)
        {
            if (other is not { } amount) return true;
            total = checked(total + Math.Abs(amount));
        }
        return total > LimitAudMinor;
    }

    /// <summary>
    /// Q237 (D562): another person approves. Only the root admin may approve their own request, and only while nobody else
    /// could. Null when this person may not approve; otherwise whether it is that exception.
    /// </summary>
    public static bool? Approves(Guid approver, bool root, Guid requester, bool anotherCould) =>
        approver != requester ? false : root && !anotherCould ? true : null;

    public static bool ValidCase(string? value) => value is { Length: > 0 and <= CaseMax } && value.All(char.IsAsciiDigit);

    private static long Cents(decimal aud) => decimal.ToInt64(decimal.Ceiling(aud * 100));
}
