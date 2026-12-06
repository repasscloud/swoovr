using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Accounts;

/// <summary>One safety/account lifecycle writer per account, including across API replicas/operator jobs. Nested use is reentrant.</summary>
public sealed class AccountLifecycleLease : IAsyncDisposable
{
    public const int Namespace = 0x41434354;
    public const int RegistrationNamespace = 0x52454749;
    public const int MediaNamespace = 0x4D454449;
    /// <summary>Q218.1 A (D522): one writer at a time for Trust and Safety Leader appointments, across API replicas and the CLI,
    /// so the count of leaders and the grant are atomic (PR 923 review). Always taken after any account lease, never before.</summary>
    public const int LeaderNamespace = 0x54534C44;
    public static int Key(Guid account) => BinaryPrimitives.ReadInt32BigEndian(SHA256.HashData(account.ToByteArray()));
    private readonly SwoovrDbContext db;
    private readonly int key, space;
    private int disposed;
    private AccountLifecycleLease(SwoovrDbContext db, int key, int space) { this.db = db; this.key = key; this.space = space; }
    /// <summary>Unknown member mappings serialize by authenticated issuer/subject before allocating an account-state lock.</summary>
    public static async Task<AccountLifecycleLease> AcquireRegistrationAsync(SwoovrDbContext db,string issuer,string subject,CancellationToken token)
    {
        var identity = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(issuer + "\0" + subject)).AsSpan(0,16));
        return await OpenAsync(db,identity,RegistrationNamespace,false,token) ?? throw new InvalidOperationException("Registration lease unavailable.");
    }
    public static async Task<AccountLifecycleLease> AcquireAsync(SwoovrDbContext db, Guid account, CancellationToken token) =>
        await OpenAsync(db, account, Namespace, false, token) ?? throw new InvalidOperationException("Media lease unavailable.");
    public static Task<AccountLifecycleLease?> TryAcquireAsync(SwoovrDbContext db, Guid account, CancellationToken token) => OpenAsync(db, account, Namespace, true, token);
    public static async Task<AccountLifecycleLease> AcquireMediaAsync(SwoovrDbContext db, Guid account, CancellationToken token) =>
        await OpenAsync(db, account, MediaNamespace, false, token) ?? throw new InvalidOperationException("Media lease unavailable.");
    public static Task<AccountLifecycleLease?> TryAcquireMediaAsync(SwoovrDbContext db, Guid account, CancellationToken token) => OpenAsync(db, account, MediaNamespace, true, token);
    /// <summary>Q218.1 A: serialises every Trust and Safety Leader grant (API and CLI) around the global two-leader count.</summary>
    public static async Task<AccountLifecycleLease> AcquireLeaderAppointmentsAsync(SwoovrDbContext db, CancellationToken token) =>
        await OpenAsync(db, Guid.Empty, LeaderNamespace, false, token) ?? throw new InvalidOperationException("Leader lease unavailable.");
    public static async Task<IAsyncDisposable> AcquireManyAsync(SwoovrDbContext db, IEnumerable<Guid> accounts, CancellationToken token)
    {
        var acquired = new List<AccountLifecycleLease>();
        try
        {
            foreach (var account in accounts.GroupBy(Key).OrderBy(group => group.Key).Select(group => group.First())) acquired.Add(await AcquireAsync(db, account, token));
            return new LeaseSet(acquired);
        }
        catch { await new LeaseSet(acquired).DisposeAsync(); throw; }
    }
    private sealed class LeaseSet(List<AccountLifecycleLease> acquired) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // Always attempt all releases even when one connection command fails.
            Exception? failure = null;
            foreach (var lease in acquired.AsEnumerable().Reverse())
                try { await lease.DisposeAsync(); } catch (Exception error) { failure ??= error; }
            if (failure is not null) throw failure;
        }
    }
    private static async Task<AccountLifecycleLease?> OpenAsync(SwoovrDbContext db, Guid account, int space, bool tryOnly, CancellationToken token)
    {
        var key = Key(account);
        await db.Database.OpenConnectionAsync(token);
        try
        {
            if (tryOnly)
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT pg_try_advisory_lock(@namespace, @key)";
                var ns = command.CreateParameter(); ns.ParameterName = "namespace"; ns.Value = space; command.Parameters.Add(ns);
                var id = command.CreateParameter(); id.ParameterName = "key"; id.Value = key; command.Parameters.Add(id);
                if (await command.ExecuteScalarAsync(token) is not true) { await db.Database.CloseConnectionAsync(); return null; }
            }
            else await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({space}, {key})", token);
            return new(db, key, space);
        }
        catch
        {
            // Acquisition may have completed before cancellation was observed; release on the same session.
            try { using var release = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({space}, {key})", release.Token); }
            finally { await db.Database.CloseConnectionAsync(); }
            throw;
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { using var release = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({space}, {key})", release.Token); }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
