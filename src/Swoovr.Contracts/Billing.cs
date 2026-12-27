namespace Swoovr.Contracts;

/// <summary>#797 (D568). <c>Id</c> is made by the caller, so sending the same form twice asks once.</summary>
public sealed record RefundAsk(Guid Id, Guid PaymentEntryId, long AmountMinor, string Reason, string CaseNumber, bool Confirm);
public sealed record RefundDecision(string Reason, bool Confirm);
/// <summary><c>AudMinor</c> is null when no exchange rate is known; such a refund always needs approval.</summary>
public sealed record RefundRequestView(Guid Id, Guid AccountId, Guid PaymentEntryId, string Currency, long AmountMinor, string Reason, string CaseNumber,
    long? AudMinor, decimal? AudRate, string RateSource, bool ApprovalNeeded, string State, Guid RequestedBy, DateTimeOffset RequestedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, bool SoleApprover);
public sealed record BillingAuditView(long Id, DateTimeOffset At, Guid ActorAccountId, Guid AccountId, string Action, Guid? RefundRequestId, string Reason, string? CaseNumber,
    string? Before, string After, string? Currency, long? AmountMinor, bool SoleApprover, string? ProviderReference);
