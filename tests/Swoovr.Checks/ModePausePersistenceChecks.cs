using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

// D535 (issue 832): a paused mode on real PostgreSQL, fictional adults only. The stored time, mode isolation, the locked
// request check (D534) closing with the mode, the database-side discovery filter, the export, and the cascade.
static class ModePausePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = owner, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = owner, PublicId = Guid.NewGuid(), DisplayName = "Fictional mode pause", AgeStatus = AgeStatus.Attested });
            foreach (var mode in new[] { ConnectionModeIds.Dating, ConnectionModeIds.Friends })
                db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now, PausedAt = mode == ConnectionModeIds.Dating ? now : null });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var modes = await db.MemberModes.Where(m => m.AccountId == owner).ToDictionaryAsync(m => m.ModeId);
            check("D535 the pause is stored for one mode only", modes["dating"].PausedAt is not null && modes["friends"].PausedAt is null);
            check("D535 Enabled, Visible and the request switch keep their own values", modes["dating"] is { Enabled: true, Visible: true, RequestsPausedAt: null });
            // The same filter Explore, Near me, Traveller Search and the visitor list apply in the database.
            var listed = await db.MemberModes.Where(m => m.AccountId == owner && m.Enabled && m.Visible && m.PausedAt == null).Select(m => m.ModeId).ToListAsync();
            check("D535 the discovery filter leaves the paused mode out and keeps the other", listed.SequenceEqual(["friends"]));
            await using var transaction = await db.Database.BeginTransactionAsync();
            check("D535 a paused mode takes no new requests under the lock", !await RequestEndpoints.TakesRequestsLockedAsync(db, owner, "dating", default));
            check("D535 the other mode still takes requests", await RequestEndpoints.TakesRequestsLockedAsync(db, owner, "friends", default));
            await transaction.CommitAsync();
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), now, default));
            check("D535 the member's export holds when they paused a mode", export.Contains("\"PausedAt\":\"") && export.Contains("\"PausedAt\":null"));
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == owner));
            await db.SaveChangesAsync();
            check("D535 the pause goes with the account", !await db.MemberModes.AnyAsync(m => m.AccountId == owner));
        }
    }
}
