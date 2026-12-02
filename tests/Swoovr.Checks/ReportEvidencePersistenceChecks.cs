using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Retention;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Q206 (D521, #742) on real PostgreSQL: a report's snapshots are sealed into evidence_items (no hold, case and report set,
/// no account) and the case keeps references only; staff opening checks integrity; the operator backfill seals legacy plain
/// rows (dry run, real run, rerun) and leaves content-removal markers and unreadable rows alone; a hold's capture carries the
/// opened content; retention disposes the sealed copies with the case content; other retention jobs ignore them.
/// </summary>
static class ReportEvidencePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_report_evidence_" + Guid.NewGuid().ToString("N");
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
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)29, 32).ToArray()),
        }).Build();
        var environment = new DevelopmentEnvironment();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton<IConfiguration>(config); services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton(TimeProvider.System); services.AddScoped<Founders>(); services.AddSwoovrProviders(config);
        services.AddSwoovrPersistence(config.GetConnectionString("Swoovr")); services.AddSwoovrEmail(null, 0, "fictional@example.test");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var keys = scope.ServiceProvider.GetRequiredService<EvidenceKeys>();
        var now = DateTimeOffset.UtcNow;
        var token = CancellationToken.None;
        const string secret = "Fictional reported message text Q206";

        Guid reporter = Guid.NewGuid(), subject = Guid.NewGuid(), staff = Guid.NewGuid(), former = Guid.NewGuid();
        foreach (var id in new[] { reporter, subject, former })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "report-evidence-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional evidence person", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        }
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "report-evidence-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        (ModerationCase Case, Report Report) NewReport(DateTimeOffset at, Guid? about = null)
        {
            var item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = about ?? subject, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = at, UpdatedAt = at };
            var report = new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = about ?? subject, SubjectType = ReportSubject.Message, SubjectRef = Guid.NewGuid().ToString(),
                CategoryId = "spam", Priority = ReportPriority.Normal, CaseId = item.Id, CreatedAt = at };
            db.ModerationCases.Add(item); db.Reports.Add(report);
            return (item, report);
        }
        await db.SaveChangesAsync();

        // Sealing on report.
        var (live, liveReport) = NewReport(now);
        var photo = Guid.NewGuid();
        var json = $"{{\"messages\":[{{\"id\":\"{Guid.NewGuid()}\",\"text\":\"{secret}\"}}]}}";
        var row = ReportEvidence.SealReport(db, keys, live.Id, liveReport.Id, "message", json, [photo], now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var stored = await db.CaseEvidence.AsNoTracking().SingleAsync(e => e.Id == row.Id);
        var sealedItem = await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == stored.EvidenceItemId);
        check("D521 the case keeps a reference only: no snapshot, the item id, its SHA-256 and the media it names",
            stored.Snapshot is null && stored.Sha256 is { Length: 32 } && stored.MediaIds!.SequenceEqual([photo]) && stored.CapturedAt == row.CapturedAt);
        check("D521 the sealed item has no hold and no account; it belongs to its case and report",
            sealedItem is { HoldId: null, AccountId: null, Source: ReportEvidence.Source } && sealedItem.CaseId == live.Id && sealedItem.ReportId == liveReport.Id && sealedItem.RecordId == row.Id.ToString());
        check("D521 no plain content anywhere in the database rows", !Encoding.UTF8.GetString(sealedItem.Sealed).Contains(secret)
            && !await db.CaseEvidence.AnyAsync(e => e.Snapshot != null && e.Snapshot.Contains(secret)));
        var opened = (await ReportEvidence.OpenAsync(db, keys, db.CaseEvidence.Where(e => e.CaseId == live.Id), token)).Single();
        check("D521 staff read the same content, opened", opened.Snapshot == json);
        check("D521 an opened copy is never tracked (never saved back as plain text)", db.ChangeTracker.Entries<CaseEvidence>().All(e => e.Entity.Id != opened.Id));
        await db.CaseEvidence.Where(e => e.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.Sha256, new byte[32]));
        var tampered = false;
        try { await ReportEvidence.OpenAsync(db, keys, db.CaseEvidence.Where(e => e.Id == row.Id), token); } catch (InvalidOperationException) { tampered = true; }
        check("D521 a reference whose hash doesn't match its sealed copy is refused", tampered);
        await db.CaseEvidence.Where(e => e.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.Sha256, sealedItem.Sha256));

        var constraint = false;
        try { await db.Database.ExecuteSqlRawAsync("INSERT INTO case_evidence (id, case_id, report_id, kind, captured_at) VALUES ({0}, {1}, {2}, 'message', now())", Guid.NewGuid(), live.Id, liveReport.Id); }
        catch (PostgresException) { constraint = true; }
        check("D521 the database refuses a row with neither a snapshot nor a sealed copy", constraint);
        constraint = false;
        try { await db.Database.ExecuteSqlRawAsync("INSERT INTO evidence_items (id, capture, kind, source, record_id, captured_at, sha256, sealed) VALUES ({0}, 0, 'x', 'x', 'x', now(), '\\x00', '\\x00')", Guid.NewGuid()); }
        catch (PostgresException) { constraint = true; }
        check("D521 the database refuses an evidence item with neither a hold nor a case and report", constraint);

        // Other retention jobs don't mistake report evidence for a hold's copy.
        check("D521 report evidence doesn't keep an account's records (no account on the item)", !await db.EvidenceItems.AnyAsync(e => e.AccountId == subject || e.AccountId == reporter));
        check("D521 report evidence doesn't defer beta enrolment expiry", !await db.EvidenceItems.AnyAsync(e => e.HoldId != null));

        // The operator backfill.
        var (legacyCase, legacyReport) = NewReport(now);
        (legacyCase.Status, legacyCase.ClosedAt) = (CaseStatus.Closed, now); // one open case per member
        await db.SaveChangesAsync();
        var legacyMedia = Guid.NewGuid();
        Guid withMedia = Guid.NewGuid(), knownLegacy = Guid.NewGuid(), unknownLegacy = Guid.NewGuid(), marker = Guid.NewGuid();
        db.CaseEvidence.AddRange(
            new CaseEvidence { Id = withMedia, CaseId = legacyCase.Id, ReportId = legacyReport.Id, Kind = "message", Snapshot = $"{{\"text\":\"{secret} legacy\"}}", MediaIds = [legacyMedia], CapturedAt = now.AddDays(-3) },
            new CaseEvidence { Id = knownLegacy, CaseId = legacyCase.Id, ReportId = legacyReport.Id, Kind = "meetup-plan", Snapshot = "{\"venue\":\"Fictional cafe\"}", MediaIds = null, CapturedAt = now.AddDays(-3) },
            new CaseEvidence { Id = unknownLegacy, CaseId = legacyCase.Id, ReportId = legacyReport.Id, Kind = "unknown-kind", Snapshot = "{\"anything\":true}", MediaIds = null, CapturedAt = now.AddDays(-3) },
            new CaseEvidence { Id = marker, CaseId = legacyCase.Id, ReportId = legacyReport.Id, Kind = "content-removal", Snapshot = "{\"removalId\":\"x\"}", MediaIds = [], CapturedAt = now.AddDays(-3) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var known = ReviewMediaReferences.Read("meetup-plan", "{\"venue\":\"Fictional cafe\"}").Known;
        var dry = await ReportEvidence.BackfillAsync(db, keys, now, true, token);
        check("D521 backfill dry run counts and changes nothing", dry is { DryRun: true } && dry.Sealed == (known ? 2 : 1) && dry.NeedsReview == (known ? 1 : 2)
            && await db.CaseEvidence.CountAsync(e => e.CaseId == legacyCase.Id && e.Snapshot != null) == 4 && !await db.EvidenceItems.AnyAsync(e => e.CaseId == legacyCase.Id));
        var real = await ReportEvidence.BackfillAsync(db, keys, now, false, token);
        db.ChangeTracker.Clear();
        var after = await db.CaseEvidence.AsNoTracking().Where(e => e.CaseId == legacyCase.Id).ToDictionaryAsync(e => e.Id);
        check("D521 backfill seals legacy rows in place, keeping their ids, times and media", real.Sealed == dry.Sealed && after[withMedia] is { Snapshot: null, EvidenceItemId: not null }
            && after[withMedia].MediaIds!.SequenceEqual([legacyMedia]) && after[withMedia].CapturedAt == now.AddDays(-3)
            && await db.EvidenceItems.AnyAsync(i => i.Id == after[withMedia].EvidenceItemId && i.RecordId == withMedia.ToString() && i.HoldId == null));
        check("D521 backfill leaves content-removal markers and unreadable rows plain", after[marker].Snapshot is not null && after[marker].EvidenceItemId is null
            && after[unknownLegacy].Snapshot is not null && after[unknownLegacy].EvidenceItemId is null);
        check("D521 backfilled content opens to the original", (await ReportEvidence.OpenAsync(db, keys, db.CaseEvidence.Where(e => e.Id == withMedia), token)).Single().Snapshot == $"{{\"text\":\"{secret} legacy\"}}");
        check("D521 backfill is audited with ids only", await db.AuditEntries.AnyAsync(a => a.Action == "evidence.reports-sealed" && a.TargetId == legacyCase.Id.ToString() && a.Detail == null));
        var again = await ReportEvidence.BackfillAsync(db, keys, now, false, token);
        check("D521 backfill is safe to run twice", again.Sealed == 0 && await db.EvidenceItems.CountAsync(i => i.CaseId == legacyCase.Id) == real.Sealed);

        // A hold's capture carries the opened content, so its copy stands on its own.
        var evidence = scope.ServiceProvider.GetRequiredService<EvidencePreservation>();
        var hold = await LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Legal, staff, "Fictional hold over a reported member", [subject], [], null, null, null, null, null, "staff", now, token);
        var copies = await db.EvidenceItems.AsNoTracking().Where(i => i.HoldId == hold.Id && i.Kind == "case-evidence" && i.RecordId == row.Id.ToString()).ToListAsync();
        check("D521 a hold captures the sealed reference with its content", copies.Count == 1 && evidence.Open(copies[0]).Contains(secret));
        using (var copy = System.Text.Json.JsonDocument.Parse(evidence.Open(copies[0])))
            check("D521 the hold's copy keeps caseId and reportId at the top level (its provenance resolves)",
                copy.RootElement.GetProperty("caseId").GetGuid() == live.Id && copy.RootElement.GetProperty("reportId").GetGuid() == liveReport.Id
                && copy.RootElement.GetProperty("snapshot").GetString() == json);
        check("D521 the hold's copies are its own; the report's sealed items stay without a hold", !await db.EvidenceItems.AnyAsync(i => i.HoldId == hold.Id && i.CaseId != null)
            && await db.EvidenceItems.AnyAsync(i => i.Id == sealedItem.Id && i.HoldId == null));
        await evidence.ReleaseAsync(hold, staff, "Fictional release", now, token);

        // Retention: the report's sealed copies go with the case content.
        // Another member, outside the hold above, so only the case schedule decides.
        var (old, oldReport) = NewReport(now.AddMonths(-18), former); // content kept 12 months after closing, the record 24
        old.Status = CaseStatus.Closed; old.ClosedAt = now.AddMonths(-18); old.UpdatedAt = now.AddMonths(-18);
        await db.SaveChangesAsync();
        ReportEvidence.SealReport(db, keys, old.Id, oldReport.Id, "message", "{\"text\":\"Fictional old report\"}", [], now.AddMonths(-18));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var retention = scope.ServiceProvider.GetRequiredService<SafetyRetention>();
        await retention.PurgeAsync(now, token, onlyCase: old.Id);
        check("D521 retention disposes a report's sealed evidence with its case content", await db.ModerationCases.AnyAsync(c => c.Id == old.Id && c.EvidencePurgedAt != null)
            && !await db.CaseEvidence.AnyAsync(e => e.CaseId == old.Id) && !await db.EvidenceItems.AnyAsync(i => i.CaseId == old.Id));
        check("D521 a live case keeps its sealed evidence", await db.EvidenceItems.AnyAsync(i => i.CaseId == live.Id));
    }

    private sealed class DevelopmentEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Swoovr.Checks";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
