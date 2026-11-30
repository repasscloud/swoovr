using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D500 (#573) on real PostgreSQL: a member's card order and header accent save and read back; a refused layout (unknown
/// or repeated key, unknown scheme) saves nothing; null resets both; the default order stores null; a stored order with a
/// retired key reads back without it and with every current card; the audit says only that the layout changed.
/// </summary>
static class ProfileLayoutPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var ana = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Add(new Account { Id = ana, Issuer = "https://issuer.example.test/realms/members", Subject = "layout-" + ana, Realm = AccountRealm.Members,
                Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = ana, DisplayName = "Fictional layout member", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
            await db.SaveChangesAsync();
        }
        async Task<string?> Save(ProfileLayoutUpdate update)
        {
            await using var db = new SwoovrDbContext(options);
            var profile = await db.MemberProfiles.SingleAsync(p => p.AccountId == ana);
            return await ProfileEndpoints.SaveLayoutAsync(db, profile, update, now, default);
        }
        async Task<MemberProfile> Read()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == ana);
        }
        async Task<int> Audits()
        {
            await using var db = new SwoovrDbContext(options);
            return await db.AuditEntries.CountAsync(a => a.ActorAccountId == ana && a.Action == "profile-layout.changed");
        }

        var fresh = await Read();
        check("D500 a new member has the default order and no accent", fresh.SectionOrder is null && fresh.ProfileAccent is null
            && ProfileEndpoints.Layout(fresh) == (null, null));
        check("D500 a layout saves", await Save(new(["modes", "prompts"], "eucalyptus")) is null);
        var saved = await Read();
        check("D500 the order is stored in full, missing cards appended", saved.SectionOrder is { } order && order.Take(2).SequenceEqual(["modes", "prompts"])
            && order.Count == ProfileLayout.Sections.Count && saved.ProfileAccent == "eucalyptus");
        check("D500 a viewer gets the full order and the accent", ProfileEndpoints.Layout(saved) is { Order: { } shown, Accent: "eucalyptus" } && shown.SequenceEqual(saved.SectionOrder!));
        check("D500 the audit records the change without the layout", await Audits() == 1);
        check("D500 an unknown key is refused", await Save(new(["video"], null)) is not null);
        check("D500 a repeated key is refused", await Save(new(["work", "work"], null)) is not null);
        check("D500 an unknown scheme is refused", await Save(new(null, "neon")) is not null && await Save(new(null, "#FF00FF")) is not null);
        var after = await Read();
        check("D500 a refused layout saves nothing", after.ProfileAccent == "eucalyptus" && after.SectionOrder!.SequenceEqual(saved.SectionOrder!) && await Audits() == 1);
        check("D500 the same layout again writes nothing", await Save(new(saved.SectionOrder, "eucalyptus")) is null && await Audits() == 1);
        check("D500 null resets the order and clears the accent", await Save(new(null, null)) is null && await Read() is { SectionOrder: null, ProfileAccent: null } && await Audits() == 2);
        check("D500 the default order stores null", await Save(new(ProfileLayout.Sections.ToList(), "pride")) is null && await Read() is { SectionOrder: null, ProfileAccent: "pride" });
        // A card retired later, and a scheme removed from themes.json later, never break or leak into the view.
        await using (var db = new SwoovrDbContext(options))
            await db.MemberProfiles.Where(p => p.AccountId == ana).ExecuteUpdateAsync(u => u
                .SetProperty(p => p.SectionOrder, new List<string> { "retired-card", "work" }).SetProperty(p => p.ProfileAccent, "retired-scheme"));
        var legacy = ProfileEndpoints.Layout(await Read());
        check("D500 a stored order with a retired key reads back without it, with every current card", legacy.Order is { } current && current[0] == "work"
            && !current.Contains("retired-card") && current.Count == ProfileLayout.Sections.Count && legacy.Accent is null);
    }
}
