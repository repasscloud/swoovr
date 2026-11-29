using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Retention;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
namespace Swoovr.Api.Policies;

/// <summary>
/// D474 (#663): a member acknowledges the Privacy Notice in force once per version. It is recorded in policy_acceptances
/// under <see cref="PrivacyNoticeVersion.AcknowledgementKey"/> with the notice text's SHA-256, never inferred from
/// reading the page or signing in. Acknowledging is not consent to any sensitive detail (D473).
/// </summary>
public sealed class PrivacyNoticeService(SwoovrDbContext db, TimeProvider clock)
{
    public async Task<PrivacyNoticeState> StateAsync(Guid account, CancellationToken token)
    {
        var key = PrivacyNoticeVersion.AcknowledgementKey;
        var row = await db.Set<PolicyAcceptance>().AsNoTracking().SingleOrDefaultAsync(a => a.AccountId == account && a.Version == key, token);
        return new(PrivacyNoticeVersion.Current, row is not null && row.ContentSha256 == PrivacyNoticeVersion.ContentSha256, row?.AcceptedAt);
    }

    public async Task<bool> RequiredAsync(Guid account, CancellationToken token) => !(await StateAsync(account, token)).Acknowledged;

    /// <summary>Null when the version isn't the one in force or the account can't record it.</summary>
    public async Task<PrivacyNoticeState?> AcknowledgeAsync(Guid account, string? version, CancellationToken token)
    {
        if (version != PrivacyNoticeVersion.Current) return null;
        await using var owner = await AccountLifecycleLease.AcquireAsync(db, account, token);
        await using var authority = await PreservationLease.SharedAsync(db, token);
        if (!await db.Accounts.AnyAsync(a => a.Id == account && a.Realm == AccountRealm.Members && a.Status == AccountStatus.Active, token)) return null;
        var key = PrivacyNoticeVersion.AcknowledgementKey;
        var existing = await db.Set<PolicyAcceptance>().SingleOrDefaultAsync(a => a.AccountId == account && a.Version == key, token);
        if (existing is not null && existing.ContentSha256 == PrivacyNoticeVersion.ContentSha256) return await StateAsync(account, token);
        var now = clock.GetUtcNow();
        if (existing is null) db.Set<PolicyAcceptance>().Add(new() { AccountId = account, Version = key, ContentSha256 = PrivacyNoticeVersion.ContentSha256, AcceptedAt = now });
        else { existing.ContentSha256 = PrivacyNoticeVersion.ContentSha256; existing.AcceptedAt = now; }
        Audit.Record(db, now, account, "account", "privacy-notice.acknowledged", "privacy-notice-version", key);
        await db.SaveChangesAsync(token);
        return await StateAsync(account, token);
    }
}
