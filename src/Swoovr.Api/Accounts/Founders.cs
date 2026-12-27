using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Accounts;

public enum FounderGrantOutcome { Granted, AlreadyFounder, PlacesFull, NoVerifiedEmail, NotConfigured }
public sealed record FounderGrant(FounderGrantOutcome Outcome, int? Place = null, bool EmailSent = false);

/// <summary>#665 (D471): the result of an Admin granting or removing founding membership.</summary>
public enum FoundingChangeOutcome { Granted, Reinstated, Removed, Unchanged, Forbidden, InvalidReason, NotFound, NotMember, Conflict, Bot, NotEligible, PlacesFull, NoVerifiedEmail, NotConfigured }
public sealed record FoundingChange(FoundingChangeOutcome Outcome, bool Founding = false, int? Place = null, bool EmailSent = false);

/// <summary>
/// Founding membership (D63) and its recovery token (D65). Secrets come from configuration
/// `Founders:Secrets:{version}` as at least 64 hex characters (32 bytes); the highest version
/// issues new tokens and every configured version can still check old ones. Locally they come
/// from .local/docker.env; a managed key store is needed before any hosted environment.
/// </summary>
public sealed class Founders(IServiceProvider services, IConfiguration configuration, IEmailSender email, ILogger<Founders> log)
{
    /// <summary>DEFAULT: failed coupon attempts allowed per account per hour.</summary>
    public const int AttemptsPerHour = 5;
    private SwoovrDbContext Db => services.GetRequiredService<SwoovrDbContext>();
    private int Places => configuration.GetValue("Founders:Places", 1000);

    public IReadOnlyDictionary<int, byte[]> Secrets { get; } = ReadSecrets(configuration);
    public int? CurrentVersion => Secrets.Count == 0 ? null : Secrets.Keys.Max();

    /// <summary>
    /// Legacy payloads/fingerprints have version1 (or no version). Their source must stay secret1 even when founder
    /// coupons rotate. Missing1 means unavailable, never guessing another source under an old label. Hosted configurations must supply explicit feature keys (UAT preparation gate).
    /// </summary>
    public byte[]? DeriveLegacyKey(string purpose) => Secrets.TryGetValue(1, out var source)
        ? HMACSHA256.HashData(source, Encoding.UTF8.GetBytes(purpose)) : null;


    private static Dictionary<int, byte[]> ReadSecrets(IConfiguration configuration)
    {
        var secrets = new Dictionary<int, byte[]>();
        foreach (var child in configuration.GetSection("Founders:Secrets").GetChildren())
        {
            if (!int.TryParse(child.Key, out var version) || version < 1 || string.IsNullOrWhiteSpace(child.Value)) continue;
            // Issue 407: the same rule HostingPolicy enforces at startup, so a hosted API can't start with an ignored key.
            if (Swoovr.Hosting.HostingPolicy.FounderKey(child.Value) is { } bytes) secrets[version] = bytes;
        }
        return secrets;
    }

