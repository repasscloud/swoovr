using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Billing;

/// <summary>B105: the account has an unfinished operation, which must be settled before another starts.</summary>
public sealed class BillingBusyException(Guid operation) : InvalidOperationException("Another billing operation is unfinished.")
{
    public Guid Operation { get; } = operation;
}

/// <summary>
/// Issue 790 (D565; B094, B095, B105): every change at a payment provider goes through here. The operation is saved, marked
/// as sent, and only then sent, always with the same key. When the answer is lost, or the process stopped during the call,
/// the provider is asked what happened before anything is sent again. The account lock gives one operation at a time across
/// API replicas; no database transaction is open during the call. The caller decides who may do this: it is not an
/// authorisation boundary. Nothing registers it yet, so no host can reach a provider.
/// </summary>
public sealed class BillingOperations(SwoovrDbContext db, IBillingProvider provider, TimeProvider clock)
{
    /// <summary>
    /// Starts the operation, or carries on with it when the id is known. Returns it Applied, Rejected or Uncertain; an
    /// uncertain one is settled by calling again with the same id, or by <see cref="ResumeAsync"/>.
    /// </summary>
    public async Task<BillingOperation> RunAsync(Guid operationId, Guid accountId, BillingCommand command, CancellationToken cancellationToken)
    {
        if (command is CreateCustomer) throw new ArgumentException("Customers are made by EnsureCustomerAsync.", nameof(command));
        Ready(command);
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, accountId, cancellationToken);
        return await StartAsync(operationId, accountId, command, cancellationToken);
    }

    /// <summary>Settles an unfinished operation from what was saved. A finished one is returned as it is; an unknown one gives null.</summary>
    public async Task<BillingOperation?> ResumeAsync(Guid operationId, CancellationToken cancellationToken)
    {
        Clean();
        if (await db.BillingOperations.AsNoTracking().Where(o => o.Id == operationId).Select(o => (Guid?)o.AccountId).SingleOrDefaultAsync(cancellationToken) is not { } accountId) return null;
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, accountId, cancellationToken);
        var operation = await LoadAsync(operationId, cancellationToken);
        if (operation is null) return null;
        SameProvider(operation);
        return operation.Open ? await ContinueAsync(operation, BillingCommand.Read(operation.Kind, operation.Payload), cancellationToken) : operation;
    }

    /// <summary>
    /// B094: the member's customer at this provider and environment, made on first need and never twice. Null while the
    /// provider's answer is uncertain or it refused; trying again later settles it. Only for an active member account.
    /// </summary>
    public async Task<BillingCustomer?> EnsureCustomerAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var command = new CreateCustomer(accountId);
        Ready(command);
        await using var lease = await AccountLifecycleLease.AcquireAsync(db, accountId, cancellationToken);
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.Realm == AccountRealm.Members && a.Status == AccountStatus.Active, cancellationToken))
            throw new InvalidOperationException("Not an active member account.");
        if (await CustomerAsync(accountId, cancellationToken) is { } existing) return existing;
        var unfinished = await OpenAsync(accountId, cancellationToken);
        var id = unfinished is { Kind: CreateCustomer.Name } ? unfinished.Id : Guid.NewGuid();
        await StartAsync(id, accountId, command, cancellationToken);
        return await CustomerAsync(accountId, cancellationToken);
    }

    private async Task<BillingOperation> StartAsync(Guid operationId, Guid accountId, BillingCommand command, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty || accountId == Guid.Empty) throw new ArgumentException("An operation and an account are required.");
        var operation = await LoadAsync(operationId, cancellationToken);
        if (operation is not null)
        {
            SameProvider(operation);
            if (operation.AccountId != accountId || operation.Kind != command.Kind || operation.Fingerprint != command.Fingerprint())
                throw new InvalidOperationException("This operation id belongs to another request.");
            return operation.Open ? await ContinueAsync(operation, command, cancellationToken) : operation;
        }
        if (await OpenAsync(accountId, cancellationToken) is { } unfinished) throw new BillingBusyException(unfinished.Id);
        var now = clock.GetUtcNow();
        operation = new BillingOperation
        {
            Id = operationId, AccountId = accountId, Provider = provider.Provider, Environment = provider.Environment, Kind = command.Kind,
            Payload = command.Payload(), Fingerprint = command.Fingerprint(), State = BillingOperationState.Pending, CreatedAt = now, UpdatedAt = now,
        };
        db.BillingOperations.Add(operation);
        BillingJobRunner.Add(db, SettleOperationHandler.Name, operationId, "settle:" + operationId.ToString("N"), now + SettleOperationHandler.Delay, now);
        await db.SaveChangesAsync(cancellationToken);
        return await ContinueAsync(operation, command, cancellationToken);
    }

    private async Task<BillingOperation> ContinueAsync(BillingOperation operation, BillingCommand command, CancellationToken cancellationToken)
    {
        if (operation.State != BillingOperationState.Pending)
        {
            // It may have taken effect: ask first. An answer that isn't certain changes nothing.
            var finding = await FindAsync(operation, command, cancellationToken);
            if (finding.Answer == ProviderAnswer.Done && !string.IsNullOrWhiteSpace(finding.Reference)) return await AppliedAsync(operation, finding.Reference);
            if (finding.Answer != ProviderAnswer.NeverHappened) return await SaveAsync(operation, BillingOperationState.Uncertain);
        }
        operation.Attempts++;
        (operation.State, operation.UpdatedAt) = (BillingOperationState.Sent, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        string reference;
        try { reference = await provider.ExecuteAsync(command, operation.Key, cancellationToken); }
        catch (BillingRefusedException refused)
        {
            operation.FailureCode = string.IsNullOrWhiteSpace(refused.Code) ? "refused" : refused.Code[..Math.Min(refused.Code.Length, BillingOperation.CodeMax)];
            return await SaveAsync(operation, BillingOperationState.Rejected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await SaveAsync(operation, BillingOperationState.Uncertain);
            throw;
        }
        catch (Exception)
        {
            // Whatever went wrong, the request may have arrived.
            return await SaveAsync(operation, BillingOperationState.Uncertain);
        }
        return string.IsNullOrWhiteSpace(reference) || reference.Length > FinancialEntry.ReferenceMax
            ? await SaveAsync(operation, BillingOperationState.Uncertain) : await AppliedAsync(operation, reference);
    }

    private async Task<ProviderFinding> FindAsync(BillingOperation operation, BillingCommand command, CancellationToken cancellationToken)
    {
        try { return await provider.FindAsync(command, operation.Key, cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { return new(ProviderAnswer.Unknown); }
    }

    /// <summary>The result and what follows from it are saved together.</summary>
    private Task<BillingOperation> AppliedAsync(BillingOperation operation, string reference)
    {
        operation.ProviderReference = reference;
        if (operation.Kind == CreateCustomer.Name)
            db.BillingCustomers.Add(new BillingCustomer
            {
                Id = Guid.NewGuid(), AccountId = operation.AccountId, Provider = operation.Provider, Environment = operation.Environment,
                ProviderCustomerId = reference, CreatedAt = clock.GetUtcNow(),
            });
        return SaveAsync(operation, BillingOperationState.Applied);
    }

    /// <summary>A caller who has gone can't erase what is known about a call already made, so this has its own time limit.</summary>
    private async Task<BillingOperation> SaveAsync(BillingOperation operation, BillingOperationState state)
    {
        var now = clock.GetUtcNow();
        (operation.State, operation.UpdatedAt) = (state, now);
        if (!operation.Open) operation.CompletedAt = now;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await db.SaveChangesAsync(limit.Token);
        return operation;
    }

    /// <summary>Read again under the lock: a copy loaded before it may be out of date.</summary>
    private async Task<BillingOperation?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var operation = await db.BillingOperations.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (operation is not null) await db.Entry(operation).ReloadAsync(cancellationToken);
        return operation;
    }

    private Task<BillingOperation?> OpenAsync(Guid accountId, CancellationToken cancellationToken) => db.BillingOperations.AsNoTracking().SingleOrDefaultAsync(o =>
        o.AccountId == accountId && o.Provider == provider.Provider && o.Environment == provider.Environment
        && (o.State == BillingOperationState.Pending || o.State == BillingOperationState.Sent || o.State == BillingOperationState.Uncertain), cancellationToken);

    private Task<BillingCustomer?> CustomerAsync(Guid accountId, CancellationToken cancellationToken) => db.BillingCustomers.AsNoTracking().SingleOrDefaultAsync(c =>
        c.AccountId == accountId && c.Provider == provider.Provider && c.Environment == provider.Environment, cancellationToken);

    private void SameProvider(BillingOperation operation)
    {
        if (operation.Provider != provider.Provider || operation.Environment != provider.Environment) throw new InvalidOperationException("This operation belongs to another provider or environment.");
    }

    private void Ready(BillingCommand command)
    {
        Clean();
        if ((provider.Capabilities & command.Needs) != command.Needs) throw new NotSupportedException("The billing provider can't do this.");
    }

    /// <summary>Each step must be saved for real before the call, and only its own rows with it.</summary>
    private void Clean()
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("A billing operation can't run inside a database transaction.");
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Save other changes before a billing operation.");
    }
}
