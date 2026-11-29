using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Verification;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D476 (Q199, #656): the retention run ends a manual (staff) Photo Verified after 12 months, as it does a photo-check award,
/// against throwaway PostgreSQL. Fictional adults only.
/// </summary>
static class PhotoManualExpiryPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options);
        var now = DateTimeOffset.UtcNow;
        var (due, current, revoked) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { due, current, revoked })
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "fictional-" + id, Realm = AccountRealm.Members,
                Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        MemberProfile Profile(Guid id) => new() { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional Photo Tester", AgeStatus = AgeStatus.Attested };
        var (dueProfile, currentProfile, revokedProfile) = (Profile(due), Profile(current), Profile(revoked));
        PhotoVerificationPolicy.Override(dueProfile, true, now.AddMonths(-12).AddMinutes(-1));
        PhotoVerificationPolicy.Override(currentProfile, true, now.AddMonths(-11));
        PhotoVerificationPolicy.Override(revokedProfile, true, now.AddMonths(-13));
        PhotoVerificationPolicy.Override(revokedProfile, false, now.AddMonths(-12).AddDays(-1));
        db.MemberProfiles.AddRange(dueProfile, currentProfile, revokedProfile);
        await db.SaveChangesAsync();

        var ended = await PhotoVerificationEndpoints.ExpireAwardsAsync(db, now, CancellationToken.None);
        async Task<MemberProfile> Read(Guid id) => await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == id);
        var (afterDue, afterCurrent, afterRevoked) = (await Read(due), await Read(current), await Read(revoked));
        check("D476: the retention run ends a manual Photo Verified after 12 months", ended >= 1
            && afterDue is { PhotoStatus: VerificationStatus.Expired, PhotoVerifiedUntil: null });
        check("D476: the expiry of a manual award is audited like a photo-check award",
            await db.AuditEntries.AnyAsync(a => a.Action == "verification.photoVerified.expired" && a.TargetId == due.ToString() && a.ActorAccountId == null));
        check("D476: a manual award before its end stays", afterCurrent is { PhotoStatus: VerificationStatus.Verified, PhotoManual: true }
            && afterCurrent.PhotoVerifiedUntil is { } until && until > now);
        check("D476: a revoked manual award has no end to run out", afterRevoked is { PhotoStatus: VerificationStatus.NotStarted, PhotoVerifiedUntil: null }
            && !await db.AuditEntries.AnyAsync(a => a.Action == "verification.photoVerified.expired" && a.TargetId == revoked.ToString()));
    }
}