    /// <summary>
    /// Grants a founding place and issues the token. Places are numbered under a table lock so
    /// two grants can never take the same place or exceed the limit.
    /// </summary>
    public async Task<FounderGrant> GrantAsync(Account account, MemberProfile profile, Guid? actor, DateTimeOffset now, CancellationToken cancellationToken,
        Action<SwoovrDbContext, int>? alongside = null)
    {
        if (CurrentVersion is not { } version) return new(FounderGrantOutcome.NotConfigured);
        if (profile.FoundingMember) return new(FounderGrantOutcome.AlreadyFounder, profile.FounderPlace);
        if (account.Email is null) return new(FounderGrantOutcome.NoVerifiedEmail);
        var db = Db;
        var strategy = db.Database.CreateExecutionStrategy();
        var place = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE founder_places IN EXCLUSIVE MODE", cancellationToken);
            // Re-read under the lock: a concurrent grant or job run may have given this member a place already (D130:
            // never two places per member).
            if (await db.MemberProfiles.AsNoTracking().AnyAsync(p => p.AccountId == account.Id && p.FounderPlace != null, cancellationToken))
                return (int?)0;
            var next = (await db.FounderPlaces.MaxAsync(p => (int?)p.Place, cancellationToken) ?? 0) + 1;
            if (next > Math.Min(Places, FounderEligibility.Places)) return (int?)null;
            var held = new FounderPlace { Place = next, GrantedAt = now };
            db.FounderPlaces.Add(held);
            var token = NewToken(next, account.Email, version, now);
            db.FounderTokens.Add(token);
            // D130: allocation time (FoundingSince) and entitlement start are kept apart; DEFAULT both now.
            (profile.FoundingMember, profile.FoundingSince, profile.FounderPlace, profile.FounderEntitlementFrom) = (true, now, next, now);
            profile.FoundingPlusEndsAt = held.PlusEndsAt = FoundingPlus.RecordedEnd(profile); // D563
            Audit.Record(db, now, actor, actor is null ? "system" : "account", "founder.granted", "account", account.Id.ToString(), $"place:{next}");
            // #665: a staff grant's reason row commits in the same transaction as the place.
            alongside?.Invoke(db, next);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return next;
        });
        if (place is null) return new(FounderGrantOutcome.PlacesFull);
        if (place == 0) return new(FounderGrantOutcome.AlreadyFounder);
        var code = (await db.FounderTokens.FirstAsync(t => t.Place == place && t.Status == FounderTokenStatus.Valid, cancellationToken)).Code;
        var sent = await SendAsync(account, code, "granted", now, cancellationToken);
        return new(FounderGrantOutcome.Granted, place, sent);
    }

    /// <summary>
    /// #665 (D471): an Admin grants or removes founding membership with a written reason, from the account's Verification
    /// section. Admin only, never on the caller's own or a conflicted account, never on a bot or a staff-realm account.
    /// A grant keeps D130: ID or Photo verified first, and a new place comes from the same locked 1,000-place allocation as
    /// the daily job, so it never collides or passes the limit. A removal keeps the place on the profile (places are never
    /// reassigned, D144) and invalidates its recovery codes; a later grant reinstates that same place with its original
    /// dates (D65: no new free period) and emails a new code. Repeating either is a no-op. The reason is stored on the staff
    /// override row; the audit log keeps ids and the place only (D70).
    /// </summary>
    public async Task<FoundingChange> ChangeByStaffAsync(Guid id, bool grant, string? reason, Guid actor, AccountRole role, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (role != AccountRole.Admin) return new(FoundingChangeOutcome.Forbidden);
        if (FoundingReason.Normalise(reason) is not { } written) return new(FoundingChangeOutcome.InvalidReason);
        var db = Db;
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, id, cancellationToken);
        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null) return new(FoundingChangeOutcome.NotFound);
        var profile = account.Realm == AccountRealm.Members ? await db.MemberProfiles.FindAsync([id], cancellationToken) : null;
        if (profile is null) return new(FoundingChangeOutcome.NotMember);
        if (await StaffAccessEndpoints.ExcludedAsync(db, actor, [id], cancellationToken)) return new(FoundingChangeOutcome.Conflict);
        if (profile.Bot) return new(FoundingChangeOutcome.Bot);
        if (profile.FoundingMember == grant) return new(FoundingChangeOutcome.Unchanged, profile.FoundingMember, profile.FounderPlace);
        void Record(SwoovrDbContext context) => context.VerificationOverrides.Add(new VerificationOverride
        {
            Id = Guid.NewGuid(), AccountId = id, Badge = VerificationBadge.Founding, Applied = grant, ReasonCode = FoundingReason.Code,
            Note = written, At = now, By = actor, ByRole = role,
        });
        if (!grant)
        {
            profile.FoundingMember = false;
            if (profile.FounderPlace is { } held)
                foreach (var token in await db.FounderTokens.Where(t => t.Place == held && t.Status == FounderTokenStatus.Valid).ToListAsync(cancellationToken))
                    (token.Status, token.InvalidatedAt, token.InvalidatedReason) = (FounderTokenStatus.Invalidated, now, "admin-removed");
            Record(db);
            Audit.Record(db, now, actor, "account", "founder.removed", "account", id.ToString(), profile.FounderPlace is { } p ? $"place:{p}" : null);
            await db.SaveChangesAsync(cancellationToken);
            return new(FoundingChangeOutcome.Removed, false, profile.FounderPlace);
        }
        // D130, D469: a staff grant still needs ID or a current Photo Verified (one past its end doesn't count).
        if (!IdVerificationPolicy.Current(profile) && !PhotoVerificationPolicy.Current(profile, now)) return new(FoundingChangeOutcome.NotEligible);
        if (CurrentVersion is not { } version) return new(FoundingChangeOutcome.NotConfigured);
        if (account.Email is null) return new(FoundingChangeOutcome.NoVerifiedEmail);
        if (profile.FounderPlace is { } place)
        {
            // The code is the HMAC of the verified email (D65), so the same email gets the same code back: the row a removal
            // invalidated becomes valid again, and any other code for this place stops working.
            var code = FounderTokenCodec.Issue(account.Email, version, Secrets[version]);
            foreach (var old in await db.FounderTokens.Where(t => t.Place == place && t.Status == FounderTokenStatus.Valid && t.Code != code).ToListAsync(cancellationToken))
                (old.Status, old.InvalidatedAt, old.InvalidatedReason) = (FounderTokenStatus.Invalidated, now, "reinstated");
            var token = await db.FounderTokens.SingleOrDefaultAsync(t => t.Code == code && t.Place == place, cancellationToken);
            if (token is null) db.FounderTokens.Add(token = NewToken(place, account.Email, version, now));
            else (token.Status, token.InvalidatedAt, token.InvalidatedReason) = (FounderTokenStatus.Valid, null, null);
            // The original allocation and benefit start stay (D65, D130).
            (profile.FoundingMember, profile.FoundingSince, profile.FounderEntitlementFrom) = (true, profile.FoundingSince ?? now, profile.FounderEntitlementFrom ?? profile.FoundingSince ?? now);
            Record(db);
            Audit.Record(db, now, actor, "account", "founder.reinstated", "account", id.ToString(), $"place:{place}");
            await db.SaveChangesAsync(cancellationToken);
            return new(FoundingChangeOutcome.Reinstated, true, place, await SendAsync(account, token.Code, "reinstated", now, cancellationToken));
        }
        var result = await GrantAsync(account, profile, actor, now, cancellationToken, (context, _) => Record(context));
        return result.Outcome switch
        {
            FounderGrantOutcome.Granted => new(FoundingChangeOutcome.Granted, true, result.Place, result.EmailSent),
            FounderGrantOutcome.AlreadyFounder => new(FoundingChangeOutcome.Unchanged, true, result.Place),
            FounderGrantOutcome.PlacesFull => new(FoundingChangeOutcome.PlacesFull),
            FounderGrantOutcome.NoVerifiedEmail => new(FoundingChangeOutcome.NoVerifiedEmail),
            _ => new(FoundingChangeOutcome.NotConfigured),
        };
    }

    /// <summary>
    /// The daily founder allocation job (D130), run by cron as `founders allocate`. Stamps the eligibility time of members
    /// who meet every condition but have none yet, then grants the remaining places one at a time in eligibility order;
    /// each grant is its own locked transaction, the database refuses a place above 1,000 or a second place for a member,
    /// and the run stops once every place is taken. Counts only are returned.
    /// </summary>
    public async Task<FounderAllocationView> AllocateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = Db;
        var stamped = 0;
        var unstamped = await (from p in db.MemberProfiles
                               join a in db.Accounts on p.AccountId equals a.Id
                               where a.Realm == AccountRealm.Members && p.FounderEligibleAt == null && p.FounderPlace == null
                                     && (p.IdStatus == VerificationStatus.Verified && p.DobCheck == DobCheck.None && p.NameCheck == NameCheck.None
                                         || p.PhotoStatus == VerificationStatus.Verified && (p.PhotoVerifiedUntil == null || p.PhotoVerifiedUntil > now))
                               select new { Profile = p, a.Status }).ToListAsync(cancellationToken);
        foreach (var row in unstamped.Where(r => FounderEligibility.Stamp(r.Profile, r.Status, now)))
        {
            Audit.Record(db, now, null, "system", "founder.eligible", "account", row.Profile.AccountId.ToString());
            stamped++;
        }
        await db.SaveChangesAsync(cancellationToken);
        var (allocated, skipped) = (0, 0);
        var taken = await db.FounderPlaces.CountAsync(cancellationToken);
        if (taken < FounderEligibility.Places)
        {
            var queue = await (from p in db.MemberProfiles
                               join a in db.Accounts on p.AccountId equals a.Id
                               where a.Realm == AccountRealm.Members && p.FounderEligibleAt != null && p.FounderPlace == null
                               select new { Profile = p, Account = a }).ToListAsync(cancellationToken);
            var order = FounderEligibility.Allocate(queue.Select(q => (q.Profile.AccountId, q.Profile.FounderEligibleAt!.Value,
                FounderEligibility.Meets(q.Profile, q.Account.Status, now), q.Profile.FoundingMember)), taken);
            foreach (var id in order)
            {
                var row = queue.Single(q => q.Profile.AccountId == id);
                var grant = await GrantAsync(row.Account, row.Profile, null, now, cancellationToken);
                if (grant.Outcome == FounderGrantOutcome.Granted) allocated++;
                else if (grant.Outcome == FounderGrantOutcome.PlacesFull) break;
                else skipped++;
            }
        }
        var left = FounderEligibility.Places - await db.FounderPlaces.CountAsync(cancellationToken);
        Audit.Record(db, now, null, "cli", "founder.allocation-run", null, null, $"stamped:{stamped};allocated:{allocated};skipped:{skipped};left:{left}");
        await db.SaveChangesAsync(cancellationToken);
        return new(stamped, allocated, skipped, left);
    }

    /// <summary>Re-sends the account's current valid token (for example at a deletion request).</summary>
    public async Task<bool?> ResendAsync(Account account, MemberProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!profile.FoundingMember || profile.FounderPlace is not { } place || account.Email is null) return null;
        var token = await CurrentTokenAsync(place, account.Email, cancellationToken);
        if (token is null) return null;
        return await SendAsync(account, token.Code, "resent", now, cancellationToken);
    }

    /// <summary>
    /// Owner answer (D65): when a founder's verified email changes, issue a token for the new
    /// address and invalidate the old ones for that place. Non-founders get nothing.
    /// </summary>
    public async Task ReissueForEmailChangeAsync(Account account, MemberProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!profile.FoundingMember || profile.FounderPlace is not { } place || account.Email is null || CurrentVersion is not { } version) return;
        if (await CurrentTokenAsync(place, account.Email, cancellationToken) is not null) return;
        var db = Db;
        foreach (var old in await db.FounderTokens.Where(t => t.Place == place && t.Status == FounderTokenStatus.Valid).ToListAsync(cancellationToken))
            (old.Status, old.InvalidatedAt, old.InvalidatedReason) = (FounderTokenStatus.Invalidated, now, "email-changed");
        var token = NewToken(place, account.Email, version, now);
        db.FounderTokens.Add(token);
        Audit.Record(db, now, account.Id, "system", "founder.reissued", "founder-token", token.Id.ToString(), "email-changed");
        await db.SaveChangesAsync(cancellationToken);
        await SendAsync(account, token.Code, "reissued", now, cancellationToken);
    }

    /// <summary>Failed coupon attempts by this account in the last hour (from the audit log).</summary>
    public Task<int> RecentFailuresAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Db.AuditEntries.CountAsync(a => a.ActorAccountId == accountId && a.Action == "coupon.rejected" && a.At > now.AddHours(-1), cancellationToken);

    private async Task<FounderToken?> CurrentTokenAsync(int place, string verifiedEmail, CancellationToken cancellationToken)
    {
        var valid = await Db.FounderTokens.Where(t => t.Place == place && t.Status == FounderTokenStatus.Valid).ToListAsync(cancellationToken);
        return valid.FirstOrDefault(t => Secrets.TryGetValue(t.SecretVersion, out var secret) && FounderTokenCodec.Matches(t.Code, t.SecretVersion, verifiedEmail, secret));
    }

    private FounderToken NewToken(int place, string verifiedEmail, int version, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), Place = place, Code = FounderTokenCodec.Issue(verifiedEmail, version, Secrets[version]),
        SecretVersion = version, Status = FounderTokenStatus.Valid, IssuedAt = now,
    };

    private async Task<bool> SendAsync(Account account, string code, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sent = await email.SendAsync(new EmailMessage(account.Email!, "Your Swoovr founder code",
            $"""
            Thank you for being one of Swoovr's founding members.

            Your founder code is:

            {code}

            Keep this email. If you ever delete your Swoovr account and come back with the same email address, enter this code on the coupon code screen to restore your founding status.

            To make recovery possible after account deletion, we keep the founder recovery-token record unless you choose "Also delete my founder recovery token" when deleting your account. You can later ask Swoovr Support to remove it at https://swoovr.com/support. Removing the record means founding status cannot be restored with this code.

            The code only works with this email address. If you change your email in Swoovr, we'll send you a new code and this one stops working.

            — Swoovr (RePass Cloud Pty Ltd)
            """,
            // Issue 355 (06-founder-code, approved): same wording in the branded layout.
            CodeHtml(EmailBranding.Read(key => configuration[key]), code)), cancellationToken);
        var db = Db;
        Audit.Record(db, now, null, "system", sent ? "founder.email-sent" : "founder.email-failed", "account", account.Id.ToString(), reason);
        await db.SaveChangesAsync(cancellationToken);
        if (!sent) log.LogWarning("Founder code email was not sent for account {Account}.", account.Id);
        return sent;
    }

    /// <summary>Issue 355 (06-founder-code, approved): same wording in the branded layout.</summary>
    public static string CodeHtml(EmailBranding branding, string code) =>
        EmailHtml.Page(branding, "Keep this email: it restores your founding status.", "Thank you for being a founding member",
            EmailHtml.P("Thank you for being one of Swoovr's founding members. Your founder code is:")
            + EmailHtml.Code(code)
            + EmailHtml.P("**Keep this email.** If you ever delete your Swoovr account and come back with the same email address, enter this code on the coupon code screen to restore your founding status.")
            + EmailHtml.Small("To make recovery possible after account deletion, we keep the founder recovery-token record unless you choose \"Also delete my founder recovery token\" when deleting your account. You can later ask Swoovr Support to remove it at https://swoovr.com/support. Removing the record means founding status cannot be restored with this code.")
            + EmailHtml.Small("The code only works with this email address. If you change your email in Swoovr, we'll send you a new code and this one stops working."),
            EmailHtml.MemberFooter);
}
