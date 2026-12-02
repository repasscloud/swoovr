using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

// D534 (issue 833): pausing new requests per mode, on real PostgreSQL with fictional adults only. Covers the stored
// setting, mode isolation, the audit, the export, and the row lock the send takes so a pause racing a send can't slip
// a request through.
static class RequestPausePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var (owner, other) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { owner, other })
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional pause " + id.ToString()[..4], AgeStatus = AgeStatus.Attested });
            }
            foreach (var mode in new[] { ConnectionModeIds.Dating, ConnectionModeIds.Friends })
                db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now });
            await db.SaveChangesAsync();

            var dating = await db.MemberModes.SingleAsync(m => m.AccountId == owner && m.ModeId == ConnectionModeIds.Dating);
            check("D534 new requests are open by default", dating.RequestsPausedAt is null);
            check("D534 pausing changes the setting", RequestEndpoints.SetRequestsPaused(db, dating, true, now));
            await db.SaveChangesAsync();
            check("D534 pausing again changes nothing and keeps the first time",
                !RequestEndpoints.SetRequestsPaused(db, dating, true, now.AddMinutes(5)) && dating.RequestsPausedAt == now);
            check("D534 the pause is audited without content", await db.AuditEntries.CountAsync(a => a.ActorAccountId == owner && a.Action == "mode.requests-paused" && a.TargetId == "dating") == 1);
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var modes = await db.MemberModes.Where(m => m.AccountId == owner).ToDictionaryAsync(m => m.ModeId);
            check("D534 only the chosen mode is paused (mode isolation)", modes["dating"].RequestsPausedAt is not null && modes["friends"].RequestsPausedAt is null);
            check("D534 the profile stays shown while requests are paused", modes["dating"] is { Enabled: true, Visible: true });
            await using var transaction = await db.Database.BeginTransactionAsync();
            check("D534 the locked read sees the pause", !await RequestEndpoints.TakesRequestsLockedAsync(db, owner, "dating", default));
            check("D534 another mode stays open under the lock", await RequestEndpoints.TakesRequestsLockedAsync(db, owner, "friends", default));
            check("D534 a member without the mode row reads as open", await RequestEndpoints.TakesRequestsLockedAsync(db, other, "dating", default));
            await transaction.CommitAsync();
        }
        var export = JsonSerializer.Serialize(await BuildExportAsync(options, owner, now));
        check("D534 the member's export holds when they paused requests", export.Contains("\"RequestsPausedAt\":\"") && export.Contains("\"RequestsPausedAt\":null"));

        // Race 1: a resume is being saved while a send checks. The send waits for it and sees the committed answer.
        await using (var saving = new SwoovrDbContext(options))
        await using (var sending = new SwoovrDbContext(options))
        {
            await using var save = await saving.Database.BeginTransactionAsync();
            var row = await saving.MemberModes.SingleAsync(m => m.AccountId == owner && m.ModeId == "dating");
            RequestEndpoints.SetRequestsPaused(saving, row, false, now.AddMinutes(1));
            await saving.SaveChangesAsync();
            await using var send = await sending.Database.BeginTransactionAsync();
            var read = RequestEndpoints.TakesRequestsLockedAsync(sending, owner, "dating", default);
            await Task.Delay(400);
            check("D534 a send waits while a pause change is being saved", !read.IsCompleted);
            await save.CommitAsync();
            check("D534 the waiting send sees the resume once it is saved", await read.WaitAsync(TimeSpan.FromSeconds(10)));
            await send.CommitAsync();
        }
        // Race 2: a pause being saved and then abandoned leaves requests open.
        await using (var saving = new SwoovrDbContext(options))
        await using (var sending = new SwoovrDbContext(options))
        {
            await using var save = await saving.Database.BeginTransactionAsync();
            var row = await saving.MemberModes.SingleAsync(m => m.AccountId == owner && m.ModeId == "dating");
            RequestEndpoints.SetRequestsPaused(saving, row, true, now.AddMinutes(2));
            await saving.SaveChangesAsync();
            await using var send = await sending.Database.BeginTransactionAsync();
            var read = RequestEndpoints.TakesRequestsLockedAsync(sending, owner, "dating", default);
            await Task.Delay(400);
            check("D534 a send waits for an unfinished pause", !read.IsCompleted);
            await save.RollbackAsync();
            check("D534 an abandoned pause leaves requests open", await read.WaitAsync(TimeSpan.FromSeconds(10)));
            await send.CommitAsync();
        }
        // Race 3: a send holds the lock first; a pause waits until the request is saved, so the request stays pending.
        await using (var saving = new SwoovrDbContext(options))
        await using (var sending = new SwoovrDbContext(options))
        {
            await using var send = await sending.Database.BeginTransactionAsync();
            check("D534 the send reads open and holds the row", await RequestEndpoints.TakesRequestsLockedAsync(sending, owner, "dating", default));
            var (low, high) = ConnectionRequest.Pair(owner, other);
            var request = new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = other, ToAccountId = owner, PairLow = low, PairHigh = high, ModeId = "dating",
                Status = ConnectionRequestStatus.Pending, CreatedAt = now };
            sending.ConnectionRequests.Add(request);
            await sending.SaveChangesAsync();
            await using var save = await saving.Database.BeginTransactionAsync();
            var row = await saving.MemberModes.SingleAsync(m => m.AccountId == owner && m.ModeId == "dating");
            RequestEndpoints.SetRequestsPaused(saving, row, true, now.AddMinutes(3));
            var pause = saving.SaveChangesAsync();
            await Task.Delay(400);
            check("D534 a pause waits for a send already under way", !pause.IsCompleted);
            await send.CommitAsync();
            await pause.WaitAsync(TimeSpan.FromSeconds(10));
            await save.CommitAsync();
            await using var db = new SwoovrDbContext(options);
            check("D534 the request saved before the pause stays pending and answerable",
                await db.ConnectionRequests.AnyAsync(r => r.Id == request.Id && r.Status == ConnectionRequestStatus.Pending)
                && ConnectionRequestPolicy.MayAnswer(request, owner, ConnectionRequestPolicy.Answer.Accept));
            check("D534 and the pause is saved after it", await db.MemberModes.AnyAsync(m => m.AccountId == owner && m.ModeId == "dating" && m.RequestsPausedAt != null));
        }
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.RemoveRange(await db.Accounts.Where(a => a.Id == owner || a.Id == other).ToListAsync());
            await db.SaveChangesAsync();
            check("D534 the setting goes with the account", !await db.MemberModes.AnyAsync(m => m.AccountId == owner));
        }
    }

    private static async Task<object> BuildExportAsync(DbContextOptions<SwoovrDbContext> options, Guid owner, DateTimeOffset now)
    {
        await using var db = new SwoovrDbContext(options);
        return await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), now, default);
    }
}
