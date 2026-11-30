using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swoovr.Api.Connections;
using Swoovr.Domain;

namespace Swoovr.Api.Notifications;

/// <summary>
/// D493 (issue 733): the header's counts (notifications, connection requests, unread chats) update live. After a save that
/// adds or changes a notification, a connection request or a conversation read, each member it touches gets a "counts"
/// push on the messaging hub, and their badges read GET /api/me/notifications again. The push carries nothing: no count,
/// no name, no content, so it needs no audience check beyond the hub's own sign-in. New messages already arrive as
/// "message" pushes, which the badges listen to as well. Writes made by bulk updates or by another process (the worker)
/// aren't seen here; the badges' 30-second refresh still covers them. PR 738 review: a save inside an explicit transaction
/// is signalled only once that transaction commits (and never if it rolls back), so the badges never re-read before the
/// change is visible.
/// </summary>
public sealed class CountsSignalInterceptor(IHubContext<MessagesHub> hub, ILogger<CountsSignalInterceptor> log) : SaveChangesInterceptor, IDbTransactionInterceptor
{
    /// <summary>Members to signal when the open transaction commits, by transaction.</summary>
    private readonly ConcurrentDictionary<Guid, HashSet<Guid>> afterCommit = new();
    public const string Event = "counts";

    private readonly ConcurrentDictionary<DbContext, HashSet<Guid>> pending = new();

    /// <summary>The members whose counts a save changes, from the entities it adds or modifies.</summary>
    public static HashSet<Guid> Affected(DbContext context)
    {
        var members = new HashSet<Guid>();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            switch (entry.Entity)
            {
                case Notification n: members.Add(n.AccountId); break;
                case ConnectionRequest r: members.Add(r.FromAccountId); members.Add(r.ToAccountId); break;
                case ConversationRead read: members.Add(read.AccountId); break;
                // D498 (#41): archiving takes a chat out of the Chats badge.
                case ConversationArchive archive: members.Add(archive.AccountId); break;
            }
        }
        members.Remove(Guid.Empty);
        return members;
    }

    /// <summary>For writes the interceptor can't see (raw SQL such as a chat read): push "counts" to one member.</summary>
    public static async Task SendAsync(IHubContext<MessagesHub> hub, Guid member)
    {
        try { await hub.Clients.Group(MessagesHub.Group(member)).SendAsync(Event, CancellationToken.None); }
        catch (Exception) { } // the badges' refresh covers a missed push
    }

    private void Capture(DbContext? context)
    {
        if (context is null) return;
        var members = Affected(context);
        if (members.Count > 0) pending[context] = members;
        else pending.TryRemove(context, out _);
    }

    private async Task SignalAsync(DbContext? context)
    {
        if (context is null || !pending.TryRemove(context, out var members)) return;
        // Inside an explicit transaction: wait for its commit (TransactionCommitted below).
        if (context.Database.CurrentTransaction is { } open)
        {
            afterCommit.AddOrUpdate(open.TransactionId, members, (_, existing) => { existing.UnionWith(members); return existing; });
            return;
        }
        await SendAllAsync(members);
    }

    private async Task SendAllAsync(IEnumerable<Guid> members)
    {
        foreach (var member in members)
        {
            try { await hub.Clients.Group(MessagesHub.Group(member)).SendAsync(Event, CancellationToken.None); }
            catch (Exception error) { log.LogDebug("Counts signal not sent ({Kind}).", error.GetType().Name); }
        }
    }

    private void Forget(DbContext? context) { if (context is not null) pending.TryRemove(context, out _); }

    public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
    { Capture(data.Context); return result; }
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken token = default)
    { Capture(data.Context); return ValueTask.FromResult(result); }
    public override int SavedChanges(SaveChangesCompletedEventData data, int result)
    { _ = SignalAsync(data.Context); return result; }
    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken token = default)
    { await SignalAsync(data.Context); return result; }
    public override void SaveChangesFailed(DbContextErrorEventData data) => Forget(data.Context);
    public override Task SaveChangesFailedAsync(DbContextErrorEventData data, CancellationToken token = default) { Forget(data.Context); return Task.CompletedTask; }
    public override void SaveChangesCanceled(DbContextEventData data) => Forget(data.Context);

    // IDbTransactionInterceptor: the rest keep their default (pass-through) implementations.
    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData data)
    { if (afterCommit.TryRemove(data.TransactionId, out var members)) _ = SendAllAsync(members); }
    public async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData data, CancellationToken token = default)
    { if (afterCommit.TryRemove(data.TransactionId, out var members)) await SendAllAsync(members); }
    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData data) => afterCommit.TryRemove(data.TransactionId, out _);
    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData data, CancellationToken token = default)
    { afterCommit.TryRemove(data.TransactionId, out _); return Task.CompletedTask; }
    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData data) => afterCommit.TryRemove(data.TransactionId, out _);
    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData data, CancellationToken token = default)
    { afterCommit.TryRemove(data.TransactionId, out _); return Task.CompletedTask; }
    public override Task SaveChangesCanceledAsync(DbContextEventData data, CancellationToken token = default) { Forget(data.Context); return Task.CompletedTask; }
}
