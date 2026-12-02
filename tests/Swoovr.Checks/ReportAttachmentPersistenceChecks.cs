using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Media;
using Swoovr.Api.Moderation;
using Swoovr.Api.Retention;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D499 (#86) on real PostgreSQL, with the real media pipeline, a private local store and fake malware and screening
/// services: a reporter's image is uploaded into quarantine and screened like every upload; a passed or flagged one moves
/// to its own private place and is served only on a staff case link (never a member, shared-album, explicit, own-preview,
/// review, inspection, appeal or verification link, never exported, never in the photo review queue or the member's
/// library); a blocked one is withheld. A report names only the reporter's own, unused, recent, kept images (up to 3, no
/// repeats); staff see each one's state. Unused uploads are purged after 25 hours, named ones once the case content's
/// retention ends, never while a hold covers the reporter; a serious report's hold seals the images with the case.
/// D518 (Q213): a blocked report image opens or joins the case and hold on the reported member, with the reporter recorded
/// as the source, whether it was blocked after the report named it or before; until a report names it, it is only sealed;
/// one never named is escalated with ids only; the reporter's other unusable images are silently left out of the report; and
/// the reporter never gets a case, hold or restriction. A blocked profile photo still opens them on its uploader.
/// </summary>
static class ReportAttachmentPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_report_images_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-report-images-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            await using (var migrate = new SwoovrDbContext(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options)) await migrate.Database.MigrateAsync();
            await RunAsync(connection, folder, check);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static async Task RunAsync(string connection, string folder, Action<string, bool> check)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Swoovr"] = connection,
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)23, 32).ToArray()),
            ["Media:Store"] = "local", ["Media:Local:Path"] = folder, ["Media:Screening:Worker"] = "false",
            ["Moderation:EscalationEmail"] = "fictional-safety@example.test",
        }).Build();
        var environment = new DevelopmentEnvironment();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton<IConfiguration>(config); services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton(TimeProvider.System); services.AddScoped<Founders>(); services.AddSwoovrProviders(config);
        services.AddSwoovrPersistence(config.GetConnectionString("Swoovr")); services.AddSwoovrEmail(null, 0, "fictional@example.test");
        services.AddSwoovrMedia(config, environment, true);
        services.AddSingleton<IAttachmentMalwareScanner>(new CleanScanner());
        var mail = new CapturingEmail();
        services.AddSingleton<IEmailSender>(mail);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IMediaStore>();
        var screener = new SwitchScreening();
        var pipeline = new MediaPipeline(scope.ServiceProvider, new PhotoProcessor(), screener, new MediaSettings(true, null, true), new MediaQueue(), NullLogger<MediaPipeline>.Instance);
        var now = DateTimeOffset.UtcNow;
        var token = CancellationToken.None;

        Guid reporter = Guid.NewGuid(), subject = Guid.NewGuid(), stranger = Guid.NewGuid(), flagger = Guid.NewGuid(), held = Guid.NewGuid(), victim = Guid.NewGuid(), offender = Guid.NewGuid(), staff = Guid.NewGuid(), leaver = Guid.NewGuid(), leaverSubject = Guid.NewGuid();
        Guid lateReporter = Guid.NewGuid(), lateSubject = Guid.NewGuid(), earlyReporter = Guid.NewGuid(), earlySubject = Guid.NewGuid(), lostReporter = Guid.NewGuid(), photoOwner = Guid.NewGuid();
        var n = 0;
        foreach (var id in new[] { reporter, subject, stranger, flagger, held, victim, offender, leaver, leaverSubject, lateReporter, lateSubject, earlyReporter, earlySubject, lostReporter, photoOwner })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "report-images-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional report images person " + n++, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        }
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "report-images-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        await db.SaveChangesAsync();

        var photo = MediaChecks.SyntheticJpeg(400, 300);
        async Task<MediaItem> Upload(Guid owner, ScreeningVerdict? verdict)
        {
            var (item, error) = await pipeline.UploadAsync(owner, photo, null, now, token, deferScreening: true, purpose: ReportEvidencePolicy.Purpose);
            if (error != MediaUploadError.None || item is null) throw new Exception("Report image upload failed: " + error);
            if (verdict is { } v)
            {
                screener.Next = v;
                // A blocked image goes on to the known-content route (case, hold, escalation); this check only needs its status.
                try { await pipeline.ScreenAsync(item.Id, now, token); }
                catch (Exception failure) when (v == ScreeningVerdict.Blocked && failure is InvalidOperationException or DbUpdateException or IOException) { db.ChangeTracker.Clear(); }
                item = await db.MediaItems.SingleAsync(i => i.Id == item.Id);
            }
            return item;
        }

        // Upload: quarantine first, then screening.
        var pending = await Upload(reporter, null);
        check("D499 a report image is uploaded into quarantine, pending, with its own purpose and owner", pending is { Status: MediaStatus.Pending, Purpose: ReportEvidencePolicy.Purpose, AlbumId: null, ConversationId: null }
            && pending.AccountId == reporter && pending.ObjectKey == MediaKeys.Quarantine(pending.Id) && ReportEvidencePolicy.ReporterState(pending) == "checking");
        check("D499 the daily count sees it", await ReportAttachmentEndpoints.UploadsTodayAsync(db, reporter, now, token) == 1 && await ReportAttachmentEndpoints.UploadsTodayAsync(db, stranger, now, token) == 0);

        var passed = await Upload(reporter, ScreeningVerdict.Passed);
        check("D499 a passed image moves to its own private place, never photos/", passed.Status == MediaStatus.Passed && passed.ObjectKey == MediaKeys.ReportEvidence(passed.Id)
            && await store.GetAsync(MediaKeys.Quarantine(passed.Id), token) is null && await store.GetAsync(MediaKeys.Photo(passed.Id), token) is null
            && (await store.GetAsync(passed.ObjectKey!, token))?.Length > 0);
        check("D499 its screening is recorded like any upload", passed.Screener == "fake" && passed.ScreenedAt is not null && passed.KnownContentChecked
            && await db.AuditEntries.AnyAsync(a => a.Action == "media.passed" && a.TargetId == passed.Id.ToString() && a.Detail == "report-evidence"));
        var flagged = await Upload(reporter, ScreeningVerdict.Uncertain);
        check("D499 a flagged image is kept for staff in the same private place, still flagged", flagged.Status == MediaStatus.Uncertain && flagged.ObjectKey == MediaKeys.ReportEvidence(flagged.Id)
            && ReportEvidencePolicy.ReporterState(flagged) == "ready" && ReportEvidencePolicy.StaffState(flagged) == "flagged");
        // D518: blocked before any report names it, so it is only sealed (see the Q213 checks below).
        var blocked = await Upload(flagger, ScreeningVerdict.Blocked);
        check("D499 a known-content match is blocked like any upload, withheld from staff and unusable to the reporter",
            blocked.Status == MediaStatus.Blocked && ReportEvidencePolicy.StaffState(blocked) == "withheld" && ReportEvidencePolicy.ReporterState(blocked) == "unusable"
            && blocked.ObjectKey?.StartsWith("reports/", StringComparison.Ordinal) != true);

        // Privacy: no link but a staff case link ever serves a report image, to anyone.
        foreach (var image in new[] { passed, flagged })
        {
            foreach (var variant in new[] { "member", "explicit", "own", "review", "inspection", "appeal", "verification", "share", "anything" })
                check($"D499 privacy: a {image.Status} report image is never served on a {variant} link", await pipeline.ServeAsync(image, variant, token) is null);
            check($"D499 privacy: staff on the case can load the {image.Status} one", await pipeline.ServeAsync(image, "case", token) is { Length: > 0 });
            check($"D499 privacy: a {image.Status} report image is never exported", await pipeline.ExportBytesAsync(image, token) is null);
            check($"D499 privacy: a {image.Status} report image can't be sent in chat from a library or album",
                !AttachmentPolicy.FromLibrary(image) && !AttachmentPolicy.FromAlbum(image, reporter, true));
        }
        foreach (var variant in new[] { "case", "member", "review", "inspection" })
            check($"D499 privacy: a blocked report image is never served ({variant})", await pipeline.ServeAsync(blocked, variant, token) is null);
        check("D499 privacy: never in the photo review queue, even when flagged",
            !await PhotoReviewWorkflows.Eligible(db, staff).AnyAsync(i => i.Purpose == ReportEvidencePolicy.Purpose));
        var links = scope.ServiceProvider.GetRequiredService<MediaLinks>();
        check("D499 privacy: never in the reporter's own photo library", (await MediaEndpoints.OwnAsync(db, links, reporter, now, token)).Photos.All(p => p.Id != passed.Id && p.Id != flagged.Id && p.Id != pending.Id));
        check("D499 privacy: nothing publishes one outside screening", !await pipeline.PassAsync(pending, null, now, token)
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == pending.Id && i.Status == MediaStatus.Pending && i.ObjectKey == MediaKeys.Quarantine(pending.Id)));

        // Which images a report may name.
        async Task<bool> Accepted(params Guid[] ids) => (await ReportAttachmentEndpoints.ForReportAsync(db, reporter, ids, now, token)).Error is null;
        var (ordered, _) = await ReportAttachmentEndpoints.ForReportAsync(db, reporter, [flagged.Id, pending.Id, passed.Id], now, token);
        check("D499 three of the reporter's own images, checking, passed or flagged, keep the order given", ordered?.Select(i => i.Id).SequenceEqual([flagged.Id, pending.Id, passed.Id]) == true);
        check("D499 none is fine", await Accepted());
        var theirs = await Upload(stranger, ScreeningVerdict.Passed);
        check("D499 never someone else's image", !await Accepted(theirs.Id) && !await Accepted(passed.Id, theirs.Id));
        check("D518 a blocked image may be named by its own reporter (D499 refused it)", (await ReportAttachmentEndpoints.ForReportAsync(db, flagger, [blocked.Id], now, token)).Items?.SingleOrDefault()?.Id == blocked.Id);
        check("D518 never someone else's blocked image", (await ReportAttachmentEndpoints.ForReportAsync(db, reporter, [blocked.Id], now, token)).Error is not null);
        check("D499 never more than three, or one twice", !await Accepted(passed.Id, flagged.Id, pending.Id, Guid.NewGuid()) && !await Accepted(passed.Id, passed.Id));
        check("D499 never an unknown id", !await Accepted(Guid.NewGuid()));
        var chatPhoto = new MediaItem { Id = Guid.NewGuid(), AccountId = reporter, Status = MediaStatus.Passed, Purpose = AttachmentPolicy.Purpose, CreatedAt = now, Sha256 = [1], UploadSha256 = [1], ScreenedAt = now };
        chatPhoto.ObjectKey = MediaKeys.Photo(chatPhoto.Id);
        var profilePhoto = new MediaItem { Id = Guid.NewGuid(), AccountId = reporter, Status = MediaStatus.Passed, CreatedAt = now, Sha256 = [2], UploadSha256 = [2], ScreenedAt = now };
        profilePhoto.ObjectKey = MediaKeys.Photo(profilePhoto.Id);
        db.MediaItems.AddRange(chatPhoto, profilePhoto); await db.SaveChangesAsync();
        check("D499 never a chat or profile photo", !await Accepted(chatPhoto.Id) && !await Accepted(profilePhoto.Id));
        var stale = await Upload(reporter, ScreeningVerdict.Passed);
        await db.MediaItems.Where(i => i.Id == stale.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-24).AddMinutes(-1)));
        async Task<bool> LeftOut(params Guid[] ids) => (await ReportAttachmentEndpoints.ForReportAsync(db, reporter, ids, now, token)) is { Error: null, Items.Count: 0 };
        check("D518 one uploaded more than 24 hours ago is silently left out (D499 refused the report)", await LeftOut(stale.Id));
        var removed = await Upload(reporter, ScreeningVerdict.Passed);
        await pipeline.RemoveAsync(removed, reporter, now, token);
        check("D518 one the reporter removed is silently left out (D499 refused the report)", await LeftOut(removed.Id));

        // Linking: the rows, the case evidence, the staff view, and no second use.
        var item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = subject, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        var report = new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = subject, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
            CategoryId = "spam", Priority = ReportPriority.Normal, CaseId = item.Id, CreatedAt = now };
        db.ModerationCases.Add(item); db.Reports.Add(report);
        ReportAttachmentEndpoints.Link(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), report, item.Id, ordered!, now, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        check("D499 each image is linked to the report in order", (await db.ReportAttachments.Where(a => a.ReportId == report.Id).OrderBy(a => a.Position).Select(a => a.MediaId).ToListAsync())
            .SequenceEqual([flagged.Id, pending.Id, passed.Id]));
        var keptRow = await db.CaseEvidence.AsNoTracking().SingleAsync(e => e.ReportId == report.Id && e.Kind == "report-attachments");
        check("D521 the case keeps only a reference to the images' sealed record", keptRow.Snapshot is null && keptRow.EvidenceItemId is not null && keptRow.Sha256 is { Length: 32 }
            && await db.EvidenceItems.AnyAsync(i => i.Id == keptRow.EvidenceItemId && i.HoldId == null && i.CaseId == item.Id && i.ReportId == report.Id && i.AccountId == null));
        var kept = (await ReportEvidence.OpenAsync(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), db.CaseEvidence.Where(e => e.Id == keptRow.Id), token)).Single();
        check("D499 the case evidence keeps the images (ids and hashes, never the bytes)", kept.MediaIds!.Order().SequenceEqual(new[] { flagged.Id, pending.Id, passed.Id }.Order())
            && kept.Snapshot!.Contains($"\"photo\":\"{passed.Id}\"") && kept.Snapshot.Contains(Convert.ToHexStringLower(passed.Sha256)) && !kept.Snapshot.Contains("reports/"));
        check("D499 an image already in a report can't be used again", !await Accepted(passed.Id));

        // PR 757 review: removal is serialised with report submission by the reporter's lifecycle lease, and a linked image stays.
        check("PR 757 a linked image (still checking) can't be removed", await ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, reporter, pending.Id, TimeProvider.System, token)
            == ReportAttachmentEndpoints.RemoveOutcome.InReport && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == pending.Id && i.RemovedAt == null && i.Status == MediaStatus.Pending));
        var racing = await Upload(reporter, ScreeningVerdict.Passed);
        Task<ReportAttachmentEndpoints.RemoveOutcome> removal;
        await using (var submitter = new SwoovrDbContext(new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options))
        {
            // A submission holds the reporter's lease while it checks and links its images.
            await using (var lease = await AccountLifecycleLease.AcquireAsync(submitter, reporter, token))
            {
                removal = ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, reporter, racing.Id, TimeProvider.System, token);
                await Task.Delay(750);
                check("PR 757 a removal overlapping a submission waits for the reporter's lease", !removal.IsCompleted);
                var second = new Report { Id = Guid.NewGuid(), ReporterAccountId = reporter, SubjectAccountId = subject, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
                    CategoryId = "spam", Priority = ReportPriority.Normal, CaseId = item.Id, CreatedAt = now };
                submitter.Reports.Add(second);
                submitter.ReportAttachments.Add(new ReportAttachment { MediaId = racing.Id, ReportId = second.Id, Position = 0, LinkedAt = now });
                await submitter.SaveChangesAsync();
            }
            check("PR 757 then finds the image linked and refuses, leaving it in the report", await removal == ReportAttachmentEndpoints.RemoveOutcome.InReport
                && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == racing.Id && i.RemovedAt == null && i.Status == MediaStatus.Passed));
        }
        var unlinked = await Upload(reporter, ScreeningVerdict.Passed);
        check("PR 757 an unlinked image is removed", await ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, reporter, unlinked.Id, TimeProvider.System, token)
            == ReportAttachmentEndpoints.RemoveOutcome.Removed && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == unlinked.Id && i.RemovedAt != null));
        check("PR 757 never someone else's", await ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, stranger, racing.Id, TimeProvider.System, token)
            == ReportAttachmentEndpoints.RemoveOutcome.Unknown);
        var staffView = (await ReportAttachmentEndpoints.ForCaseAsync(db, [report.Id], token))[report.Id];
        check("D499 staff see each image's state in order: flagged, checking, ready", staffView.Select(a => (a.Position, a.State)).SequenceEqual([(1, "flagged"), (2, "checking"), (3, "ready")]));
        var retention = scope.ServiceProvider.GetRequiredService<SafetyRetention>();
        check("D499 a linked image is required case evidence", await retention.MediaRequiredAsync(passed, token));

        // Purge: unused uploads after 25 hours; named ones stay with their case.
        var oldUnused = await Upload(reporter, ScreeningVerdict.Passed);
        var freshUnused = await Upload(reporter, ScreeningVerdict.Passed);
        await db.MediaItems.Where(i => i.Id == oldUnused.Id || i.Id == passed.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-26)));
        await db.MediaItems.Where(i => i.Id == freshUnused.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-24).AddMinutes(-30)));
        check("D499 the purge sweep runs", await pipeline.SweepAsync(now, token) is not null);
        async Task<MediaItem?> Fresh(Guid id) => await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id);
        check("D499 an unused upload is purged after 25 hours (object and row)", await Fresh(oldUnused.Id) is null && await store.GetAsync(MediaKeys.ReportEvidence(oldUnused.Id), token) is null);
        check("D499 an unused upload inside the margin stays", await Fresh(freshUnused.Id) is { RemovedAt: null, ObjectKey: not null });
        check("D499 a named image stays with its case, however old", await Fresh(passed.Id) is { RemovedAt: null, Status: MediaStatus.Passed, ObjectKey: not null }
            && await store.GetAsync(MediaKeys.ReportEvidence(passed.Id), token) is not null);

        // A hold over the reporter keeps even an expired unused upload.
        var heldUnused = await Upload(held, ScreeningVerdict.Passed);
        var evidence = scope.ServiceProvider.GetRequiredService<EvidencePreservation>();
        await LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Legal, staff, "Fictional hold over a reporter", [held], [], null, null, null, null, null, "staff", now, token);
        await db.MediaItems.Where(i => i.Id == heldUnused.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-30)));
        await pipeline.SweepAsync(now, token);
        check("D499 under a hold an expired upload leaves use but its image is never deleted", await Fresh(heldUnused.Id) is { RemovedAt: not null, ObjectKey: not null }
            && await store.GetAsync(MediaKeys.ReportEvidence(heldUnused.Id), token) is not null);

        // A serious report's hold seals the images with the case.
        var serious = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = offender, Status = CaseStatus.Open, Queue = CaseQueue.Admin, Priority = ReportPriority.Urgent, CreatedAt = now, UpdatedAt = now };
        var seriousReport = new Report { Id = Guid.NewGuid(), ReporterAccountId = victim, SubjectAccountId = offender, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
            CategoryId = "threats", Priority = ReportPriority.Urgent, CaseId = serious.Id, CreatedAt = now };
        var evidenceImage = await Upload(victim, ScreeningVerdict.Passed);
        db.ModerationCases.Add(serious); db.Reports.Add(seriousReport);
        ReportAttachmentEndpoints.Link(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), seriousReport, serious.Id, [evidenceImage], now, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        var seriousEvidence = await db.CaseEvidence.SingleAsync(e => e.ReportId == seriousReport.Id && e.Kind == "report-attachments");
        var hold = await LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Unknown, null, "Fictional serious incident hold", [victim, offender], [], null, null, null,
            "Release when the case is resolved.", serious.Id, "serious-incident", now, token);
        check("D499 sealing: the serious hold captures the image's record (id, hashes, screening)", await db.EvidenceItems.AnyAsync(e => e.HoldId == hold.Id && e.Kind == "media-item" && e.RecordId == evidenceImage.Id.ToString()));
        check("D499 sealing: and the case evidence naming it", await db.EvidenceItems.AnyAsync(e => e.HoldId == hold.Id && e.Kind == "case-evidence" && e.RecordId == seriousEvidence.Id.ToString()));

        // When the ordinary case's content retention ends, its images go (no hold covers that pair).
        await db.ModerationCases.Where(c => c.Id == item.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.EvidencePurgedAt, now).SetProperty(c => c.Status, CaseStatus.Closed));
        await db.CaseEvidence.Where(e => e.CaseId == item.Id).ExecuteDeleteAsync();
        await pipeline.SweepAsync(now, token);
        check("D499 a named image goes once its case content's retention ends", await Fresh(passed.Id) is null or { ObjectKey: null }
            && await store.GetAsync(MediaKeys.ReportEvidence(passed.Id), token) is null);
        check("D499 the held serious-case image is untouched by every sweep", await Fresh(evidenceImage.Id) is { RemovedAt: null, ObjectKey: not null });

        // PR 757 review: a hold over the reported account only still seals the reporter's images named in that case's evidence.
        var subjectOnly = await LegalHoldEndpoints.PlaceAsync(db, evidence, AccountRole.Legal, staff, "Fictional hold over the reported account only", [offender], [], null, null, null, null, null, "staff", now, token);
        check("PR 757 a hold over the reported account only seals the reporter's image record", await db.EvidenceItems.AnyAsync(e => e.HoldId == subjectOnly.Id && e.Kind == "media-item"
            && e.RecordId == evidenceImage.Id.ToString() && e.AccountId == victim));
        check("PR 757 with the case evidence naming it", await db.EvidenceItems.AnyAsync(e => e.HoldId == subjectOnly.Id && e.Kind == "case-evidence" && e.RecordId == seriousEvidence.Id.ToString()));
        var sealedRecord = await db.EvidenceItems.AsNoTracking().SingleAsync(e => e.HoldId == subjectOnly.Id && e.Kind == "media-item" && e.RecordId == evidenceImage.Id.ToString());
        var opened = evidence.Open(sealedRecord);
        check("PR 757 the sealed record carries the image's hashes and screening, never the bytes", opened.Contains(Convert.ToHexStringLower(evidenceImage.Sha256)) && opened.Contains("\"screener\":\"fake\"")
            && opened.Length < 4096);

        // PR 757 review: a reporter who deletes their account after reporting. Final deletion marks their images removed; the case
        // keeps them, so staff can still open the screened one until the case content's retention ends.
        var leaverCase = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = leaverSubject, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        var leaverReport = new Report { Id = Guid.NewGuid(), ReporterAccountId = leaver, SubjectAccountId = leaverSubject, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
            CategoryId = "spam", Priority = ReportPriority.Normal, CaseId = leaverCase.Id, CreatedAt = now };
        var leaverImage = await Upload(leaver, ScreeningVerdict.Passed);
        var leaverPending = await Upload(leaver, null);
        db.ModerationCases.Add(leaverCase); db.Reports.Add(leaverReport);
        ReportAttachmentEndpoints.Link(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), leaverReport, leaverCase.Id, [leaverImage, leaverPending], now, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        await MediaPipeline.RemoveAllAsync(db, leaver, now, token);
        await db.Accounts.Where(a => a.Id == leaver).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, AccountStatus.Deleted));
        await pipeline.SweepAsync(now, token);
        var retained = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == leaverImage.Id);
        check("PR 757 after the reporter's deletion the screened image is marked removed but kept for the case", retained is { Status: MediaStatus.Removed, ObjectKey: not null }
            && await store.GetAsync(retained.ObjectKey!, token) is not null);
        var leaverView = (await ReportAttachmentEndpoints.ForCaseAsync(db, [leaverReport.Id], token))[leaverReport.Id];
        check("PR 757 staff see it as retained (openable); the never-screened one as removed", leaverView.Select(a => a.State).SequenceEqual(["retained", "removed"]));
        check("PR 757 the case link still serves the retained image to staff", await pipeline.ServeAsync(retained, "case", token) is { Length: > 0 }
            && await pipeline.ServeAsync(retained, "member", token) is null);
        await db.ModerationCases.Where(c => c.Id == leaverCase.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.EvidencePurgedAt, now).SetProperty(c => c.Status, CaseStatus.Closed));
        await db.CaseEvidence.Where(e => e.CaseId == leaverCase.Id).ExecuteDeleteAsync();
        await pipeline.SweepAsync(now, token);
        check("PR 757 once the case content's retention ends the retained image goes", await Fresh(leaverImage.Id) is null or { ObjectKey: null }
            && await store.GetAsync(MediaKeys.ReportEvidence(leaverImage.Id), token) is null);

        // D518 (Q213): a blocked report image never puts a case, hold or restriction on the reporter.
        async Task<bool> Untouched(Guid account) => !await db.Sanctions.AnyAsync(x => x.AccountId == account)
            && !await db.ModerationCases.AnyAsync(c => c.SubjectAccountId == account)
            && !await db.LegalHoldScopes.AnyAsync(x => x.Kind == HoldScopeKind.Account && x.TargetId == account);
        async Task<MediaItem> Block(Guid id)
        {
            screener.Next = ScreeningVerdict.Blocked;
            await pipeline.ScreenAsync(id, now, token);
            db.ChangeTracker.Clear();
            return await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == id);
        }
        (ModerationCase Case, Report Report) Reported(Guid by, Guid about)
        {
            var open = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = about, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
            var made = new Report { Id = Guid.NewGuid(), ReporterAccountId = by, SubjectAccountId = about, SubjectType = ReportSubject.Profile, SubjectRef = Guid.NewGuid().ToString(),
                CategoryId = "harassment", Priority = ReportPriority.Normal, CaseId = open.Id, CreatedAt = now };
            db.ModerationCases.Add(open); db.Reports.Add(made);
            return (open, made);
        }
        async Task<bool> OnSubject(MediaItem image, Guid reportedMember, Guid caseId, Guid reportId, Guid reporterId)
        {
            var hold = image.HoldId is { } h ? await db.LegalHolds.AsNoTracking().SingleOrDefaultAsync(x => x.Id == h) : null;
            List<Guid> scopes = hold is null ? [] : await db.LegalHoldScopes.AsNoTracking().Where(x => x.HoldId == hold.Id).Select(x => x.TargetId).ToListAsync();
            var @case = await db.ModerationCases.AsNoTracking().SingleAsync(c => c.Id == caseId);
            return image.CaseId == caseId && @case is { Queue: CaseQueue.Admin, Priority: ReportPriority.Urgent } && @case.SubjectAccountId == reportedMember
                && hold is { CaseId: not null, Source: "media-screening" } && hold.CaseId == caseId && hold.SourceMediaId == image.Id && scopes.SequenceEqual([reportedMember])
                && await db.AuditEntries.AnyAsync(a => a.Action == "media.known-content-source" && a.TargetId == caseId.ToString()
                    && a.Detail == $"media:{image.Id:N};report:{reportId:N};reporter:{reporterId:N}")
                && await db.EvidenceItems.AnyAsync(e => e.HoldId == hold.Id && e.Kind == "media-item" && e.RecordId == image.Id.ToString());
        }

        // Blocked after the report named it: the case and hold are on the reported member.
        var lateImage = await Upload(lateReporter, null);
        var (lateCase, lateReport) = Reported(lateReporter, lateSubject);
        var (lateItems, _) = await ReportAttachmentEndpoints.ForReportAsync(db, lateReporter, [lateImage.Id], now, token);
        ReportAttachmentEndpoints.Link(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), lateReport, lateCase.Id, lateItems!, now, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        var lateBlocked = await Block(lateImage.Id);
        check("D518 blocked after linking: the case and hold are on the reported member, the reporter recorded as the source, the record sealed",
            await OnSubject(lateBlocked, lateSubject, lateCase.Id, lateReport.Id, lateReporter));
        check("D518 blocked after linking: its image is sealed in the evidence store, never viewable", lateBlocked.ObjectKey == MediaKeys.Evidence(lateBlocked.Id)
            && await store.GetAsync(MediaKeys.Quarantine(lateBlocked.Id), token) is null && await pipeline.ServeAsync(lateBlocked, "case", token) is null
            && (await ReportAttachmentEndpoints.ForCaseAsync(db, [lateReport.Id], token))[lateReport.Id].Single().State == "withheld");
        check("D518 blocked after linking: escalated (ids only) and complete", lateBlocked.PreservationCompletedAt is not null
            && mail.Sent.Any(m => m.Text.Contains(lateCase.Id.ToString())) && !mail.Sent.Any(m => m.Text.Contains(lateReporter.ToString()) || m.Text.Contains(lateSubject.ToString())));
        check("D518 blocked after linking: nothing on the reporter", await Untouched(lateReporter));

        // Blocked before the report: sealed, nothing on anyone, waiting; then a report names it and the route runs on the reported member.
        var earlyBlocked = await Block((await Upload(earlyReporter, null)).Id);
        check("D518 blocked before any report: sealed now, with no case and no hold", earlyBlocked is { Status: MediaStatus.Blocked, CaseId: null, HoldId: null, PreservationCompletedAt: null, PreservationError: "awaiting-report" }
            && earlyBlocked.ObjectKey == MediaKeys.Evidence(earlyBlocked.Id) && await store.GetAsync(MediaKeys.Quarantine(earlyBlocked.Id), token) is null);
        check("D518 it waits for a report until the link window and its margin pass", earlyBlocked.NextPreservationAt > now + ReportEvidencePolicy.PurgeAfter - TimeSpan.FromMinutes(5));
        check("D518 blocked before any report: nothing on the reporter, nothing escalated yet", await Untouched(earlyReporter) && !mail.Sent.Any(m => m.Text.Contains(earlyBlocked.Id.ToString())));
        var earlyRefused = await Upload(earlyReporter, ScreeningVerdict.Passed);
        await db.MediaItems.Where(i => i.Id == earlyRefused.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Rejected));
        var earlyRemoved = await Upload(earlyReporter, ScreeningVerdict.Passed);
        await pipeline.RemoveAsync(earlyRemoved, earlyReporter, now, token);
        db.ChangeTracker.Clear();
        var onlyBlocked = await ReportAttachmentEndpoints.ForReportAsync(db, earlyReporter, [earlyBlocked.Id], now, token);
        var onlyRefused = await ReportAttachmentEndpoints.ForReportAsync(db, earlyReporter, [earlyRefused.Id, earlyRemoved.Id], now, token);
        check("D518 a refused or removed image named in a report is silently left out and the report still goes, the same as with a blocked one",
            onlyBlocked.Error is null && onlyRefused is { Error: null, Items.Count: 0 } && onlyBlocked.Items!.Single().Id == earlyBlocked.Id);
        var (earlyItems, earlyError) = await ReportAttachmentEndpoints.ForReportAsync(db, earlyReporter, [earlyRefused.Id, earlyBlocked.Id, earlyRemoved.Id], now, token);
        check("D518 of several, only the blocked one goes with the report", earlyError is null && earlyItems!.Select(i => i.Id).SequenceEqual([earlyBlocked.Id]));
        var (earlyCase, earlyReport) = Reported(earlyReporter, earlySubject);
        ReportAttachmentEndpoints.Link(db, scope.ServiceProvider.GetRequiredService<EvidenceKeys>(), earlyReport, earlyCase.Id, earlyItems!, now, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        check("D518 linking makes it due at once for the recovery sweep", await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == earlyBlocked.Id && i.NextPreservationAt <= now)
            && (await db.ReportAttachments.AsNoTracking().Where(a => a.ReportId == earlyReport.Id).Select(a => a.MediaId).ToListAsync()).SequenceEqual([earlyBlocked.Id]));
        await pipeline.RecoverBlockedAsync(earlyBlocked.Id, now, token);
        db.ChangeTracker.Clear();
        var earlyLinked = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == earlyBlocked.Id);
        check("D518 blocked before the report, then named: the case and hold are on the reported member, the record sealed",
            await OnSubject(earlyLinked, earlySubject, earlyCase.Id, earlyReport.Id, earlyReporter) && earlyLinked.PreservationCompletedAt is not null && earlyLinked.PreservationError is null);
        check("D518 blocked before the report, then named: nothing on the reporter", await Untouched(earlyReporter));
        // PR 855 review: what follows never tells the blocked image (now in a report) from the refused or removed ones either.
        async Task<bool> SameAgain(Guid image) => (await ReportAttachmentEndpoints.ForReportAsync(db, earlyReporter, [image], now, token)) is { Error: null, Items.Count: 0 };
        check("PR 855 naming the linked blocked image again is left out, like naming a refused or removed one again",
            await SameAgain(earlyBlocked.Id) && await SameAgain(earlyRefused.Id) && await SameAgain(earlyRemoved.Id));
        async Task<ReportAttachmentEndpoints.RemoveOutcome> Remove(Guid image) => await ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, earlyReporter, image, TimeProvider.System, token);
        check("PR 855 removing reads the same for each: the linked blocked one, an already removed one, and a refused one (twice)",
            await Remove(earlyBlocked.Id) == ReportAttachmentEndpoints.RemoveOutcome.Removed && await Remove(earlyRemoved.Id) == ReportAttachmentEndpoints.RemoveOutcome.Removed
            && await Remove(earlyRefused.Id) == ReportAttachmentEndpoints.RemoveOutcome.Removed && await Remove(earlyRefused.Id) == ReportAttachmentEndpoints.RemoveOutcome.Removed);
        db.ChangeTracker.Clear();
        check("PR 855 the linked blocked image stays in its report, unchanged", await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == earlyBlocked.Id && i.RemovedAt == null && i.CaseId == earlyCase.Id)
            && await db.ReportAttachments.AnyAsync(a => a.MediaId == earlyBlocked.Id && a.ReportId == earlyReport.Id));

        // Never linked (DEFAULT): escalated with ids only once the window and its margin pass; no case, no subject, nothing on the reporter.
        var lost = await Block((await Upload(lostReporter, null)).Id);
        await db.MediaItems.Where(i => i.Id == lost.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now - ReportEvidencePolicy.PurgeAfter - TimeSpan.FromMinutes(5)));
        check("D518 the recovery sweep picks it up when due", (await pipeline.RecoverBlockedSweepAsync(now + ReportEvidencePolicy.PurgeAfter + TimeSpan.FromMinutes(2), token)).Completed > 0);
        db.ChangeTracker.Clear();
        var lostDone = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == lost.Id);
        var lostMail = mail.Sent.Where(m => m.Text.Contains(lost.Id.ToString())).ToList();
        check("D518 never linked: escalated with ids only and complete, with no case and no hold", lostDone is { CaseId: null, HoldId: null, PreservationCompletedAt: not null }
            && lostMail.Count == 1 && lostMail[0].Text.Contains("report-image-known-content") && !lostMail[0].Text.Contains(lostReporter.ToString())
            && lostMail[0].Html!.Contains(lost.Id.ToString()) && await db.AuditEntries.AnyAsync(a => a.Action == "media.escalated" && a.TargetId == lost.Id.ToString()));
        check("D518 never linked: its image stays sealed", lostDone.ObjectKey == MediaKeys.Evidence(lost.Id) && await store.GetAsync(lostDone.ObjectKey!, token) is not null);
        var dropped = await Block((await Upload(lostReporter, null)).Id);
        check("D518 one the reporter removes is never linked: escalated at once", await ReportAttachmentEndpoints.RemoveUnlinkedAsync(db, pipeline, lostReporter, dropped.Id, TimeProvider.System, token)
            == ReportAttachmentEndpoints.RemoveOutcome.Removed);
        await pipeline.RecoverBlockedAsync(dropped.Id, now, token);
        db.ChangeTracker.Clear();
        check("D518 removed then escalated with ids only, with no case", await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == dropped.Id && i.CaseId == null && i.HoldId == null && i.PreservationCompletedAt != null)
            && mail.Sent.Count(m => m.Text.Contains(dropped.Id.ToString())) == 1);
        check("D518 never linked: nothing on the reporter", await Untouched(lostReporter) && await Untouched(flagger));

        // A blocked profile photo still opens the case and hold on whoever uploaded it.
        var (profileUpload, profileError) = await pipeline.UploadAsync(photoOwner, photo, null, now, token, deferScreening: true);
        check("D518 a profile photo uploads", profileError == MediaUploadError.None && profileUpload is { Purpose: null });
        var profileBlocked = await Block(profileUpload!.Id);
        var ownerCase = await db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == profileBlocked.CaseId);
        var ownerHold = await db.LegalHoldScopes.AsNoTracking().Where(x => x.HoldId == profileBlocked.HoldId).Select(x => x.TargetId).ToListAsync();
        check("D518 a blocked profile photo still opens the case and hold on its uploader", ownerCase is { SystemFlag: "media-known-content" } && ownerCase.SubjectAccountId == photoOwner
            && ownerHold.SequenceEqual([photoOwner]) && profileBlocked.PreservationCompletedAt is not null
            && !await db.AuditEntries.AnyAsync(a => a.Action == "media.known-content-source" && a.TargetId == ownerCase.Id.ToString()));
    }

    private sealed class SwitchScreening : IMediaScreening
    {
        public ScreeningVerdict Next = ScreeningVerdict.Passed;
        public string Name => "fake";
        public Task<ScreeningResponse> ScreenAsync(byte[] image, CancellationToken cancellationToken) => Task.FromResult(Next switch
        {
            ScreeningVerdict.Blocked => new ScreeningResponse(null, EngineState.Completed, [], EngineState.Completed, false, EngineState.Completed, "csam", "exact", "fake"),
            ScreeningVerdict.Uncertain => new ScreeningResponse(null, EngineState.Completed, [], EngineState.Completed, true, EngineState.Completed, "no-known-match"),
            _ => new ScreeningResponse(null, EngineState.Completed, [], EngineState.Completed, false, EngineState.Completed, "no-known-match"),
        });
    }

    private sealed class CapturingEmail : IEmailSender
    {
        public readonly List<EmailMessage> Sent = [];
        public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken) { lock (Sent) Sent.Add(message); return Task.FromResult(true); }
        public Task<EmailOutcome> SendOutcomeAsync(EmailMessage message, CancellationToken cancellationToken) { lock (Sent) Sent.Add(message); return Task.FromResult(new EmailOutcome("accepted")); }
    }

    private sealed class CleanScanner : IAttachmentMalwareScanner
    {
        public string Name => "clamav";
        public Task<bool> HealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MalwareScanResult(AttachmentScanState.Clean, Name, "ClamAV fictional", "1"));
    }

    private sealed class DevelopmentEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Swoovr.Checks";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
