using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// #665 (D471): an Admin grants or removes founding membership with a written reason, against throwaway PostgreSQL with a
/// recording email sink (no delivery). Fictional adults only.
/// </summary>
static class FoundingMemberPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(options);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)23, 32).ToArray()),
        }).Build();
        var sink = new Sink();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton<IConfiguration>(config); services.AddSingleton<IEmailSender>(sink); services.AddScoped<Founders>();
        services.AddSwoovrPersistence(source.Database.GetDbConnection().ConnectionString);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var founders = scope.ServiceProvider.GetRequiredService<Founders>();
        var now = PgClock.UtcNow;
        var (admin, member, unverified, bot, staffOnly, conflicted) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Account Staff(Guid id) => new() { Id = id, Issuer = "https://issuer.example.test/realms/staff", Subject = "fictional-" + id, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now };
        Account Member(Guid id, string name) => new() { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "fictional-" + id, Email = $"fictional.{name}@example.test",
            Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now };
        MemberProfile Profile(Guid id, bool verified) => new() { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional Founder Tester", AgeStatus = AgeStatus.Attested,
            IdStatus = verified ? VerificationStatus.Verified : VerificationStatus.NotStarted, IdCheckedAt = verified ? now : null };
        db.Accounts.AddRange(Staff(admin), Staff(staffOnly), Member(member, "founder-grant"), Member(unverified, "founder-unverified"), Member(bot, "founder-bot"), Member(conflicted, "founder-conflict"));
        db.MemberProfiles.AddRange(Profile(member, true), Profile(unverified, false), Profile(conflicted, true));
        var botProfile = Profile(bot, true); botProfile.Bot = true; db.MemberProfiles.Add(botProfile);
        db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = admin, SubjectAccountId = conflicted, Reason = "Fictional declared conflict", CreatedBy = staffOnly, CreatedAt = now });
        await db.SaveChangesAsync();
        const string reason = "  Fictional: confirmed founding sign-up from the launch list.  ";
        Task<FoundingChange> Change(Guid id, bool grant, string? why = reason, AccountRole role = AccountRole.Admin, Guid? actor = null) =>
            founders.ChangeByStaffAsync(id, grant, why, actor ?? admin, role, now, CancellationToken.None);
        async Task<MemberProfile> Read(Guid id) { var p = await db.MemberProfiles.SingleAsync(x => x.AccountId == id); await db.Entry(p).ReloadAsync(); return p; }

        check("founding reason limits match the contract (#665)", FoundingReason.Min == FoundingMemberRequest.ReasonMin && FoundingReason.Max == FoundingMemberRequest.ReasonMax);
        check("founding reason is trimmed and bounded", FoundingReason.Normalise("  " + new string('a', 10) + "  ") == new string('a', 10)
            && FoundingReason.Normalise(new string('a', 9)) is null && FoundingReason.Normalise(new string('a', 501)) is null && FoundingReason.Normalise("   ") is null && FoundingReason.Normalise(null) is null);
        check("Support can't grant founding membership", (await Change(member, true, role: AccountRole.Support)).Outcome == FoundingChangeOutcome.Forbidden);
        check("Trust & Safety can't grant founding membership", (await Change(member, true, role: AccountRole.TrustSafety)).Outcome == FoundingChangeOutcome.Forbidden);
        check("a missing reason is refused", (await Change(member, true, null)).Outcome == FoundingChangeOutcome.InvalidReason);
        check("a too-short reason is refused", (await Change(member, true, " too short ")).Outcome == FoundingChangeOutcome.InvalidReason);
        check("a too-long reason is refused", (await Change(member, true, new string('x', 501))).Outcome == FoundingChangeOutcome.InvalidReason);
        check("an Admin can't grant their own account", (await Change(member, true, actor: member)).Outcome == FoundingChangeOutcome.Conflict);
        check("a conflict of interest refuses the grant", (await Change(conflicted, true)).Outcome == FoundingChangeOutcome.Conflict);
        check("a staff-only account can't be a founding member", (await Change(staffOnly, true)).Outcome == FoundingChangeOutcome.NotMember);
        check("an official bot can't be a founding member", (await Change(bot, true)).Outcome == FoundingChangeOutcome.Bot && !(await Read(bot)).FoundingMember);
        check("D130: a grant still needs ID or Photo verified", (await Change(unverified, true)).Outcome == FoundingChangeOutcome.NotEligible && (await Read(unverified)).FounderPlace is null);
        // D469 (#656): a Photo Verified past its end no longer counts, before the retention run records it.
        var lapsed = await Read(unverified);
        (lapsed.PhotoStatus, lapsed.PhotoVerifiedUntil) = (VerificationStatus.Verified, now.AddMinutes(-1));
        await db.SaveChangesAsync();
        check("D469: an ended Photo Verified doesn't count for a staff grant", (await Change(unverified, true)).Outcome == FoundingChangeOutcome.NotEligible && (await Read(unverified)).FounderPlace is null);
        (lapsed.PhotoStatus, lapsed.PhotoVerifiedUntil) = (VerificationStatus.NotStarted, null);
        await db.SaveChangesAsync();
        check("refusals change nothing", !(await Read(member)).FoundingMember && !await db.VerificationOverrides.AnyAsync(o => o.Badge == VerificationBadge.Founding));

        var before = await db.FounderPlaces.MaxAsync(p => (int?)p.Place) ?? 0;
        var granted = await Change(member, true);
        var profile = await Read(member);
        check("an Admin grant takes the next founding place", granted.Outcome == FoundingChangeOutcome.Granted && granted.Place == before + 1 && profile.FoundingMember && profile.FounderPlace == before + 1);
        check("the grant issues one valid founder token and emails it", await db.FounderTokens.CountAsync(t => t.Place == granted.Place && t.Status == FounderTokenStatus.Valid) == 1
            && granted.EmailSent && sink.Sent.Count(m => m.To == "fictional.founder-grant@example.test") == 1);
        var grantRow = await db.VerificationOverrides.SingleAsync(o => o.AccountId == member && o.Badge == VerificationBadge.Founding);
        check("the written reason is stored trimmed on the staff override row", grantRow.Applied && grantRow.Note == reason.Trim() && grantRow.ReasonCode == FoundingReason.Code
            && grantRow.By == admin && grantRow.ByRole == AccountRole.Admin);
        var audit = await db.AuditEntries.Where(a => a.TargetId == member.ToString() && a.Action.StartsWith("founder.")).ToListAsync();
        check("the grant is audited with who and whom, never the reason", audit.Any(a => a.Action == "founder.granted" && a.ActorAccountId == admin && a.Detail == $"place:{granted.Place}")
            && audit.All(a => a.Detail is null || !a.Detail.Contains("Fictional", StringComparison.Ordinal)));
        check("the badge shows through BadgePolicy", BadgePolicy.For(profile, now).Any(b => b.Badge == Badge.Founder));
        var since = profile.FoundingSince;
        check("D562 a grant stores the end of free Plus, three calendar months on", profile.FoundingPlusEndsAt == profile.FounderEntitlementFrom!.Value.AddMonths(3));
        var plusEnds = profile.FoundingPlusEndsAt;
        check("D563 the place stores the same end", await db.FounderPlaces.Where(p => p.Place == granted.Place).Select(p => p.PlusEndsAt).SingleAsync() == plusEnds);

        var again = await Change(member, true);
        check("granting again is a no-op", again.Outcome == FoundingChangeOutcome.Unchanged && again.Place == granted.Place
            && await db.FounderPlaces.CountAsync(p => p.Place > before) == 1 && await db.VerificationOverrides.CountAsync(o => o.AccountId == member && o.Badge == VerificationBadge.Founding) == 1);

        check("Support can't remove founding membership", (await Change(member, false, role: AccountRole.Support)).Outcome == FoundingChangeOutcome.Forbidden && (await Read(member)).FoundingMember);
        var mails = sink.Sent.Count;
        var removed = await Change(member, false, "Fictional: granted to the wrong member in error.");
        profile = await Read(member);
        check("an Admin removal clears the flag and keeps the place on the account", removed.Outcome == FoundingChangeOutcome.Removed && !profile.FoundingMember && profile.FounderPlace == granted.Place
            && await db.FounderPlaces.AnyAsync(p => p.Place == granted.Place));
        check("a removal invalidates the founder code", !await db.FounderTokens.AnyAsync(t => t.Place == granted.Place && t.Status == FounderTokenStatus.Valid)
            && await db.FounderTokens.AnyAsync(t => t.Place == granted.Place && t.InvalidatedReason == "admin-removed"));
        check("a removal is audited and recorded with its reason, without an email", await db.AuditEntries.AnyAsync(a => a.Action == "founder.removed" && a.ActorAccountId == admin && a.TargetId == member.ToString())
            && await db.VerificationOverrides.AnyAsync(o => o.AccountId == member && o.Badge == VerificationBadge.Founding && !o.Applied && o.Note == "Fictional: granted to the wrong member in error.")
            && sink.Sent.Count == mails);
        check("the badge leaves through BadgePolicy", BadgePolicy.For(profile, now).All(b => b.Badge != Badge.Founder));
        check("removing again is a no-op", (await Change(member, false)).Outcome == FoundingChangeOutcome.Unchanged
            && await db.VerificationOverrides.CountAsync(o => o.AccountId == member && o.Badge == VerificationBadge.Founding) == 2);

        var reinstated = await Change(member, true, "Fictional: removal was a mistake, reinstating.");
        profile = await Read(member);
        check("a later grant reinstates the same place with its original dates", reinstated.Outcome == FoundingChangeOutcome.Reinstated && reinstated.Place == granted.Place
            && profile.FoundingMember && profile.FounderPlace == granted.Place && profile.FoundingSince == since && await db.FounderPlaces.CountAsync(p => p.Place > before) == 1);
        check("reinstating makes the code valid again (one valid token) and emails it", await db.FounderTokens.CountAsync(t => t.Place == granted.Place && t.Status == FounderTokenStatus.Valid) == 1
            && reinstated.EmailSent && sink.Sent.Count == mails + 1 && await db.AuditEntries.AnyAsync(a => a.Action == "founder.reinstated" && a.ActorAccountId == admin));
        check("D562 a reinstatement keeps the end of free Plus", profile.FoundingPlusEndsAt == plusEnds);
        // A founder restored before D562 has no recorded start: reinstating must not begin a new free period.
        await Change(member, false, "Fictional: removed again for the start check.");
        profile = await Read(member);
        (profile.FoundingSince, profile.FounderEntitlementFrom) = (now.AddMonths(-5), null);
        await db.SaveChangesAsync();
        await Change(member, true, "Fictional: reinstated again for the start check.");
        profile = await Read(member);
        check("D562 a reinstatement without a recorded start uses the allocation time", profile.FounderEntitlementFrom == profile.FoundingSince && profile.FoundingSince < now.AddMonths(-4));
        check("founding history keeps each change", await db.VerificationOverrides.CountAsync(o => o.AccountId == member && o.Badge == VerificationBadge.Founding) == 5);
    }

    private sealed class Sink : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public Task<bool> SendAsync(EmailMessage message, CancellationToken token) { Sent.Add(message); return Task.FromResult(true); }
    }
}
