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
/// D473 part 2 (#663 §2) on real PostgreSQL, the disclosure matrix: the intimate flag; their own consent, before the first
/// save; ID Verified to add (D480: an open review counts as not verified); saved sealed, unpublished and connections only;
/// Dating only. Then who sees what through the profile view's own path (IntimateDetailEndpoints.AudienceAsync, then
/// PublishedAsync): a Dating connection, a member not connected (connections-only ones hidden), a Friends-only view, a
/// viewer not ID Verified, under review, not opted in, blocked either way, restricted, the publisher restricted or no
/// longer ID Verified, and every other caller (no audience: nothing). Never in profile versions or the audit; the export,
/// staff opening, withdrawal (intimate only, identity details untouched), and the 24-month consent purge.
/// </summary>
static class IntimateDetailPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, as RestrictedDetailPersistenceChecks: the consent purge fails closed on unknown holds.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_intimate_" + Guid.NewGuid().ToString("N");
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
        await using var db = new SwoovrDbContext(options);
        var staff = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "intimate-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        Guid Member(string label, bool verified = true, bool show = true)
        {
            var id = Guid.NewGuid();
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "intimate-" + label + "-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional " + label, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1),
                IdStatus = verified ? VerificationStatus.Verified : VerificationStatus.NotStarted, ShowIntimateDetails = show });
            db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = "dating", Enabled = true, Visible = true, UpdatedAt = now });
            return id;
        }
        var owner = Member("publisher", show: false);
        var unverifiedOwner = Member("unverified publisher", verified: false);
        Guid connected = Member("connection"), stranger = Member("stranger"), unverified = Member("unverified viewer", verified: false), reviewed = Member("viewer under review"),
            notOptedIn = Member("viewer not opted in", show: false), blocked = Member("blocked viewer"), restrictedViewer = Member("restricted viewer");
        await db.SaveChangesAsync();
        await db.MemberProfiles.Where(p => p.AccountId == reviewed).ExecuteUpdateAsync(u => u.SetProperty(p => p.DobCheck, DobCheck.ManualReview));
        void Connect(Guid other, string mode)
        {
            var (low, high) = ConnectionRequest.Pair(owner, other);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = other, ToAccountId = owner, PairLow = low, PairHigh = high, ModeId = mode,
                Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now });
        }
        Connect(connected, "dating");
        Connect(stranger, "friends"); // connected, but not in Dating
        db.Blocks.Add(new Block { BlockerAccountId = owner, BlockedAccountId = blocked, CreatedAt = now });
        await db.SaveChangesAsync();

        var keys = new Dictionary<byte, byte[]> { [1] = RandomNumberGenerator.GetBytes(32) };
        var on = new RestrictedDetails(true, keys, intimateEnabled: true);
        var identityOnly = new RestrictedDetails(true, keys, intimateEnabled: false);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Evidence:Keys:1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }).Build();
        using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(config).AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new ChecksHost()).BuildServiceProvider();
        var founders = new Founders(services, config, new UnconfiguredEmailSender(), NullLogger<Founders>.Instance);
        var evidenceKeys = new EvidenceKeys(config, founders);
        TextHarmQueue Screening() => new(db, evidenceKeys, new TextHarmRules(Enabled: false));
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        async Task<(int Status, string? Code)> Save(RestrictedDetails restricted, string detail, string json, string[] modes, bool? connectionsOnly = null, Guid? who = null)
        {
            db.ChangeTracker.Clear();
            var result = await ProfileAttributeEndpoints.SaveAsync(db, restricted, Screening, who ?? owner, detail, new ProfileDetailUpdate(J(json), modes, connectionsOnly), now, default);
            return ((result as IStatusCodeHttpResult)?.StatusCode ?? 0, result is ProblemHttpResult problem ? problem.ProblemDetails.Extensions["code"] as string : null);
        }
        async Task<ProfileAttributeValue?> Row(string detail) { db.ChangeTracker.Clear(); return await db.ProfileAttributeValues.AsNoTracking().SingleOrDefaultAsync(v => v.AccountId == owner && v.AttributeId == detail); }
        async Task<MemberProfile> Profile(Guid id) { db.ChangeTracker.Clear(); return await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == id); }
        // What the profile view sends one viewer, by its own path: the audience decision, then the published details.
        async Task<List<string>> Seen(Guid viewer, string[]? shown = null, Enforcement? enforcement = null, RestrictedDetails? restricted = null)
        {
            restricted ??= on;
            var modes = shown ?? ["dating"];
            var audience = await IntimateDetailEndpoints.AudienceAsync(db, restricted, await Profile(viewer), enforcement ?? Enforcement.None, await Profile(owner), modes, now, default);
            var details = await ProfileAttributeEndpoints.PublishedAsync(db, owner, modes, default, MeasurementUnits.Metric, restricted, audience);
            return details.Values.SelectMany(v => v).Where(d => ProfileAttributes.Find(d.Id)?.Intimate == true).Select(d => d.Id + "=" + string.Join(",", d.Values)).Order().ToList();
        }

        // The flag and the consent, before anything is saved.
        check("D473.2 flag off: an intimate detail can't be saved (the identity flag doesn't open it)", await Save(identityOnly, "cup-size", "\"c\"", []) == (404, ProblemCodes.UnknownProfileDetail));
        check("D473.2 consent required before the first intimate save", await Save(on, "cup-size", "\"c\"", ["dating"]) == (409, ProblemCodes.ConsentRequired) && await Row("cup-size") is null);
        await RestrictedDetailEndpoints.GrantAsync(db, owner, now, default);
        check("D473.2 the identity consent is not intimate consent", await Save(on, "cup-size", "\"c\"", []) == (409, ProblemCodes.ConsentRequired));
        await RestrictedDetailEndpoints.GrantAsync(db, owner, now, default, RestrictedDetailConsents.Intimate);
        await RestrictedDetailEndpoints.GrantAsync(db, unverifiedOwner, now, default, RestrictedDetailConsents.Intimate);
        check("D473.2 intimate consent is recorded once, in its own scope, with the notice version",
            await db.RestrictedDetailConsents.CountAsync(c => c.AccountId == owner && c.WithdrawnAt == null) == 2
            && (await RestrictedDetailEndpoints.ActiveAsync(db, owner, default, RestrictedDetailConsents.Intimate))!.NoticeVersion == PrivacyNoticeVersion.Current);
        check("D473.2 not ID Verified: can't add one", await Save(on, "cup-size", "\"c\"", [], who: unverifiedOwner) == (403, ProblemCodes.IdVerificationRequired)
            && !await db.ProfileAttributeValues.AnyAsync(v => v.AccountId == unverifiedOwner));
        check("D473.2 not ID Verified: can't turn on Show me intimate details", await IntimateDetailEndpoints.SetViewingAsync(db, on, await db.MemberProfiles.SingleAsync(p => p.AccountId == unverifiedOwner), true, now, default) is not null);
        check("D473.2 flag off: Show me intimate details can't be turned on", await IntimateDetailEndpoints.SetViewingAsync(db, identityOnly, await db.MemberProfiles.SingleAsync(p => p.AccountId == notOptedIn), true, now, default) is not null);
        // PR 708 review: a saved "Show me intimate details" that doesn't count during an ID review is still reported as saved, and
        // the member can turn it off then.
        {
            var paused = await IntimateDetailEndpoints.StateAsync(db, on, await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == reviewed), default);
            check("D473.2 under review: the saved preference shows as saved but doesn't count", paused is { ShowToMe: false, ShowSaved: true });
            check("D473.2 under review: the member can still turn it off", await IntimateDetailEndpoints.SetViewingAsync(db, on, await db.MemberProfiles.SingleAsync(p => p.AccountId == reviewed), false, now, default) is null
                && (await IntimateDetailEndpoints.StateAsync(db, on, await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == reviewed), default)).ShowSaved == false);
            (await db.MemberProfiles.SingleAsync(p => p.AccountId == reviewed)).ShowIntimateDetails = true; await db.SaveChangesAsync();
        }

        // Saving: sealed, unpublished and connections only the first time, whatever was asked; every member gets every field.
        check("D473.2 saved", (await Save(on, "penis-length", "15", ["dating"], connectionsOnly: false)).Status == 200 && (await Save(on, "cup-size", "\"c\"", ["dating"])).Status == 200
            && (await Save(on, "band-size", "80", [])).Status == 200 && (await Save(on, "buttocks", "\"rounded\"", [])).Status == 200);
        check("D473.2 no inference: one member can answer penis and breast details alike", await Row("penis-length") is not null && await Row("cup-size") is not null);
        var length = await Row("penis-length");
        check("D473.2 sealed at rest, unpublished and connections only the first time", length is { Value: "null", SealedValue: not null, ConnectionsOnly: true } && length.Modes.Count == 0
            && (await Row("cup-size")) is { ConnectionsOnly: true, Modes.Count: 0 });
        check("D473.2 Dating only", await Save(on, "penis-length", "15", ["friends"]) == (400, ProblemCodes.InvalidProfileDetail));
        check("D473.2 the database refuses connections only on a plain value", await Throws(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO profile_attribute_values (account_id, attribute_id, value, modes, catalogue_version, updated_at, connections_only) VALUES ({owner}, 'height', '180'::jsonb, ARRAY['dating'], 3, now(), true)")));
        check("D473.2 private by default: nobody sees an unpublished one", (await Seen(connected)).Count == 0);
        // Publish: penis length stays connections only; cup size is shown to every eligible Dating viewer.
        await Save(on, "penis-length", "15", ["dating"]); await Save(on, "cup-size", "\"c\"", ["dating"], connectionsOnly: false);
        check("D473.2 connections only kept unless changed", (await Row("penis-length"))!.ConnectionsOnly && !(await Row("cup-size"))!.ConnectionsOnly);
        check("D473.2 the owner reads them back with Connections only; not with the flag off",
            (await ProfileAttributeEndpoints.MineAsync(db, owner, default, on)).Single(v => v.Id == "penis-length") is { ConnectionsOnly: true } mine && mine.Value.GetRawText() == "15"
            && !(await ProfileAttributeEndpoints.MineAsync(db, owner, default, identityOnly)).Any(v => ProfileAttributes.Find(v.Id)?.Intimate == true));

        // The matrix.
        check("D473.2 a Dating connection sees both, labels only", (await Seen(connected)).SequenceEqual(["cup-size=C", "penis-length=15 cm"]));
        check("D473.2 not connected in Dating: connections-only details hidden", (await Seen(stranger)).SequenceEqual(["cup-size=C"]));
        check("D473.2 cross-mode: a Friends or Business view gets nothing", (await Seen(connected, ["friends"])).Count == 0 && (await Seen(stranger, ["friends", "business"])).Count == 0);
        check("D473.2 viewer not ID Verified: nothing", (await Seen(unverified)).Count == 0);
        check("D473.2 viewer's ID under review (D480): nothing", (await Seen(reviewed)).Count == 0);
        check("D473.2 viewer not opted in: nothing", (await Seen(notOptedIn)).Count == 0);
        check("D473.2 blocked: nothing", (await Seen(blocked)).Count == 0);
        check("D473.2 viewer restricted: nothing", (await Seen(restrictedViewer, enforcement: new Enforcement(false, false, false, false, true, Restricted: true))).Count == 0);
        check("D473.2 flag off: nothing, even for a connection (kept, hidden)", (await Seen(connected, restricted: identityOnly)).Count == 0 && await Row("penis-length") is not null);
        check("D473.2 direct requests: any other caller (no audience) gets nothing",
            !(await ProfileAttributeEndpoints.PublishedAsync(db, owner, ["dating"], default, null, on)).Values.SelectMany(v => v).Any(d => ProfileAttributes.Find(d.Id)?.Intimate == true));
        var sanction = new Sanction { Id = Guid.NewGuid(), AccountId = owner, Kind = SanctionKind.Restriction, NoMessages = true, Reason = "Fictional intimate-details restriction", StartsAt = now.AddMinutes(-1),
            CreatedBy = staff, CreatedByRole = AccountRole.Admin };
        db.Sanctions.Add(sanction); await db.SaveChangesAsync();
        check("D473.2 publisher restricted: nothing", (await Seen(connected)).Count == 0);
        sanction.LiftedAt = now; sanction.LiftedBy = staff; db.Sanctions.Update(sanction); await db.SaveChangesAsync();
        check("D473.2 restriction lifted: shown again", (await Seen(connected)).Count == 2);
        await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.NameCheck, NameCheck.ManualReview));
        check("D473.2 publisher's ID under review (D480): nothing", (await Seen(connected)).Count == 0);
        await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.NameCheck, NameCheck.None).SetProperty(p => p.IdStatus, VerificationStatus.Expired));
        check("D473.2 publisher no longer ID Verified: nothing, and can't change them", (await Seen(connected)).Count == 0
            && await Save(on, "cup-size", "\"d\"", ["dating"]) == (403, ProblemCodes.IdVerificationRequired));
        await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Verified));
        var viewer = await db.MemberProfiles.SingleAsync(p => p.AccountId == connected);
        check("D473.2 the viewer turns it off: nothing", await IntimateDetailEndpoints.SetViewingAsync(db, on, viewer, false, now, default) is null && (await Seen(connected)).Count == 0);
        viewer = await db.MemberProfiles.SingleAsync(p => p.AccountId == connected);
        check("D473.2 and back on", await IntimateDetailEndpoints.SetViewingAsync(db, on, viewer, true, now, default) is null && (await Seen(connected)).Count == 2);

        // Never in profile versions or the audit.
        check("D473.2 a piercing description is screened and sealed", (await Save(on, "intimate-piercing-details", "\"Fictional silver ring\"", [])).Status == 200
            && await Row("intimate-piercing-details") is { TextRevision: not null, Value: "null", SealedValue: not null });
        db.ChangeTracker.Clear();
        var versions = string.Join(" ", await db.ProfileVersions.Where(v => v.AccountId == owner).Select(v => v.ContentJson).ToListAsync());
        check("D473.2 routine profile versions never hold an intimate detail", ProfileAttributes.All.Where(a => a.Intimate).All(a => !versions.Contains("\"" + a.Id + "\"")) && !versions.Contains("15 cm")
            && !versions.Contains("rounded", StringComparison.OrdinalIgnoreCase));
        var audit = string.Join(" ", await db.AuditEntries.Where(a => a.ActorAccountId == owner || a.ActorAccountId == connected).Select(a => a.Action + ":" + a.Detail).ToListAsync());
        check("D473.2 the audit holds ids only, never a value", audit.Contains("profile.intimate-consent.granted") && audit.Contains("profile.intimate-viewing.changed")
            && !audit.Contains("rounded", StringComparison.OrdinalIgnoreCase) && !audit.Contains("silver", StringComparison.OrdinalIgnoreCase) && !audit.Contains(":15") && !audit.Contains(":80"));

        // The member's own export, and staff opening with a reason.
        var exported = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), now, default, restricted: identityOnly));
        check("D473.2 the export holds the member's own intimate values, Connections only, the consent and the switch, even with the flag off",
            exported.Contains("\"penis-length\"") && exported.Contains("rounded") && exported.Contains("connectionsOnly") && exported.Contains("\"" + RestrictedDetailConsents.Intimate + "\"")
            && exported.Contains("showIntimateDetails"));
        db.AccessGrants.Add(StaffAccessPolicy.Grant(staff, StaffAccessPolicy.RestrictedDetailsOpen, "Fictional privacy request", now)); await db.SaveChangesAsync();
        var opened = await RestrictedDetailEndpoints.StaffViewAsync(db, identityOnly, owner, default);
        check("D473.2 staff with a grant read them, with Connections only and the intimate consent", opened.IntimateConsent && opened.Details.Single(d => d.Id == "penis-length") is { ConnectionsOnly: true } staffLength
            && staffLength.Values.Single() == "15 cm (5.9 in)" && opened.Details.Single(d => d.Id == "intimate-piercing-details").Sha256 == ContentRemovalPolicy.Hash("Fictional silver ring"));

        // Withdrawal: every intimate detail at once; identity details and the identity consent untouched.
        check("D473.2 an identity detail saved beside them", (await Save(on, "religion", "\"buddhist\"", [])).Status == 200);
        await RestrictedDetailEndpoints.WithdrawAsync(db, owner, now, default, RestrictedDetailConsents.Intimate);
        db.ChangeTracker.Clear();
        var intimateIds = RestrictedDetailConsents.Covered(RestrictedDetailConsents.Intimate);
        check("D473.2 withdrawal deletes every intimate detail and nothing else", !await db.ProfileAttributeValues.AnyAsync(v => v.AccountId == owner && intimateIds.Contains(v.AttributeId))
            && await Row("religion") is not null && await RestrictedDetailEndpoints.ActiveAsync(db, owner, default) is not null);
        check("D473.2 withdrawal keeps only the minimal intimate consent row", await db.RestrictedDetailConsents.SingleAsync(c => c.AccountId == owner && c.Category == RestrictedDetailConsents.Intimate)
            is { WithdrawnReason: RestrictedDetailConsents.Withdrawn, WithdrawnAt: not null });
        check("D473.2 consent again before saving again", await Save(on, "cup-size", "\"c\"", []) == (409, ProblemCodes.ConsentRequired));
        check("D473.2 withdrawn: gone from what others see", (await Seen(connected)).Count == 0);

        // Retention: the intimate consent row goes 24 months after withdrawal, like the identity one.
        var evidence = new EvidencePreservation(services, evidenceKeys, new ContactHistoryKeys(config, founders));
        check("D473.2 kept within 24 months", await new RestrictedDetailRetention(db, evidence, new FixedClock(now.AddDays(729))).PurgeAsync(default) == 0);
        check("D473.2 purged 24 months after withdrawal", await new RestrictedDetailRetention(db, evidence, new FixedClock(now.AddDays(731))).PurgeAsync(default) >= 1
            && !await db.RestrictedDetailConsents.AnyAsync(c => c.AccountId == owner && c.Category == RestrictedDetailConsents.Intimate));
    }

    private static async Task<bool> Throws(Func<Task> action)
    {
        try { await action(); return false; }
        catch (Exception error) when (error is PostgresException or DbUpdateException or InvalidOperationException) { return true; }
    }

    private sealed class FixedClock(DateTimeOffset at) : TimeProvider { public override DateTimeOffset GetUtcNow() => at; }
    private sealed class ChecksHost : Microsoft.Extensions.Hosting.IHostEnvironment { public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Swoovr.Checks"; public string ContentRootPath { get; set; } = "."; public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider(); }
}
