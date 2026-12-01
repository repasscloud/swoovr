using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 763 (D505) on real PostgreSQL, through the API's own route maps and middleware in an in-process host with a private
/// local media store and fake malware and screening services: Admin → Bots → Profile reads and saves a bot's details with
/// optimistic concurrency (409 revision-conflict on a stale or repeated first save, nothing changed), validates the closed
/// lists and text limits, refuses members, Support and a stale Admin sign-in, and audits ids only. A bot's photo goes through
/// the member photo pipeline: it shows only once it passes, then as the main photo in every mode; a replacement keeps the old
/// one until it passes and leaves exactly one; an upload still being checked is withdrawn by the next; removing it leaves the
/// bird; a member marked as a bot keeps managing their own photos. The details go with the account (cascade and deletion).
/// </summary>
static class BotProfileDetailsPersistenceChecks
{
    const string Scheme = "bot-profile-checks";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_profiles_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-bot-profiles-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, connection, folder, check);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, string connection, string folder, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var keycloak = new KeycloakOptions { BaseUrl = "https://bots.example.test" };
        Account A(AccountRealm realm, string? issuer = null) => new()
        {
            Id = Guid.NewGuid(), Realm = realm, Issuer = issuer ?? keycloak.Issuer(realm == AccountRealm.Staff ? keycloak.StaffRealm : keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now,
        };
        var staffAdmin = A(AccountRealm.Staff); var support = A(AccountRealm.Staff); var member = A(AccountRealm.Members); var person = A(AccountRealm.Members);
        var bot = A(AccountRealm.Members, BotProfiles.Issuer); bot.Subject = BotProfiles.Subject(bot.Id);
        var signsIn = A(AccountRealm.Members);
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.AddRange(staffAdmin, support, member, person, bot, signsIn);
            var n = 0;
            foreach (var a in new[] { member, person, bot, signsIn })
                db.MemberProfiles.Add(new MemberProfile
                {
                    AccountId = a.Id, PublicId = Guid.NewGuid(), Bot = a == bot || a == signsIn, DisplayName = "Fictional bot profile check " + n++,
                    AgeStatus = a == bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = a == bot ? null : new DateOnly(1990, 1, 1),
                });
            db.RoleGrants.AddRange(new RoleGrant { Id = Guid.NewGuid(), AccountId = staffAdmin.Id, Role = AccountRole.Admin, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = support.Id, Role = AccountRole.Support, GrantedAt = now });
            await db.SaveChangesAsync();
        }

        ClaimsPrincipal User(Account a, DateTimeOffset signedIn, bool otp) => new(new ClaimsIdentity(
            new[] { new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email_verified", "true"), new Claim("auth_time", signedIn.ToUnixTimeSeconds().ToString()),
                new Claim("iat", now.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"), new Claim("sid", "bot-profile-check-" + a.Id.ToString("N")),
                new Claim("azp", a.Realm == AccountRealm.Staff ? "swoovr-admin-web" : "swoovr-web") }
            .Concat(otp ? [new Claim("amr", "otp")] : []), Scheme));
        var principals = new Dictionary<string, ClaimsPrincipal>
        {
            ["admin"] = User(staffAdmin, now.AddMinutes(-5), true),
            ["admin-stale"] = User(staffAdmin, now.AddHours(-3), true),
            ["support"] = User(support, now.AddMinutes(-5), true),
            ["member"] = User(member, now.AddMinutes(-5), false),
        };
        var screening = new SwitchScreening();
        await using var host = await Host.StartAsync(connection, folder, keycloak, principals, screening);
        async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> Send(HttpMethod method, string path, string? who, object? body = null, HttpContent? content = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content ?? (body is null ? null : JsonContent.Create(body)) };
            if (who is not null) request.Headers.Add("X-Bot-Check-User", who);
            using var response = await host.Http.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, raw.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
        }
        string Profile(Guid id) => $"/api/admin/bots/{id}/profile";
        string Photo(Guid id) => $"/api/admin/bots/{id}/photo";
        static string? Text(JsonElement e, string p) => e.GetProperty(p).ValueKind == JsonValueKind.Null ? null : e.GetProperty(p).GetString();
        static string[] List(JsonElement e, string p) => e.GetProperty(p).EnumerateArray().Select(x => x.GetString()!).ToArray();

        // ---- Authorisation: Admin only; a change needs a recent sign-in. ----
        check("bot profile: anonymous callers are refused", (await Send(HttpMethod.Get, Profile(bot.Id), null)).Status == HttpStatusCode.Unauthorized);
        check("bot profile: members are refused", (await Send(HttpMethod.Get, Profile(bot.Id), "member")).Status == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Put, Profile(bot.Id), "member", new BotProfileDetailsRequest("Hi", null, null, null, null, 0))).Status == HttpStatusCode.Forbidden);
        check("bot profile: Support is refused", (await Send(HttpMethod.Get, Profile(bot.Id), "support")).Status == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Put, Profile(bot.Id), "support", new BotProfileDetailsRequest("Hi", null, null, null, null, 0))).Status == HttpStatusCode.Forbidden);
        check("bot profile: an Admin without a recent sign-in can't change it",
            (await Send(HttpMethod.Put, Profile(bot.Id), "admin-stale", new BotProfileDetailsRequest("Hi", null, null, null, null, 0))).Status == HttpStatusCode.Forbidden);
        var read = await Send(HttpMethod.Get, Profile(bot.Id), "admin");
        check("bot profile: an Admin reads an empty profile at revision 0", read.Status == HttpStatusCode.OK && read.Body.GetProperty("revision").GetInt64() == 0
            && Text(read.Body, "headline") is null && List(read.Body, "languages").Length == 0 && read.Body.GetProperty("photo").ValueKind == JsonValueKind.Null
            && !read.Body.GetProperty("signIn").GetBoolean());
        check("bot profile: a person isn't a bot", (await Send(HttpMethod.Get, Profile(person.Id), "admin")) is { Status: HttpStatusCode.NotFound } p && p.Raw.Contains("not-a-bot")
            && (await Send(HttpMethod.Put, Profile(person.Id), "admin", new BotProfileDetailsRequest("Hi", null, null, null, null, 0))).Status == HttpStatusCode.NotFound);

        // ---- Validation: limits, plain text and the closed lists; nothing is stored on a refusal. ----
        async Task<string> Refused(BotProfileDetailsRequest request) => (await Send(HttpMethod.Put, Profile(bot.Id), "admin", request)) is { Status: HttpStatusCode.BadRequest } r ? r.Raw : "";
        check("bot profile: an over-long headline is refused", (await Refused(new(new string('h', 81), null, null, null, null, 0))).Contains("invalid-profile"));
        check("bot profile: an over-long short bio or description is refused", (await Refused(new(null, new string('s', 161), null, null, null, 0))).Contains("invalid-profile")
            && (await Refused(new(null, null, new string('d', 1001), null, null, 0))).Contains("invalid-profile"));
        check("bot profile: control characters are refused", (await Refused(new("Two\nlines", null, null, null, null, 0))).Contains("invalid-profile")
            && (await Refused(new(null, null, "Bell\u0007", null, null, 0))).Contains("invalid-profile"));
        check("bot profile: an unknown language is refused", (await Refused(new(null, null, null, ["en", "klingon"], null, 0))).Contains("unknown-language"));
        check("bot profile: an unknown capability is refused", (await Refused(new(null, null, null, null, ["tell-jokes"], 0))).Contains("unknown-capability"));
        await using (var db = new SwoovrDbContext(options)) check("bot profile: refusals store nothing", !await db.BotProfileDetails.AnyAsync());

        // ---- Save, then optimistic concurrency. ----
        const string headline = "Your fictional guide to Swoovr", bio = "I answer questions about getting started.", description = "First paragraph.\n\nSecond paragraph.";
        var first = await Send(HttpMethod.Put, Profile(bot.Id), "admin", new BotProfileDetailsRequest("  " + headline + "  ", bio, description, ["fr", "en", "fr"], ["safety-info", "profile-tips"], 0));
        check("bot profile: the first save stores the details at revision 1", first.Status == HttpStatusCode.OK && first.Body.GetProperty("revision").GetInt64() == 1
            && Text(first.Body, "headline") == headline && Text(first.Body, "shortBio") == bio && Text(first.Body, "description") == description);
        check("bot profile: languages and capabilities are stored once each in the lists' order",
            List(first.Body, "languages").SequenceEqual(["en", "fr"]) && List(first.Body, "capabilities").SequenceEqual(["profile-tips", "safety-info"]));
        var again = await Send(HttpMethod.Put, Profile(bot.Id), "admin", new BotProfileDetailsRequest("Someone else's first save", null, null, null, null, 0));
        var stale = await Send(HttpMethod.Put, Profile(bot.Id), "admin", new BotProfileDetailsRequest("From the future", null, null, null, null, 7));
        check("bot profile: a second first save and a stale revision are 409 revision-conflict", again.Status == HttpStatusCode.Conflict && again.Raw.Contains("revision-conflict")
            && stale.Status == HttpStatusCode.Conflict && stale.Raw.Contains("revision-conflict"));
        check("bot profile: a conflict changes nothing", (await Send(HttpMethod.Get, Profile(bot.Id), "admin")) is { Body: var unchanged }
            && unchanged.GetProperty("revision").GetInt64() == 1 && Text(unchanged, "headline") == headline);
        var second = await Send(HttpMethod.Put, Profile(bot.Id), "admin", new BotProfileDetailsRequest(headline, "   ", description, ["en"], [], 1));
        check("bot profile: a save at the current revision moves it on; blank clears a field", second.Status == HttpStatusCode.OK && second.Body.GetProperty("revision").GetInt64() == 2
            && Text(second.Body, "shortBio") is null && List(second.Body, "capabilities").Length == 0);
        check("bot profile: the earlier revision now loses", (await Send(HttpMethod.Put, Profile(bot.Id), "admin", new BotProfileDetailsRequest("Late", null, null, null, null, 1))).Status == HttpStatusCode.Conflict);
        await using (var db = new SwoovrDbContext(options))
        {
            var audits = await db.AuditEntries.Where(a => a.Action == "bot.profile-updated" && a.TargetId == bot.Id.ToString()).ToListAsync();
            check("bot profile: each save is audited by the Admin with ids only, never the text", audits.Count == 2 && audits.All(a => a.ActorAccountId == staffAdmin.Id)
                && !await db.AuditEntries.AnyAsync(a => a.Detail != null && (a.Detail.Contains("fictional guide") || a.Detail.Contains("paragraph"))));
            check("bot profile: the member-facing block is the saved details", await BotProfileEndpoints.PublicAsync(db, await db.MemberProfiles.SingleAsync(p => p.AccountId == bot.Id), default)
                is { Headline: headline, ShortBio: null, Description: description } block && block.Languages.SequenceEqual(["en"]));
            // PR 781 review: each save captures a core profile version, so a reported bio stays recoverable after it is cleared.
            var versions = await db.ProfileVersions.Where(v => v.AccountId == bot.Id && v.ModeId == ProfileVersions.Core).OrderBy(v => v.CapturedAt).Select(v => v.ContentJson).ToListAsync();
            check("bot profile: saves are kept in profile-version history", versions.Count >= 2 && versions.Any(v => v.Contains(bio)) && versions[^1].Contains("\"bot\"")
                && !versions[^1].Contains(bio));
            check("bot profile: a person has no bot block", await BotProfileEndpoints.PublicAsync(db, await db.MemberProfiles.SingleAsync(p => p.AccountId == person.Id), default) is null);
        }

        // ---- The photo, through the member photo pipeline. ----
        var jpeg = MediaChecks.SyntheticJpeg(400, 300);
        HttpContent Upload(byte[] data)
        {
            var file = new ByteArrayContent(data);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return new MultipartFormDataContent { { file, "file", "fictional-bot.jpg" } };
        }
        async Task Screen(ScreeningVerdict verdict)
        {
            screening.Next = verdict;
            await using var scope = host.App.Services.CreateAsyncScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<MediaPipeline>();
            await using var db = new SwoovrDbContext(options);
            foreach (var id in await db.MediaItems.Where(i => i.AccountId == bot.Id && i.Status == MediaStatus.Pending && i.RemovedAt == null).Select(i => i.Id).ToListAsync())
                await pipeline.ScreenAsync(id, DateTimeOffset.UtcNow, default);
        }
        async Task<List<MediaItem>> Kept() { await using var db = new SwoovrDbContext(options); return await db.MediaItems.Where(i => i.AccountId == bot.Id && i.RemovedAt == null && i.Status != MediaStatus.Removed).ToListAsync(); }
        async Task<List<MediaPlacement>> Placed() { await using var db = new SwoovrDbContext(options); return await db.MediaPlacements.Where(p => p.AccountId == bot.Id).ToListAsync(); }
        async Task<Dictionary<(Guid, string), PhotoView>> Mains()
        {
            await using var scope = host.App.Services.CreateAsyncScope();
            await using var db = new SwoovrDbContext(options);
            return (await MediaEndpoints.PhotosAsync(db, scope.ServiceProvider.GetRequiredService<MediaLinks>(), [bot.Id], ConnectionModeIds.All, DateTimeOffset.UtcNow, default)).Main;
        }

        check("bot photo: members are refused", (await Send(HttpMethod.Put, Photo(bot.Id), "member", content: Upload(jpeg))).Status == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Delete, Photo(bot.Id), "member")).Status == HttpStatusCode.Forbidden);
        check("bot photo: Support is refused", (await Send(HttpMethod.Put, Photo(bot.Id), "support", content: Upload(jpeg))).Status == HttpStatusCode.Forbidden);
        check("bot photo: a member marked as a bot manages their own photos", (await Send(HttpMethod.Put, Photo(signsIn.Id), "admin", content: Upload(jpeg))) is { Status: HttpStatusCode.Conflict } s
            && s.Raw.Contains("bot-signs-in"));
        check("bot photo: not an image is refused", (await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload("not a photo"u8.ToArray()))).Status is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType
            && (await Kept()).Count == 0);
        var uploaded = await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(jpeg));
        check("bot photo: an upload is accepted and waits for its checks", uploaded.Status == HttpStatusCode.Accepted && uploaded.Body.GetProperty("photo").ValueKind == JsonValueKind.Null
            && uploaded.Body.GetProperty("pending").GetProperty("state").GetString() == "checking" && (await Mains()).Count == 0);
        await Screen(ScreeningVerdict.Passed);
        var firstPhoto = (await Kept()).Single();
        var mains = await Mains();
        check("bot photo: once it passes it is the main photo in every mode", firstPhoto.Status == MediaStatus.Passed
            && ConnectionModeIds.All.All(m => mains.TryGetValue((bot.Id, m), out var v) && v.Id == firstPhoto.Id) && (await Placed()).Count == ConnectionModeIds.All.Count);
        var view = await Send(HttpMethod.Get, Profile(bot.Id), "admin");
        check("bot photo: Admin sees it approved with a member link for the preview", view.Body.GetProperty("photo").GetProperty("state").GetString() == "approved"
            && view.Body.GetProperty("photo").GetProperty("link").GetString()!.StartsWith("api/media/", StringComparison.Ordinal) && view.Body.GetProperty("pending").ValueKind == JsonValueKind.Null);

        // Replace: the old photo shows until the new one passes, then exactly one is left.
        check("bot photo: a replacement is accepted", (await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(MediaChecks.SyntheticJpeg(420, 320)))).Status == HttpStatusCode.Accepted);
        mains = await Mains();
        check("bot photo: the old photo shows while the new one is checked", ConnectionModeIds.All.All(m => mains[(bot.Id, m)].Id == firstPhoto.Id) && (await Kept()).Count == 2);
        // A second replacement before the first is checked withdraws it: at most one upload waits.
        check("bot photo: another upload withdraws the one still being checked", (await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(MediaChecks.SyntheticJpeg(440, 330)))).Status == HttpStatusCode.Accepted
            && (await Kept()) is { Count: 2 } both && both.Count(i => i.Status == MediaStatus.Pending) == 1);
        await Screen(ScreeningVerdict.Passed);
        var kept = await Kept();
        mains = await Mains();
        check("bot photo: replacing leaves exactly one photo, shown in every mode", kept.Count == 1 && kept[0].Id != firstPhoto.Id && kept[0].Status == MediaStatus.Passed
            && ConnectionModeIds.All.All(m => mains[(bot.Id, m)].Id == kept[0].Id) && (await Placed()).All(p => p.MediaId == kept[0].Id && p.IsMain));
        await using (var db = new SwoovrDbContext(options))
            check("bot photo: the replaced photo is retired", (await db.MediaItems.SingleAsync(i => i.Id == firstPhoto.Id)) is { Status: MediaStatus.Removed, RemovedAt: not null });

        // Flagged: waits for photo review and never shows; the approved photo stays.
        await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(MediaChecks.SyntheticJpeg(460, 340)));
        await Screen(ScreeningVerdict.Uncertain);
        view = await Send(HttpMethod.Get, Profile(bot.Id), "admin");
        mains = await Mains();
        check("bot photo: a flagged photo waits for review and the approved one still shows", view.Body.GetProperty("pending").GetProperty("state").GetString() == "in-review"
            && view.Body.GetProperty("photo").GetProperty("id").GetGuid() == kept[0].Id && mains[(bot.Id, ConnectionModeIds.Friends)].Id == kept[0].Id);
        // PR 781 review: a refused replacement leaves the upload waiting for review alone.
        var waitingId = view.Body.GetProperty("pending").GetProperty("id").GetGuid();
        check("bot photo: a refused replacement keeps the photo waiting for review",
            (await Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload("not a photo"u8.ToArray()))).Status is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType
            && (await Kept()).Any(i => i.Id == waitingId && i.Status == MediaStatus.Uncertain)
            && (await Send(HttpMethod.Get, Profile(bot.Id), "admin")).Body.GetProperty("pending").GetProperty("id").GetGuid() == waitingId);
        // Two overlapping uploads are serialised: exactly one stays waiting.
        var racing = await Task.WhenAll(Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(MediaChecks.SyntheticJpeg(480, 360))),
            Send(HttpMethod.Put, Photo(bot.Id), "admin", content: Upload(MediaChecks.SyntheticJpeg(500, 380))));
        var waitingNow = (await Kept()).Where(i => i.Status is MediaStatus.Pending or MediaStatus.Uncertain).ToList();
        check("bot photo: overlapping uploads leave exactly one waiting", racing.All(r => r.Status == HttpStatusCode.Accepted) && waitingNow.Count == 1
            && waitingNow[0].Id != waitingId);

        // Remove: no photo and nothing waiting; members see the bird.
        var removed = await Send(HttpMethod.Delete, Photo(bot.Id), "admin");
        check("bot photo: removing leaves no photo and nothing waiting", removed.Status == HttpStatusCode.OK && removed.Body.GetProperty("photo").ValueKind == JsonValueKind.Null
            && removed.Body.GetProperty("pending").ValueKind == JsonValueKind.Null && (await Kept()).Count == 0 && (await Mains()).Count == 0);
        await using (var db = new SwoovrDbContext(options))
        {
            check("bot photo: changes are audited by the Admin with ids only", await db.AuditEntries.CountAsync(a => a.Action == "bot.photo-set" && a.ActorAccountId == staffAdmin.Id && a.TargetId == bot.Id.ToString()) == 6
                && await db.AuditEntries.AnyAsync(a => a.Action == "bot.photo-removed" && a.ActorAccountId == staffAdmin.Id && a.TargetId == bot.Id.ToString()));
            check("bot photo: no bot photo is ever in an album or a chat", !await db.MediaItems.AnyAsync(i => i.AccountId == bot.Id && (i.AlbumId != null || i.Purpose != null)));
        }

        // ---- The details go with the account. ----
        await using (var db = new SwoovrDbContext(options))
        {
            db.BotProfileDetails.Add(new BotProfileDetails { AccountId = signsIn.Id, Headline = "Fictional", Revision = 1, UpdatedAt = now });
            await db.SaveChangesAsync();
            await db.Accounts.Where(a => a.Id == signsIn.Id).ExecuteDeleteAsync();
            check("bot profile: details cascade with the account", !await db.BotProfileDetails.AnyAsync(d => d.AccountId == signsIn.Id) && await db.BotProfileDetails.AnyAsync(d => d.AccountId == bot.Id));
        }
    }

    sealed class Host : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }

        public static async Task<Host> StartAsync(string connection, string folder, KeycloakOptions keycloak, IReadOnlyDictionary<string, ClaimsPrincipal> principals, IMediaScreening screening)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Swoovr"] = connection, ["Staff:LocalPasswords"] = "true", ["Phone:Required"] = "false",
                ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)41, 32).ToArray()),
                ["Media:Store"] = "local", ["Media:Local:Path"] = folder, ["Media:Screening:Worker"] = "false",
            });
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(keycloak);
            builder.Services.AddSingleton(new SessionEvidencePolicy(new SessionEvidenceOptions(keycloak.AppleAlias, keycloak.GoogleAlias, keycloak.StaffSsoAlias)));
            builder.Services.AddSwoovrPersistence(connection);
            builder.Services.AddScoped<AccountResolver>();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<Founders>();
            builder.Services.AddSwoovrProviders(builder.Configuration);
            MediaSetup.AddSwoovrMedia(builder.Services, builder.Configuration, builder.Environment, true);
            builder.Services.AddSwoovrApplicationEmail(builder.Configuration, true, builder.Environment.EnvironmentName);
            builder.Services.AddSingleton(screening);
            builder.Services.AddSingleton<IAttachmentMalwareScanner, CleanScanner>();
            builder.Services.AddSingleton(principals);
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>(Scheme, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<MemberMutationAuthority>();
            app.UseMiddleware<MfaPrivilegedMiddleware>();
            BotEndpoints.Map(app);
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new Host { App = app, Http = new HttpClient { BaseAddress = new Uri(address) } };
        }

        public async ValueTask DisposeAsync() { Http.Dispose(); await App.StopAsync(); await App.DisposeAsync(); }
    }

    sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        IReadOnlyDictionary<string, ClaimsPrincipal> principals) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers["X-Bot-Check-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }

    sealed class SwitchScreening : IMediaScreening
    {
        public ScreeningVerdict Next = ScreeningVerdict.Passed;
        public string Name => "fake";
        public Task<ScreeningResponse> ScreenAsync(byte[] image, CancellationToken cancellationToken) => Task.FromResult(Next switch
        {
            ScreeningVerdict.Uncertain => new ScreeningResponse(null, EngineState.Completed, [], EngineState.Completed, true, EngineState.Completed, "no-known-match"),
            _ => new ScreeningResponse(null, EngineState.Completed, [], EngineState.Completed, false, EngineState.Completed, "no-known-match"),
        });
        public Task<bool?> ReadyAsync(CancellationToken cancellationToken) => Task.FromResult<bool?>(true);
    }

    sealed class CleanScanner : IAttachmentMalwareScanner
    {
        public string Name => "clamav";
        public Task<bool> HealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MalwareScanResult(AttachmentScanState.Clean, Name, "ClamAV fictional", "1"));
    }
}
