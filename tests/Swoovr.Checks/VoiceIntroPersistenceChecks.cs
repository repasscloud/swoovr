using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Media;
using Swoovr.Api.Profiles;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Q208 (D525, #449) on real PostgreSQL with the real media pipeline, a private local store and a fake audio re-encoder (the
/// real ffmpeg is covered by <see cref="VoiceIntroChecks"/>): a voice introduction is malware-scanned, re-encoded and waits in
/// quarantine for staff in the photo review queue; nobody else can hear it until it is approved; it then plays only in the
/// modes the member chose, only while the switch is on; a replacement keeps the approved clip until it is approved itself;
/// without the re-encoder nothing is stored; the profile version records it; deleting the profile removes it and its modes.
/// </summary>
static class VoiceIntroPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_voice_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-voice-" + Guid.NewGuid().ToString("N"));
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
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Swoovr"] = connection,
            ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)29, 32).ToArray()),
            ["Media:Store"] = "local", ["Media:Local:Path"] = folder, ["Media:Screening:Worker"] = "false",
            [VoiceIntroEndpoints.Switch] = "true",
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var audio = new FakeAudio();
        await using var provider = Provider(settings, audio);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
        var links = scope.ServiceProvider.GetRequiredService<MediaLinks>();
        var pipeline = new MediaPipeline(scope.ServiceProvider, new PhotoProcessor(), new NoImages(), new MediaSettings(true, null, true), new MediaQueue(), NullLogger<MediaPipeline>.Instance);
        var now = DateTimeOffset.UtcNow; var token = CancellationToken.None;

        Guid member = Guid.NewGuid(), staff = Guid.NewGuid(), other = Guid.NewGuid();
        db.Accounts.Add(new Account { Id = member, Issuer = "https://issuer.example.test/realms/members", Subject = "voice-" + member, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.MemberProfiles.Add(new MemberProfile { AccountId = member, PublicId = Guid.NewGuid(), DisplayName = "Fictional voice person", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        foreach (var mode in new[] { "friends", "dating" }) db.MemberModes.Add(new MemberMode { AccountId = member, ModeId = mode, Enabled = true, Visible = true });
        db.Accounts.Add(new Account { Id = staff, Issuer = "https://issuer.example.test/realms/staff", Subject = "voice-staff-" + staff, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.Add(new MediaSafetyAcknowledgement { StaffAccountId = staff, Version = PhotoReviewPolicy.NoticeVersion, AcknowledgedAt = now });
        db.Accounts.Add(new Account { Id = other, Issuer = "https://issuer.example.test/realms/staff", Subject = "voice-staff-" + other, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
        db.Add(new MediaSafetyAcknowledgement { StaffAccountId = other, Version = PhotoReviewPolicy.NoticeVersion, AcknowledgedAt = now });
        await db.SaveChangesAsync();
        var upload = new byte[] { 0x4F, 0x67, 0x67, 0x53, 1, 2, 3, 4 };

        // Without the re-encoder: a clear "unavailable", nothing stored.
        audio.Available = false;
        var (none, refused, _) = await pipeline.UploadVoiceAsync(member, upload, null, now, token);
        check("D525 without ffmpeg a voice clip is refused as unavailable and nothing is stored",
            none is null && refused == AudioUploadError.Unavailable && !await db.MediaItems.AnyAsync(i => i.AccountId == member, token));
        audio.Available = true;
        audio.Next = AudioUploadError.TooLong;
        var (tooLong, longError, _) = await pipeline.UploadVoiceAsync(member, upload, null, now, token);
        check("D525 a clip ffmpeg finds too long is refused and nothing is stored", tooLong is null && longError == AudioUploadError.TooLong && !await db.MediaItems.AnyAsync(i => i.AccountId == member, token));
        audio.Next = AudioUploadError.None;

        // Upload: re-encoded bytes in quarantine, waiting for staff.
        var (first, error, scan) = await pipeline.UploadVoiceAsync(member, upload, null, now, token);
        check("D525 a voice clip is stored re-encoded, in quarantine, waiting for staff", error == AudioUploadError.None && scan == MediaUploadError.None && first is
            { Status: MediaStatus.Uncertain, Purpose: VoiceIntroPolicy.Purpose, ContentType: "audio/mp4", Screener: VoiceIntroPolicy.Screener } && first.ObjectKey!.StartsWith("quarantine/")
            && first.Sha256.SequenceEqual(MediaPolicy.Hash(audio.Output)) && !first.UploadSha256!.SequenceEqual(first.Sha256));
        check("D525 the clip is in the photo review queue", await PhotoReviewWorkflows.Eligible(db, staff).AnyAsync(i => i.Id == first!.Id, token));
        check("D525 before approval only its owner and staff can hear it", await pipeline.ServeAsync(first!, "voice", token) is null
            && await pipeline.ServeAsync(first!, "voice-own", token) is { Length: > 0 } && await pipeline.ServeAsync(first!, "review", token) is { Length: > 0 }
            && await pipeline.ServeAsync(first!, "member", token) is null && await pipeline.ServeAsync(first!, "own", token) is null);
        db.VoiceIntroModes.Add(new VoiceIntroMode { AccountId = member, ModeId = "friends" }); await db.SaveChangesAsync();
        check("D525 nothing is shown before approval", (await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["friends", "dating"], now, token)).Count == 0);

        // Approval publishes it to its own place.
        check("D525 staff approve it from the review queue", await pipeline.PassAsync(first!, staff, now, token));
        var approved = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == first!.Id, token);
        check("D525 an approved clip is published under voice/ and plays on a voice link, never a photo link", approved is { Status: MediaStatus.Passed } && approved.ObjectKey == MediaKeys.Voice(approved.Id)
            && await pipeline.ServeAsync(approved, "voice", token) is { Length: > 0 } && await pipeline.ServeAsync(approved, "member", token) is null);
        var shown = await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["friends", "dating"], now, token);
        check("D525 it plays only in the modes the member chose", shown.Keys.SequenceEqual(["friends"]) && shown["friends"].Id == approved.Id && shown["friends"].Link.Contains(".voice."));
        check("D525 a viewer shown only another mode hears nothing", (await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["dating"], now, token)).Count == 0);
        var off = new ConfigurationBuilder().AddInMemoryCollection(settings.Where(s => s.Key != VoiceIntroEndpoints.Switch)).Build();
        check("D525 with the switch off nothing is shown", (await VoiceIntroEndpoints.ShownAsync(db, off, links, member, ["friends"], now, token)).Count == 0);
        await ProfilePrivacy.CaptureAsync(db, member, now, ProfileChangeOrigin.Member, token); await db.SaveChangesAsync();
        var versions = await db.ProfileVersions.AsNoTracking().Where(v => v.AccountId == member).ToListAsync(token);
        check("D525 the profile version records the clip only in its chosen mode", versions.Any(v => v.ModeId == "friends" && v.ContentJson.Contains(approved.Id.ToString()))
            && versions.Where(v => v.ModeId == "dating").All(v => !v.ContentJson.Contains(approved.Id.ToString())));

        // Replacement: the approved clip keeps playing until the new one is approved.
        var photo = new byte[] { 0x4F, 0x67, 0x67, 0x53, 9, 9, 9 }; audio.Output = [.. audio.Output, 7];
        var (second, _, _) = await pipeline.UploadVoiceAsync(member, photo, approved.Id, now.AddMinutes(1), token);
        check("D525 a new clip waits while the approved one keeps playing", second is { Status: MediaStatus.Uncertain } && second.ReplacesId == approved.Id
            && (await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["friends"], now, token))["friends"].Id == approved.Id);
        check("D525 approving the new clip retires the old one in the same save", await pipeline.PassAsync(second!, staff, now.AddMinutes(2), token)
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == approved.Id && i.Status == MediaStatus.Removed, token)
            && (await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["friends"], now, token))["friends"].Id == second!.Id);

        // PR 870 review: every change to what plays is recorded in the profile version (profile-at-report reads it).
        async Task<string> Friends() => (await db.ProfileVersions.AsNoTracking().Where(v => v.AccountId == member && v.ModeId == "friends")
            .OrderByDescending(v => v.CapturedAt).ThenByDescending(v => v.Id).FirstAsync(token)).ContentJson;
        check("PR 870 the approved replacement is in the Friends version", (await Friends()).Contains(second!.Id.ToString()) && !(await Friends()).Contains(approved.Id.ToString()));
        var current = await db.MediaItems.SingleAsync(i => i.Id == second.Id, token);
        check("PR 870 a rejected clip leaves the Friends version", await pipeline.RejectAsync(current, staff, "Fictional refusal", now, token) && !(await Friends()).Contains(second.Id.ToString()));
        db.ChangeTracker.Clear(); current = await db.MediaItems.SingleAsync(i => i.Id == second.Id, token);
        check("PR 870 restoring it on reconsideration (another Admin) records it in the Friends version again",
            await pipeline.ReconsiderAsync(current, other, "Fictional independent reconsideration", now, token)
            && await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == second.Id && i.Status == MediaStatus.Passed, token) && (await Friends()).Contains(second.Id.ToString()));
        await db.VoiceIntroModes.Where(m => m.AccountId == member).ExecuteDeleteAsync(token);
        await ProfilePrivacy.CaptureAsync(db, member, DateTimeOffset.UtcNow, ProfileChangeOrigin.Member, token);
        check("PR 870 choosing no mode takes it out of the version", !(await Friends()).Contains(second.Id.ToString()));
        db.VoiceIntroModes.Add(new VoiceIntroMode { AccountId = member, ModeId = "friends" }); await db.SaveChangesAsync(token);
        await ProfilePrivacy.CaptureAsync(db, member, DateTimeOffset.UtcNow, ProfileChangeOrigin.Member, token);
        check("PR 870 choosing Friends again puts it back", (await Friends()).Contains(second.Id.ToString()));
        // With the switch off nobody hears it, so a capture made then doesn't claim it was shown.
        await using (var offProvider = Provider(settings.Where(s => s.Key != VoiceIntroEndpoints.Switch).ToDictionary(), audio))
        await using (var offScope = offProvider.CreateAsyncScope())
        {
            var offDb = offScope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
            check("PR 870 the switch is read from the context's application services", VoiceIntroEndpoints.Enabled(db) && !VoiceIntroEndpoints.Enabled(offDb));
            await ProfilePrivacy.CaptureAsync(offDb, member, DateTimeOffset.UtcNow, ProfileChangeOrigin.Member, token);
        }
        check("PR 870 a capture with the switch off records no voice introduction", !(await Friends()).Contains(second.Id.ToString()));

        // Deleting the profile's media removes the clip and where it played.
        await MediaPipeline.RemoveAllAsync(db, member, now.AddMinutes(3), token);
        check("D525 removing the profile removes the clip and its modes", !await db.VoiceIntroModes.AnyAsync(m => m.AccountId == member, token)
            && await db.MediaItems.AsNoTracking().Where(i => i.AccountId == member && i.Purpose == VoiceIntroPolicy.Purpose).AllAsync(i => i.RemovedAt != null, token)
            && (await VoiceIntroEndpoints.ShownAsync(db, config, links, member, ["friends"], now, token)).Count == 0);
    }

    private static ServiceProvider Provider(Dictionary<string, string?> settings, IAudioProcessor audio)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var environment = new DevelopmentEnvironment();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton<IConfiguration>(config); services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton(TimeProvider.System); services.AddScoped<Founders>(); services.AddSwoovrProviders(config);
        services.AddSwoovrPersistence(config.GetConnectionString("Swoovr")); services.AddSwoovrEmail(null, 0, "fictional@example.test");
        services.AddSwoovrMedia(config, environment, true);
        services.AddSingleton<IAttachmentMalwareScanner>(new CleanScanner());
        services.AddSingleton(audio);
        return services.BuildServiceProvider();
    }

    private sealed class FakeAudio : IAudioProcessor
    {
        public bool Available { get; set; } = true;
        public AudioUploadError Next = AudioUploadError.None;
        public byte[] Output = [0, 0, 0, 0x18, .. "ftypM4A "u8, 0, 0, 0, 0, .. "fictional re-encoded audio"u8];
        public Task<ProcessedAudio> ProcessAsync(byte[] upload, CancellationToken cancellationToken) => Task.FromResult(!Available
            ? new ProcessedAudio(AudioUploadError.Unavailable, [], 0, null)
            : Next != AudioUploadError.None ? new ProcessedAudio(Next, [], 0, "ogg") : new ProcessedAudio(AudioUploadError.None, Output, 5, "ogg"));
    }

    private sealed class NoImages : IMediaScreening
    {
        public string Name => "fake";
        public Task<ScreeningResponse> ScreenAsync(byte[] image, CancellationToken cancellationToken) => throw new InvalidOperationException("A voice clip is never sent to image screening.");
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
