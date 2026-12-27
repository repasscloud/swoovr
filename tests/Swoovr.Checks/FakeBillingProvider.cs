using System.Collections.Concurrent;
using Swoovr.Domain;

/// <summary>
/// B124: a predictable stand-in for a payment provider, for automated tests only. It lives in the test project, so no host
/// can be configured to use it. Like a real provider it applies one key once and returns the same result for a repeat.
/// </summary>
sealed class FakeBillingProvider(BillingEnvironment environment = BillingEnvironment.Test) : IBillingProvider
{
    private int next;
    public BillingProvider Provider => BillingProvider.Stripe;
    public BillingEnvironment Environment => environment;
    public BillingCapabilities Capabilities { get; set; } = BillingCapabilities.Customers | BillingCapabilities.Renewal | BillingCapabilities.EndNow | BillingCapabilities.Refunds | BillingCapabilities.PartialRefunds;
    /// <summary>What took effect, by key.</summary>
    public ConcurrentDictionary<string, string> Applied { get; } = new();
    public ConcurrentQueue<string> Calls { get; } = new();
    public ConcurrentQueue<string> Lookups { get; } = new();
    /// <summary>Runs before anything takes effect; throw here for a request that never arrived or was refused.</summary>
    public Func<Task>? Before { get; set; }
    /// <summary>Runs after it took effect; throw here for a lost answer.</summary>
    public Func<Task>? After { get; set; }
    public bool LookupUnavailable { get; set; }

    public async Task<string> ExecuteAsync(BillingCommand command, string key, CancellationToken cancellationToken)
    {
        Calls.Enqueue(key);
        if (Before is not null) await Before();
        var reference = Applied.GetOrAdd(key, _ => $"fake_{command.Kind}_{Interlocked.Increment(ref next)}");
        if (After is not null) await After();
        cancellationToken.ThrowIfCancellationRequested();
        return reference;
    }

    public Task<ProviderFinding> FindAsync(BillingCommand command, string key, CancellationToken cancellationToken)
    {
        Lookups.Enqueue(key);
        return Task.FromResult(LookupUnavailable ? new ProviderFinding(ProviderAnswer.Unknown)
            : Applied.TryGetValue(key, out var reference) ? new(ProviderAnswer.Done, reference) : new(ProviderAnswer.NeverHappened));
    }

    /// <summary>What the provider would say now; a check changes these and then sends an event or not.</summary>
    public ConcurrentDictionary<string, ProviderSubscription> Subscriptions { get; } = new();
    public ConcurrentDictionary<string, ProviderPayment> Payments { get; } = new();
    public ConcurrentDictionary<string, ProviderSubject> Subjects { get; } = new();
    /// <summary>Runs before a subscription is read, for example to fail or to change it meanwhile.</summary>
    public Func<Task>? Reading { get; set; }

    public async Task<ProviderSubscription?> SubscriptionAsync(string id, CancellationToken cancellationToken) { if (Reading is not null) await Reading(); return Subscriptions.GetValueOrDefault(id); }
    public Task<ProviderPayment?> PaymentAsync(string reference, CancellationToken cancellationToken) => Task.FromResult(Payments.GetValueOrDefault(reference));
    public Task<ProviderSubject> SubjectAsync(string eventType, string objectId, CancellationToken cancellationToken) => Task.FromResult(Subjects.GetValueOrDefault(objectId) ?? new ProviderSubject());
}
