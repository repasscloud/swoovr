using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Moderation;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D473 (#663 part 1) on real PostgreSQL: consent before a sensitive identity detail; values sealed, saved unpublished,
/// shown only where published and only with the flag on (off keeps them, hidden); never in routine profile versions or the
/// audit; the member's own export carries them and the consent record; withdrawal deletes them all and keeps only the
/// consent row; that row is purged 24 months later unless a legal hold covers the member; staff opening needs a grant;
/// the database refuses a sealed value beside a plain one.
/// </summary>
static class RestrictedDetailPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database: the consent purge fails closed on any hold with unknown accounts, so other checks'
        // fixtures must not leak in.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_restricted_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid owner = Guid.NewGuid(), staff = Guid.NewGuid();
        await using var db = new SwoovrDbContext(options);
        db.Accounts.Add(new Account { Id = owner, Issuer = "https://issuer.example.test/realms/members", Subject = "restricted-" + owner, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "restricted-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.MemberProfiles.Add(new MemberProfile { AccountId = owner, PublicId = Guid.NewGuid(), DisplayName = "Fictional restricted owner", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = "dating", Enabled = true, Visible = true, UpdatedAt = now });
        await db.SaveChangesAsync();
        var key = RandomNumberGenerator.GetBytes(32);
        var keys = new Dictionary<byte, byte[]> { [1] = key };
        var on = new RestrictedDetails(true, keys);
        var off = new RestrictedDetails(false, keys);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Evidence:Keys:1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }).Build();
        using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(config).AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new ChecksHost()).BuildServiceProvider();
        var founders = new Founders(services, config, new UnconfiguredEmailSender(), NullLogger<Founders>.Instance);
        var evidenceKeys = new EvidenceKeys(config, founders);
        TextHarmQueue Screening() => new(db, evidenceKeys, new TextHarmRules(Enabled: false));
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        async Task<(int Status, string? Code)> Save(RestrictedDetails restricted, string detail, string json, params string[] modes)
        {
            db.ChangeTracker.Clear();
            var result = await ProfileAttributeEndpoints.SaveAsync(db, restricted, Screening, owner, detail, new ProfileDetailUpdate(J(json), modes), now, default);
            var status = (result as IStatusCodeHttpResult)?.StatusCode ?? 0;
            return (status, result is ProblemHttpResult problem ? problem.ProblemDetails.Extensions["code"] as string : null);
        }
        async Task<ProfileAttributeValue?> Row(string detail) { db.ChangeTracker.Clear(); return await db.ProfileAttributeValues.AsNoTracking().SingleOrDefaultAsync(v => v.AccountId == owner && v.AttributeId == detail); }
        async Task<IReadOnlyList<ProfileDetailView>> Shown(RestrictedDetails? restricted, string mode) =>
            (await ProfileAttributeEndpoints.PublishedAsync(db, owner, [mode], default, null, restricted))[mode];

        // The flag off: unavailable, like the D457 §5 gate.
        check("D473 flag off: a restricted detail can't be saved", await Save(off, "ethnicity", "[\"pacific\"]") == (404, ProblemCodes.UnknownProfileDetail));
        // Consent first, for sensitive identity only.
        check("D473 consent required before the first sensitive identity save", await Save(on, "ethnicity", "[\"pacific\"]", "dating") == (409, ProblemCodes.ConsentRequired)
            && await Row("ethnicity") is null);
        check("D473 income needs no special consent", (await Save(on, "income", "\"75k-99k\"", "dating")).Status == 200);
        await RestrictedDetailEndpoints.GrantAsync(db, owner, now, default);
        await RestrictedDetailEndpoints.GrantAsync(db, owner, now, default);
        check("D473 consent is recorded once, with the notice version", await db.RestrictedDetailConsents.CountAsync(c => c.AccountId == owner && c.WithdrawnAt == null) == 1
            && (await RestrictedDetailEndpoints.ActiveAsync(db, owner, default))!.NoticeVersion == PrivacyNoticeVersion.Current);
        check("D473 saved with consent", (await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating")).Status == 200);
        var ethnicity = await Row("ethnicity");
        check("D473 sealed at rest, the plain column null, unpublished the first time", ethnicity is { Value: "null", SealedValue: not null } && ethnicity.Modes.Count == 0
            && (await Row("income"))!.Modes.Count == 0);
        check("D473 the database refuses a sealed value beside a plain one", await Throws(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE profile_attribute_values SET value = '[\"pacific\"]'::jsonb WHERE account_id = {owner} AND attribute_id = 'ethnicity'")));
        check("D473 the owner reads it back; nobody does with the flag off", (await ProfileAttributeEndpoints.MineAsync(db, owner, default, on)).Single(v => v.Id == "ethnicity").Value.GetRawText() == "[\"pacific\",\"southern-european\"]"
            && !(await ProfileAttributeEndpoints.MineAsync(db, owner, default, off)).Any(v => v.Id is "ethnicity" or "income"));
        check("D473 private by default: not shown before it's published", !(await Shown(on, "dating")).Any(d => d.Id is "ethnicity" or "income"));
        await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating"); await Save(on, "income", "\"75k-99k\"", "dating");
        check("D473 published: shown in that mode, labels only", (await Shown(on, "dating")).Single(d => d.Id == "ethnicity").Values.SequenceEqual(["Pacific Islander", "Southern European"])
            && (await Shown(on, "dating")).Single(d => d.Id == "income").Values.Single() == "AUD 75,000–99,999");
        // PR 912 review (D542): a published restricted detail never enters profile versions, so its change stamps the member's
        // private freshness time directly; a save that changes nothing doesn't. Viewers' bands never reflect it.
        async Task<DateTimeOffset?> Fresh(DateTimeOffset? reset = null, bool set = false)
        {
            db.ChangeTracker.Clear();
            if (set) await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicContentUpdatedAt, reset));
            return await db.MemberProfiles.Where(p => p.AccountId == owner).Select(p => p.PublicContentUpdatedAt).SingleAsync();
        }
        await Fresh(null, set: true);
        await Save(on, "income", "\"75k-99k\"", "dating");
        check("D542 an unchanged restricted save stamps nothing", await Fresh() is null);
        await Save(on, "income", "\"75k-99k\"");
        check("D542 unpublishing a restricted detail from a visible mode stamps the member's update", await Fresh() == now);
        await Fresh(null, set: true);
        await Save(on, "income", "\"75k-99k\"", "dating");
        check("D542 publishing it again does too", await Fresh() == now);
        // PR 912 review round 3: only where it shows: Dating hidden, unpublishing from it is no update.
        await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == "dating").ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, false));
        await Fresh(null, set: true);
        await Save(on, "income", "\"75k-99k\"");
        check("D542 a restricted change in a hidden mode stamps nothing", await Fresh() is null);
        await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == "dating").ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, true));
        await Save(on, "income", "\"75k-99k\"", "dating");
        // PR 912 review round 5: a stamp only when what viewers see changes. With the value unchanged, adding or removing a
        // hidden mode is no update; adding or removing a visible one is.
        db.MemberModes.Add(new MemberMode { AccountId = owner, ModeId = "friends", Enabled = true, Visible = false, UpdatedAt = now });
        await db.SaveChangesAsync();
        await Fresh(null, set: true);
        await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating", "friends");
        check("D542 adding only a hidden mode to a published detail stamps nothing", await Fresh() is null && (await Row("ethnicity"))!.Modes.Contains("friends"));
        await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating");
        check("D542 removing only a hidden mode stamps nothing", await Fresh() is null);
        await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == "friends").ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, true));
        await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating", "friends");
        check("D542 adding a visible mode stamps", await Fresh() == now);
        await Fresh(null, set: true);
        await Save(on, "ethnicity", "[\"southern-european\",\"pacific\"]", "dating");
        check("D542 removing a visible mode stamps", await Fresh() == now);
        await db.MemberModes.Where(m => m.AccountId == owner && m.ModeId == "friends").ExecuteUpdateAsync(u => u.SetProperty(m => m.Visible, false));
        check("D473 never in another mode, without the sealer, or with the flag off (kept, hidden)", !(await Shown(on, "friends")).Any(d => d.Id == "ethnicity")
            && !(await Shown(null, "dating")).Any(d => d.Id is "ethnicity" or "income") && !(await Shown(off, "dating")).Any(d => d.Id is "ethnicity" or "income") && await Row("ethnicity") is not null);
        check("D473 unpublished restricted details stay hidden", (await Save(on, "religion", "\"buddhist\"")).Status == 200 && !(await Shown(on, "dating")).Any(d => d.Id == "religion"));
        check("D473 a self-description is screened and sealed", (await Save(on, "religion-own-words", "\"Fictional mindful practice\"")).Status == 200
            && await Row("religion-own-words") is { TextRevision: not null, Value: "null", SealedValue: not null });
        db.ChangeTracker.Clear();
        var versions = string.Join(" ", await db.ProfileVersions.Where(v => v.AccountId == owner).Select(v => v.ContentJson).ToListAsync());
        check("D473 routine profile versions never hold a restricted detail", !versions.Contains("ethnicity") && !versions.Contains("Pacific") && !versions.Contains("income") && !versions.Contains("AUD"));
        var audit = string.Join(" ", await db.AuditEntries.Where(a => a.ActorAccountId == owner).Select(a => a.Action + ":" + a.Detail).ToListAsync());
        check("D473 the audit holds ids only, never a value", audit.Contains("profile.restricted-consent.granted") && !audit.Contains("pacific", StringComparison.OrdinalIgnoreCase)
            && !audit.Contains("buddhist", StringComparison.OrdinalIgnoreCase) && !audit.Contains("75k") && !audit.Contains("mindful", StringComparison.OrdinalIgnoreCase));
        // The member's own export: values and consent.
        var account = await db.Accounts.SingleAsync(a => a.Id == owner);
        var exported = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, account, now, default, restricted: off));
        check("D473 the export holds the member's own restricted values and consent, even with the flag off", exported.Contains("southern-european") && exported.Contains("75k-99k")
            && exported.Contains("restrictedDetailConsents") && exported.Contains(PrivacyNoticeVersion.Current));
        // Staff: only with a live grant.
        check("D473 staff need a live restricted-details-open grant", await StaffAccessEndpoints.GrantAsync(db, staff, StaffAccessPolicy.RestrictedDetailsOpen, now, default) is null);
        db.AccessGrants.Add(StaffAccessPolicy.Grant(staff, StaffAccessPolicy.RestrictedDetailsOpen, "Fictional privacy request", now)); await db.SaveChangesAsync();
        var opened = await RestrictedDetailEndpoints.StaffViewAsync(db, on, owner, default);
        check("D473 staff read the values with a grant, and a self-description's source hash for removal", await StaffAccessEndpoints.GrantAsync(db, staff, StaffAccessPolicy.RestrictedDetailsOpen, now, default) is not null
            && opened.Details.Single(d => d.Id == "ethnicity").Values.SequenceEqual(["Pacific Islander", "Southern European"]) && opened.IdentityConsent
            && opened.Details.Single(d => d.Id == "religion-own-words").Sha256 == ContentRemovalPolicy.Hash("Fictional mindful practice"));
        // PR 706 review: flag off, staff see nothing either (the values stay stored for the member's export).
        var hidden = await RestrictedDetailEndpoints.StaffViewAsync(db, off, owner, default);
        check("D473 flag off: staff open no restricted details", hidden.Details.Count == 0
            && await db.ProfileAttributeValues.AnyAsync(v => v.AccountId == owner && v.AttributeId == "ethnicity"));
        // Withdrawal: every sensitive identity detail at once; income stays; only the consent row remains.
        await Fresh(null, set: true);
        await RestrictedDetailEndpoints.WithdrawAsync(db, owner, now, default, restricted: on);
        db.ChangeTracker.Clear();
        check("D542 withdrawing consent removes published details, which stamps the member's update", await Fresh() == now);
        var identityIds = RestrictedDetailConsents.Covered(RestrictedDetailConsents.SensitiveIdentity);
        check("D473 withdrawal deletes every identity and background detail", !await db.ProfileAttributeValues.AnyAsync(v => v.AccountId == owner && identityIds.Contains(v.AttributeId))
            && await Row("income") is not null);
        check("D473 withdrawal keeps only the minimal consent row", await db.RestrictedDetailConsents.SingleAsync(c => c.AccountId == owner) is { WithdrawnReason: RestrictedDetailConsents.Withdrawn, WithdrawnAt: not null });
        check("D473 consent again before saving again", await Save(on, "religion", "\"buddhist\"") == (409, ProblemCodes.ConsentRequired));
        check("D473 withdrawn: gone from what others see", !(await Shown(on, "dating")).Any(d => d.Id == "ethnicity"));
        // Retention: 24 months after withdrawal, unless a legal hold covers the member.
        var clock = new FixedClock(now.AddDays(729));
        var evidence = new EvidencePreservation(services, evidenceKeys, new ContactHistoryKeys(config, founders));
        check("D473 kept within 24 months", await new RestrictedDetailRetention(db, evidence, clock).PurgeAsync(default) == 0 && await db.RestrictedDetailConsents.AnyAsync(c => c.AccountId == owner));
        var hold = new LegalHold { Id = Guid.NewGuid(), Status = LegalHoldStatus.Active, Reason = "Fictional restricted-consent hold", PlacedBy = staff, PlacedByRole = AccountRole.Legal,
            PlacedAt = now, ReviewDue = now.AddDays(800), RelatedAccountIds = [owner], RetentionCaseIds = [] };
        db.LegalHolds.Add(hold); db.LegalHoldScopes.Add(new() { HoldId = hold.Id, Kind = HoldScopeKind.Account, TargetId = owner }); await db.SaveChangesAsync();
        clock = new FixedClock(now.AddDays(731));
        check("D473 a legal hold keeps the record past 24 months", await new RestrictedDetailRetention(db, evidence, clock).PurgeAsync(default) == 0 && await db.RestrictedDetailConsents.AnyAsync(c => c.AccountId == owner));
        await db.LegalHoldScopes.Where(s => s.HoldId == hold.Id).ExecuteDeleteAsync(); await db.LegalHolds.Where(h => h.Id == hold.Id).ExecuteDeleteAsync();
        check("D473 purged 24 months after withdrawal", await new RestrictedDetailRetention(db, evidence, clock).PurgeAsync(default) == 1 && !await db.RestrictedDetailConsents.AnyAsync(c => c.AccountId == owner));

    }

    private static async Task<bool> Throws(Func<Task> action)
    {
        try { await action(); return false; }
        catch (Exception error) when (error is PostgresException or DbUpdateException or InvalidOperationException) { return true; }
    }

    private sealed class FixedClock(DateTimeOffset at) : TimeProvider { public override DateTimeOffset GetUtcNow() => at; }
    private sealed class ChecksHost : Microsoft.Extensions.Hosting.IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Swoovr.Checks"; public string ContentRootPath { get; set; } = "."; public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider(); }
}
