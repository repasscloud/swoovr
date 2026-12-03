using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Moderation;
using Swoovr.Api.Retention;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 840 (D537) on real PostgreSQL: the dedicated impersonation reasons are seeded as data with stable ids (the older
/// "fake" keeps its id); a report may point only to photos shown on the reported member's own profile (passed, placed, not
/// removed, not album-only: never another member's, a pending one or an unplaced one); the photos it names are sealed as a
/// claimed-photos snapshot with their media ids, so nothing readable sits in the database and retention keeps the photos
/// exactly as long as the case content; repeat reports about one member still join its one open case; no report adds a
/// sanction, a notice or a notification for the reported member; and retention disposes the claimed photos' evidence with
/// the case content.
/// </summary>
static class ImpersonationReportPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_impersonation_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            await using (var migrate = new SwoovrDbContext(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options)) await migrate.Database.MigrateAsync();
            await RunAsync(connection, check);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task RunAsync(string connection, Action<string, bool> check)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Swoovr"] = connection,
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)31, 32).ToArray()),
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton<IConfiguration>(config); services.AddSingleton<IHostEnvironment>(new DevelopmentEnvironment());
        services.AddSingleton(TimeProvider.System); services.AddScoped<Founders>(); services.AddSwoovrProviders(config);
        services.AddSwoovrPersistence(config.GetConnectionString("Swoovr")); services.AddSwoovrEmail(null, 0, "fictional@example.test");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var keys = scope.ServiceProvider.GetRequiredService<EvidenceKeys>();
        var retention = scope.ServiceProvider.GetRequiredService<SafetyRetention>();
        var now = DateTimeOffset.UtcNow;
        var token = CancellationToken.None;

        // The reasons, as data.
        var reasons = await db.ReportCategories.AsNoTracking().Where(c => !c.Serious && c.Available).OrderBy(c => c.SortOrder).ToListAsync();
        var ids = reasons.Select(c => c.Id).ToList();
        check("D537 the three impersonation reasons are seeded, after scam and before fake",
            ids.IndexOf("scam") + 1 == ids.IndexOf("impersonating-me") && ids.IndexOf("my-photos") == ids.IndexOf("impersonating-me") + 1
            && ids.IndexOf("impersonating-other") == ids.IndexOf("my-photos") + 1 && ids.IndexOf("fake") == ids.IndexOf("impersonating-other") + 1);
        check("D537 their labels and priorities", reasons.Single(c => c.Id == "impersonating-me") is { Label: "Pretending to be me", Priority: ReportPriority.High }
            && reasons.Single(c => c.Id == "my-photos") is { Label: "Using my photos", Priority: ReportPriority.High }
            && reasons.Single(c => c.Id == "impersonating-other") is { Label: "Pretending to be someone else or a public figure", Priority: ReportPriority.Normal });
        check("D537 the older reason keeps its id (existing reports stay valid) and reads Fake profile", reasons.Single(c => c.Id == "fake") is { Label: "Fake profile", Priority: ReportPriority.Normal });
        check("D537 every routine reason has its own sort order, apart from the serious ones",
            (await db.ReportCategories.Select(c => c.SortOrder).ToListAsync()) is var orders && orders.Distinct().Count() == orders.Count);
        check("D537 the domain's impersonation ids are all seeded", ReportPolicy.PhotoClaimCategories.All(ids.Contains) && ReportPolicy.ImpersonationCategories.All(ids.Contains));

        // Members and photos (fictional adults, fictional bytes).
        Guid reporter = Guid.NewGuid(), subject = Guid.NewGuid(), other = Guid.NewGuid(), second = Guid.NewGuid();
        foreach (var id in new[] { reporter, subject, other, second })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "impersonation-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional impersonation person", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        }
        await db.SaveChangesAsync();
        var position = 0;
        MediaItem Photo(Guid owner, MediaStatus status = MediaStatus.Passed, bool placed = true, bool albumOnly = false, bool removed = false)
        {
            var item = new MediaItem { Id = Guid.NewGuid(), AccountId = owner, Status = status, CreatedAt = now, Sha256 = System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray()),
                UploadSha256 = new byte[32], AlbumOnly = albumOnly, RemovedAt = removed ? now : null };
            db.MediaItems.Add(item);
            if (placed) db.MediaPlacements.Add(new MediaPlacement { AccountId = owner, Scope = "main", Position = position++, MediaId = item.Id });
            return item;
        }
        var shown = Photo(subject); var shownToo = Photo(subject);
        var someoneElses = Photo(other); var pending = Photo(subject, MediaStatus.Pending); var unplaced = Photo(subject, placed: false);
        var albumOnly = Photo(subject, placed: false, albumOnly: true); var removedPhoto = Photo(subject, removed: true);
        await db.SaveChangesAsync();

        // Which photos a report may name.
        var named = await ImpersonationReports.ClaimedPhotosAsync(db, subject, [shownToo.Id, shown.Id], token);
        check("D537 photos shown on the reported member's profile are accepted, in the reporter's order", named is { Count: 2 } && named[0].Id == shownToo.Id && named[1].Id == shown.Id);
        check("D537 none named is fine (the photos are optional)", (await ImpersonationReports.ClaimedPhotosAsync(db, subject, null, token)) is { Count: 0 }
            && (await ImpersonationReports.ClaimedPhotosAsync(db, subject, [], token)) is { Count: 0 });
        foreach (var (label, photo) in new[] { ("another member's photo", someoneElses), ("a photo still being checked", pending), ("a photo not on the profile", unplaced),
                     ("an album-only photo", albumOnly), ("a removed photo", removedPhoto) })
            check($"D537 {label} is refused, with the whole list", await ImpersonationReports.ClaimedPhotosAsync(db, subject, [shown.Id, photo.Id], token) is null);
        check("D537 an unknown id is refused", await ImpersonationReports.ClaimedPhotosAsync(db, subject, [Guid.NewGuid()], token) is null);
        check("D537 a photo is checked against the reported member, not whoever owns it", await ImpersonationReports.ClaimedPhotosAsync(db, other, [shown.Id], token) is null);

        // Reporting: the case, its reports and the sealed claimed-photos snapshot.
        var item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.High, CreatedAt = now, UpdatedAt = now };
        var report = new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = subject, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
            CategoryId = "impersonating-me", Priority = ReportPriority.High, CaseId = item.Id, CreatedAt = now, SupportReference = SupportReference.New() };
        db.ModerationCases.Add(item); db.Reports.Add(report);
        var json = JsonSerializer.Serialize(ImpersonationReports.Snapshot(report.CategoryId, named!), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var row = ReportEvidence.SealReport(db, keys, item.Id, report.Id, ImpersonationReports.EvidenceKind, json, [.. named!.Select(p => p.Id)], now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var stored = await db.CaseEvidence.AsNoTracking().SingleAsync(e => e.Id == row.Id);
        check("D537 the claimed photos are a sealed reference: no plain snapshot, their media ids on the case",
            stored is { Snapshot: null, Kind: ImpersonationReports.EvidenceKind } && stored.EvidenceItemId is not null && stored.MediaIds!.Order().SequenceEqual(new[] { shown.Id, shownToo.Id }.Order()));
        var sealedItem = await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == stored.EvidenceItemId);
        check("D537 the sealed item belongs to the case and report, with no account and no hold", sealedItem is { HoldId: null, AccountId: null } && sealedItem.CaseId == item.Id && sealedItem.ReportId == report.Id);
        var opened = (await ReportEvidence.OpenAsync(db, keys, db.CaseEvidence.Where(e => e.Id == row.Id), token)).Single().Snapshot!;
        check("D537 staff read the photos by id and SHA-256, in the form the case page lists for opening", opened.Contains($"\"photo\":\"{shown.Id}\"") && opened.Contains($"\"photo\":\"{shownToo.Id}\"")
            && opened.Contains(Convert.ToHexStringLower(shown.Sha256)) && opened.Contains("\"category\":\"impersonating-me\""));
        check("D537 the snapshot carries no reporter or reported-member identifier", !opened.Contains(reporter.ToString()) && !opened.Contains(subject.ToString()));
        check("D537 a claimed photo is kept while the case content is (retention sees the reference)", await retention.MediaRequiredAsync(await db.MediaItems.SingleAsync(i => i.Id == shown.Id), token));
        check("D537 a photo nobody named isn't held by it", !await db.CaseEvidence.AnyAsync(e => e.MediaIds != null && e.MediaIds.Contains(unplaced.Id)));

        // Repeat reports about the same member join the one open case (D131), whoever reports and whichever reason.
        var duplicate = false;
        db.ModerationCases.Add(new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now });
        try { await db.SaveChangesAsync(); } catch (DbUpdateException) { duplicate = true; db.ChangeTracker.Clear(); }
        check("D537 a second open case about the same member is refused, so repeat reports join the first", duplicate);
        db.Reports.Add(new Report { Id = Guid.NewGuid(), ReporterAccountId = second, SubjectAccountId = subject, SubjectType = ReportSubject.Photo, SubjectRef = shown.Id.ToString(),
            CategoryId = "my-photos", Priority = ReportPriority.High, CaseId = item.Id, CreatedAt = now.AddMinutes(1) });
        await db.SaveChangesAsync();
        check("D537 the repeat report sits on the same case", await db.Reports.CountAsync(r => r.CaseId == item.Id) == 2 && await db.ModerationCases.CountAsync(c => c.SubjectAccountId == subject) == 1);

        // No automatic consequences: reports alone add no sanction, notice or notification for the reported member.
        check("D537 no sanction from reports alone", !await db.Sanctions.AnyAsync(s => s.AccountId == subject));
        check("D537 no notice and no notification for the reported member", !await db.MemberNotices.AnyAsync(n => n.AccountId == subject) && !await db.Notifications.AnyAsync(n => n.AccountId == subject));

        // Retention: once the case content's schedule ends, the claimed photos' evidence goes with it.
        var old = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = other, Status = CaseStatus.Closed, Queue = CaseQueue.Support, Priority = ReportPriority.High,
            CreatedAt = now.AddMonths(-18), UpdatedAt = now.AddMonths(-18), ClosedAt = now.AddMonths(-18) };
        var oldReport = new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = other, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
            CategoryId = "my-photos", Priority = ReportPriority.High, CaseId = old.Id, CreatedAt = now.AddMonths(-18) };
        db.ModerationCases.Add(old); db.Reports.Add(oldReport);
        await db.SaveChangesAsync();
        ReportEvidence.SealReport(db, keys, old.Id, oldReport.Id, ImpersonationReports.EvidenceKind,
            JsonSerializer.Serialize(ImpersonationReports.Snapshot("my-photos", [someoneElses]), new JsonSerializerOptions(JsonSerializerDefaults.Web)), [someoneElses.Id], now.AddMonths(-18));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        check("D537 before disposal the old case's claimed photo is kept", await retention.MediaRequiredAsync(await db.MediaItems.SingleAsync(i => i.Id == someoneElses.Id), token));
        await retention.PurgeAsync(now, token, onlyCase: old.Id);
        db.ChangeTracker.Clear();
        check("D537 retention disposes the claimed photos' evidence with the case content", await db.ModerationCases.AnyAsync(c => c.Id == old.Id && c.EvidencePurgedAt != null)
            && !await db.CaseEvidence.AnyAsync(e => e.CaseId == old.Id) && !await db.EvidenceItems.AnyAsync(i => i.CaseId == old.Id));
        check("D537 and no longer keeps that photo for the case", !await db.CaseEvidence.AnyAsync(e => e.MediaIds != null && e.MediaIds.Contains(someoneElses.Id)));
        check("D537 the live case keeps its claimed photos", await db.EvidenceItems.AnyAsync(i => i.CaseId == item.Id));
    }

    private sealed class DevelopmentEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Swoovr.Checks";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
