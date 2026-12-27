namespace Swoovr.Domain;

/// <summary>
/// Pending: saved, never sent. Sent: the provider is being called; found like this later, the process stopped in between, so
/// the result is unknown. Uncertain: the call failed without a clear answer. Applied and Rejected are final.
/// </summary>
public enum BillingOperationState { Pending, Sent, Uncertain, Applied, Rejected }

/// <summary>
/// B095: one change at a provider, saved before the provider is called. Its id gives the one key used for every attempt, so
/// a repeat can never be a second change. Ids and amounts only, and no foreign key to the account, like the ledger (D564).
/// </summary>
public sealed class BillingOperation
{
    public const int PayloadMax = 2000, CodeMax = 64;

    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public BillingProvider Provider { get; init; }
    public BillingEnvironment Environment { get; init; }
    public string Kind { get; init; } = "";
    public string Payload { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public BillingOperationState State { get; set; }
    public int Attempts { get; set; }
    public string? ProviderReference { get; set; }
    public string? FailureCode { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public uint Revision { get; set; }

    public string Key => "swoovr-" + Id.ToString("N");
    public bool Open => State is BillingOperationState.Pending or BillingOperationState.Sent or BillingOperationState.Uncertain;
}
