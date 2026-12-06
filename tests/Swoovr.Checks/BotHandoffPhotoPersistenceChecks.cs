using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Bots;
using Swoovr.Api.Media;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D556 (#893, Q224.1 A) on real PostgreSQL, with the real media pipeline, a private local store and fake malware and
/// screening services: a member's photo sent to the team in a bot request is screened like every upload; a passed or flagged
/// one moves to its own private place and is served only on a staff case link (never a member, explicit, own, review or
/// other link, never exported, never in the photo review queue); a blocked one is withheld and opens its case and hold on the
/// sender, as a Serious Safety Incident from a bot request. An upload no request names is removed after 25 hours.
/// </summary>
static class BotHandoffPhotoPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_handoff_photos_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-handoff-photos-" + Guid.NewGuid().ToString("N"));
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
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)29, 32).ToArray()),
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
        services.AddSingleton<IEmailSender>(new QuietEmail());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IMediaStore>();
        var screener = new SwitchScreening();
        var pipeline = new MediaPipeline(scope.ServiceProvider, new PhotoProcessor(), screener, new MediaSettings(true, null, true), new MediaQueue(), NullLogger<MediaPipeline>.Instance);
        var now = DateTimeOffset.UtcNow;
        var token = CancellationToken.None;

        Guid sender = Guid.NewGuid(), bot = Guid.NewGuid(), staff = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = sender, Issuer = "https://issuer.example.test/realms/members", Subject = "handoff-photos-" + sender, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.MemberProfiles.Add(new MemberProfile { AccountId = sender, PublicId = Guid.NewGuid(), DisplayName = "Fictional photo sender", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        db.Accounts.Add(new Account { Id = bot, Issuer = BotProfiles.Issuer, Subject = BotProfiles.Subject(bot), Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.MemberProfiles.Add(new MemberProfile { AccountId = bot, PublicId = Guid.NewGuid(), DisplayName = "Fictional guide", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1), Bot = true });
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "handoff-photos-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        var (low, high) = sender.CompareTo(bot) < 0 ? (sender, bot) : (bot, sender);
        var chat = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now };
        db.Conversations.Add(chat);
        var request = new BotHandoff { Id = Guid.NewGuid(), ConversationId = chat.Id, BotAccountId = bot, MemberAccountId = sender, Question = "Fictional question", Status = BotHandoffStatus.Pending,
            CreatedAt = now, Revision = 1, SharesFollowUps = true, SharesPhotos = true };
        db.BotHandoffs.Add(request);
        await db.SaveChangesAsync();

        var photo = MediaChecks.SyntheticJpeg(400, 300);
        var sent = 0;
        async Task<MediaItem> Send(ScreeningVerdict? verdict, bool bind = true)
        {
            var (item, error) = await pipeline.UploadAsync(sender, photo, null, now, token, chat.Id, deferScreening: true, purpose: HandoffPhotoPolicy.Purpose);
            if (error != MediaUploadError.None || item is null) throw new Exception("Handoff photo upload failed: " + error);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = chat.Id, SenderAccountId = sender, Kind = MessageKind.Photo, Body = "", SentAt = now.AddSeconds(sent++), MediaId = item.Id };
            db.Messages.Add(message);
            if (bind) db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = request.Id, MessageId = message.Id, Text = "", SentAt = message.SentAt, MediaId = item.Id });
            await db.SaveChangesAsync();
            if (verdict is { } v)
            {
                screener.Next = v;
                try { await pipeline.ScreenAsync(item.Id, now, token); }
                catch (Exception failure) when (v == ScreeningVerdict.Blocked && failure is InvalidOperationException or DbUpdateException or IOException) { db.ChangeTracker.Clear(); }
                db.ChangeTracker.Clear();
                item = await db.MediaItems.SingleAsync(i => i.Id == item.Id);
            }
            return item;
        }

        var pending = await Send(null);
        check("D556 a photo for the team is uploaded into quarantine, pending, with its own purpose", pending is { Status: MediaStatus.Pending, Purpose: HandoffPhotoPolicy.Purpose, AlbumId: null }
            && pending.ObjectKey == MediaKeys.Quarantine(pending.Id) && HandoffPhotoPolicy.StaffState(pending) == "checking" && HandoffPhotoPolicy.MemberState(pending.Status) == "team-checking");
        var passed = await Send(ScreeningVerdict.Passed);
        check("D556 a passed photo moves to its own private place, never photos/", passed.Status == MediaStatus.Passed && passed.ObjectKey == MediaKeys.HandoffPhoto(passed.Id)
            && await store.GetAsync(MediaKeys.Quarantine(passed.Id), token) is null && await store.GetAsync(MediaKeys.Photo(passed.Id), token) is null
            && (await store.GetAsync(passed.ObjectKey!, token))?.Length > 0 && HandoffPhotoPolicy.Openable(passed)
            && await db.AuditEntries.AnyAsync(a => a.Action == "media.passed" && a.TargetId == passed.Id.ToString() && a.Detail == HandoffPhotoPolicy.Purpose));
        var flagged = await Send(ScreeningVerdict.Uncertain);
        check("D556 a flagged photo goes to the team in the same private place, still flagged", flagged.Status == MediaStatus.Uncertain && flagged.ObjectKey == MediaKeys.HandoffPhoto(flagged.Id)
            && HandoffPhotoPolicy.StaffState(flagged) == "flagged" && HandoffPhotoPolicy.Openable(flagged) && HandoffPhotoPolicy.MemberState(flagged.Status) == "team-sent");
        foreach (var image in new[] { passed, flagged })
        {
            foreach (var variant in new[] { "member", "explicit", "own", "review", "inspection", "appeal", "verification", "share", "case", "anything" })
                check($"D556 privacy: a {image.Status} team photo is never served on a {variant} link", await pipeline.ServeAsync(image, variant, token) is null);
            check($"D556 privacy: staff on the request can load the {image.Status} one", await pipeline.ServeAsync(image, "handoff", token) is { Length: > 0 });
            check($"D556 privacy: a {image.Status} team photo is never exported as an image", await pipeline.ExportBytesAsync(image, token) is null);
            check($"D556 privacy: a {image.Status} team photo can't be re-sent from a library or album", !AttachmentPolicy.FromLibrary(image) && !AttachmentPolicy.FromAlbum(image, sender, true));
        }
        // PR 926 review: the handoff link serves nothing but these photos, so it never opens ordinary case evidence.
        var reportLike = new MediaItem { Id = passed.Id, AccountId = sender, Status = MediaStatus.Passed, Purpose = ReportEvidencePolicy.Purpose, ObjectKey = passed.ObjectKey, ContentType = "image/jpeg", ScreenedAt = now };
        check("PR 926 privacy: a handoff link never serves report evidence (a case link does)", await pipeline.ServeAsync(reportLike, "handoff", token) is null
            && await pipeline.ServeAsync(reportLike, "case", token) is { Length: > 0 });
        check("D556 privacy: never in the photo review queue, even when flagged", !await PhotoReviewWorkflows.Eligible(db, staff).AnyAsync(i => i.Purpose == HandoffPhotoPolicy.Purpose));
        check("D556 privacy: nothing publishes one outside screening", !await pipeline.PassAsync(pending, null, now, token)
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == pending.Id && i.Status == MediaStatus.Pending && i.ObjectKey == MediaKeys.Quarantine(pending.Id)));

        // PR 926 review: an upload no request names is never removed before its known-content screening; screening removes it.
        var unscreened = await Send(null, bind: false);
        await db.MediaItems.Where(i => i.Id == unscreened.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-26)));
        check("PR 926 the 25-hour expiry leaves an unbound pending photo to its screening", await pipeline.ExpireUnboundHandoffPhotosAsync(now, token) == 0
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == unscreened.Id && i.RemovedAt == null && i.Status == MediaStatus.Pending));
        screener.Next = ScreeningVerdict.Passed;
        await pipeline.ScreenAsync(unscreened.Id, now, token);
        db.ChangeTracker.Clear();
        check("PR 926 once it clears screening, an unbound one is removed", await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == unscreened.Id && i.RemovedAt != null && i.Status == MediaStatus.Passed)
            && await db.AuditEntries.AnyAsync(a => a.Action == "media.removed" && a.TargetId == unscreened.Id.ToString() && a.Detail == "handoff-photo-unbound"));
        check("PR 926 a bound one that clears screening stays", await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == passed.Id && i.RemovedAt == null));

        // A screened upload whose binding is gone (backstop) is removed after 25 hours; bound ones stay with their request.
        var oldUnbound = await Send(ScreeningVerdict.Passed);
        var freshUnbound = await Send(ScreeningVerdict.Passed);
        await db.BotHandoffMessages.Where(m => m.MediaId == oldUnbound.Id || m.MediaId == freshUnbound.Id).ExecuteDeleteAsync();
        await db.MediaItems.Where(i => i.Id == oldUnbound.Id || i.Id == passed.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-26)));
        await db.MediaItems.Where(i => i.Id == freshUnbound.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, now.AddHours(-24)));
        check("D556 the purge sweep runs", await pipeline.SweepAsync(now, token) is not null);
        db.ChangeTracker.Clear();
        async Task<MediaItem?> Fresh(Guid id) => await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id);
        check("D556 an unbound upload is removed after 25 hours, object and all", await Fresh(oldUnbound.Id) is null or { RemovedAt: not null }
            && await store.GetAsync(MediaKeys.HandoffPhoto(oldUnbound.Id), token) is null
            && await db.AuditEntries.AnyAsync(a => a.Action == "media.removed" && a.TargetId == oldUnbound.Id.ToString() && a.Detail == "handoff-photo-unbound"));
        check("D556 an unbound upload inside the margin stays", await Fresh(freshUnbound.Id) is { RemovedAt: null, ObjectKey: not null });
        check("D556 a photo its request names stays, however old", await Fresh(passed.Id) is { RemovedAt: null, Status: MediaStatus.Passed, ObjectKey: not null }
            && await store.GetAsync(MediaKeys.HandoffPhoto(passed.Id), token) is not null);

        // PR 926 review: the member deleting the chat message (delete for both) never takes a request's photo from the team: the
        // chat-message purge leaves it to the request's own retention, while still purging the rest.
        var deletedText = new Message { Id = Guid.NewGuid(), ConversationId = chat.Id, SenderAccountId = sender, Kind = MessageKind.Text, Body = "Fictional deleted text", SentAt = now.AddSeconds(sent++),
            DeletedAt = now - MessagingPolicy.EvidenceRetention - TimeSpan.FromDays(1) };
        db.Messages.Add(deletedText);
        await db.SaveChangesAsync();
        await db.Messages.Where(m => m.MediaId == passed.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.DeletedAt, now - MessagingPolicy.EvidenceRetention - TimeSpan.FromDays(1)));
        var chatPurge = await scope.ServiceProvider.GetRequiredService<Swoovr.Api.Retention.MessageRetention>().PurgeAsync(now, token);
        db.ChangeTracker.Clear();
        check("PR 926 the chat-message purge ran (a deleted text is purged)", !chatPurge.HoldStatusUnavailable && chatPurge.Texts >= 1
            && await db.Messages.AsNoTracking().AnyAsync(m => m.Id == deletedText.Id && m.Body == ""));
        check("PR 926 a request's photo survives the member deleting its chat message", chatPurge.Photos == 0
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == passed.Id && i.RemovedAt == null && i.Status == MediaStatus.Passed)
            && await store.GetAsync(MediaKeys.HandoffPhoto(passed.Id), token) is not null);

        // Last, because it places a hold on the sender (which keeps everything of theirs from the purge).
        // Owner, 6 December 2026: a blocked one is a Serious Safety Incident on the sender, from a bot request; staff never see it.
        var blocked = await Send(ScreeningVerdict.Blocked);
        await pipeline.RecoverBlockedAsync(blocked.Id, now, token);
        db.ChangeTracker.Clear();
        blocked = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == blocked.Id);
        var incident = await db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == blocked.CaseId);
        var hold = blocked.HoldId is { } holdId ? await db.LegalHolds.AsNoTracking().SingleOrDefaultAsync(h => h.Id == holdId) : null;
        var holdTargets = await db.LegalHoldScopes.AsNoTracking().Where(x => x.HoldId == blocked.HoldId).Select(x => x.TargetId).ToListAsync();
        check("D556 a blocked photo is withheld: no staff view and no link of any kind", blocked.Status == MediaStatus.Blocked && HandoffPhotoPolicy.StaffState(blocked) == "withheld"
            && !HandoffPhotoPolicy.Openable(blocked) && await pipeline.ServeAsync(blocked, "handoff", token) is null && HandoffPhotoPolicy.MemberState(blocked.Status) == "not-approved");
        check("D556 its case and hold are on the sender, urgent, from the known-content route", incident is { SystemFlag: "media-known-content", Queue: CaseQueue.Admin, Priority: ReportPriority.Urgent }
            && incident.SubjectAccountId == sender && holdTargets.SequenceEqual([sender]) && !holdTargets.Contains(bot));
        check("D556 the hold and the case's source say it came from a bot request", hold?.Reason.Contains("sent to the Swoovr team in a bot request") == true
            && await db.AuditEntries.AnyAsync(a => a.Action == "media.known-content-source" && a.TargetId == incident!.Id.ToString() && a.Detail == $"media:{blocked.Id:N};bot-handoff:{request.Id:N}"));

        check("D556 the blocked one stays on its known-content route, untouched by the purge", await pipeline.SweepAsync(now, token) is not null
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == blocked.Id && i.Status == MediaStatus.Blocked && i.RemovedAt == null));

        // PR 926 review: an unbound one (the member closed the request first) is still screened, and a match is blocked on the sender.
        var strayBlocked = await Send(ScreeningVerdict.Blocked, bind: false);
        await pipeline.RecoverBlockedAsync(strayBlocked.Id, now, token);
        db.ChangeTracker.Clear();
        strayBlocked = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == strayBlocked.Id);
        var strayCase = await db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == strayBlocked.CaseId);
        check("PR 926 an unbound photo with a known-content match is blocked, with its case on the sender", strayBlocked is { Status: MediaStatus.Blocked, RemovedAt: null, HoldId: not null }
            && strayCase is { SystemFlag: "media-known-content", Priority: ReportPriority.Urgent } && strayCase.SubjectAccountId == sender);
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

    private sealed class QuietEmail : IEmailSender
    {
        public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<EmailOutcome> SendOutcomeAsync(EmailMessage message, CancellationToken cancellationToken) => Task.FromResult(new EmailOutcome("accepted"));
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
