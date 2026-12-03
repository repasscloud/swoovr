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
using Swoovr.Api.Places;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D532 (issue 828) on real PostgreSQL, through the API's own route maps and middleware in an in-process host with a private local
/// media store (the R2 stand-in), fake malware and screening services and mocked Google provider media. Covers: who may use the
/// cover and Google photo routes (anonymous, members, Business and Legal refused; Support and Admin allowed, Admin with MFA
/// elevation); the Google preview listing photo tokens; previews served no-store and never stored; the rehost gate (off: 409 and
/// nothing stored; on: the photo goes through the pipeline into the store as the cover with its Google attribution); an
/// authorised upload with alt text and credit; screening states (pass, flagged then reviewed, rejected) never overwriting the
/// current cover; replacement retiring the old cover and its object; duplicate and overlapping uploads leaving one waiting;
/// invalid uploads and expired tokens changing nothing; removal; the member card's cover; and that the database holds no Google
/// photo name, media address or key.
/// </summary>
static class PlaceCoverPersistenceChecks
{
    const string Scheme = "place-cover-checks";
    const string PhotoRef = "AUc7FictionalCoverRef";
    const string PlaceId = "ChIJFictionalCoverPlace";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_place_covers_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-place-covers-" + Guid.NewGuid().ToString("N"));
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
        var keycloak = new KeycloakOptions { BaseUrl = "https://covers.example.test" };
        Account A(AccountRealm realm) => new()
        {
            Id = Guid.NewGuid(), Realm = realm, Issuer = keycloak.Issuer(realm == AccountRealm.Staff ? keycloak.StaffRealm : keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now,
            RegisteredFirstName = "Fictional", RegisteredLastName = "Staff",
        };
        var staffAdmin = A(AccountRealm.Staff); var support = A(AccountRealm.Staff); var reviewer = A(AccountRealm.Staff); var business = A(AccountRealm.Staff);
        var legal = A(AccountRealm.Staff); var member = A(AccountRealm.Members);
        var place = new SwoovrPlace
        {
            Id = Guid.NewGuid(), Name = "Fictional Cover Café", NameKey = "fictional cover cafe", Kind = SwoovrPlaceKind.Cafe, AddressLine1 = "1 Fictional Lane",
            Suburb = "Adelaide", SuburbKey = "adelaide", CountryCode = "AU", Status = SwoovrPlaceStatus.Listed, AddedBy = staffAdmin.Id, AddedAt = now, UpdatedBy = staffAdmin.Id, UpdatedAt = now,
        };
        var bare = new SwoovrPlace
        {
            Id = Guid.NewGuid(), Name = "Fictional Bare Park", NameKey = "fictional bare park", Kind = SwoovrPlaceKind.Park, AddressLine1 = "2 Fictional Lane",
            Suburb = "Adelaide", SuburbKey = "adelaide", CountryCode = "AU", Status = SwoovrPlaceStatus.Listed, AddedBy = staffAdmin.Id, AddedAt = now, UpdatedBy = staffAdmin.Id, UpdatedAt = now,
        };
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.AddRange(staffAdmin, support, reviewer, business, legal, member);
            db.MemberProfiles.Add(new MemberProfile { AccountId = member.Id, PublicId = Guid.NewGuid(), DisplayName = "Fictional cover member", AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
            db.RoleGrants.AddRange(new RoleGrant { Id = Guid.NewGuid(), AccountId = staffAdmin.Id, Role = AccountRole.Admin, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = support.Id, Role = AccountRole.Support, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = reviewer.Id, Role = AccountRole.Admin, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = business.Id, Role = AccountRole.Business, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = legal.Id, Role = AccountRole.Legal, GrantedAt = now });
            db.Set<MediaSafetyAcknowledgement>().Add(new MediaSafetyAcknowledgement { StaffAccountId = reviewer.Id, Version = PhotoReviewPolicy.NoticeVersion, AcknowledgedAt = now });
            db.SwoovrPlaces.AddRange(place, bare);
            await db.SaveChangesAsync();
        }

        ClaimsPrincipal User(Account a, bool otp) => new(new ClaimsIdentity(
            new[] { new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email_verified", "true"), new Claim("auth_time", now.AddMinutes(-5).ToUnixTimeSeconds().ToString()),
                new Claim("iat", now.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"), new Claim("sid", "place-cover-check-" + a.Id.ToString("N")),
                new Claim("azp", a.Realm == AccountRealm.Staff ? "swoovr-admin-web" : "swoovr-web") }
            .Concat(otp ? [new Claim("amr", "otp")] : []), Scheme));
        var principals = new Dictionary<string, ClaimsPrincipal>
        {
            ["admin"] = User(staffAdmin, true), ["reviewer"] = User(reviewer, true), ["admin-unelevated"] = User(staffAdmin, false), ["support"] = User(support, true),
            ["business"] = User(business, true), ["legal"] = User(legal, true), ["member"] = User(member, false),
        };
        var screening = new SwitchScreening();
        var photos = new FakePhotos();
        var jpeg = MediaChecks.SyntheticJpeg(640, 480);

        // ---- Rehost gate off (the DEFAULT): previews work, the import is refused and stores nothing ----
        await using (var host = await Host.StartAsync(connection, folder, keycloak, principals, screening, photos, rehost: false))
        {
            var send = Sender(host);
            var preview = await send(HttpMethod.Post, "/api/admin/swoovr-places/google-preview", "support", new GooglePlacePreviewRequest("https://maps.app.goo.gl/FictionalCoverLink"), null);
            if (preview.Status != HttpStatusCode.OK) throw new Exception("place cover preview: " + (int)preview.Status + " " + preview.Raw);
            var token = preview.Body.GetProperty("place").GetProperty("photos")[0].GetProperty("token").GetString()!;
            check("place cover: the preview lists photo tokens with photographers", preview.Status == HttpStatusCode.OK && preview.Body.GetProperty("place").GetProperty("photos").GetArrayLength() == 2
                && preview.Body.GetProperty("place").GetProperty("photos")[0].GetProperty("authors")[0].GetProperty("name").GetString() == "Fictional Photographer");
            check("place cover: the preview never shows a photo name or media address", !preview.Raw.Contains(PhotoRef) && !preview.Raw.Contains("googleusercontent"));
            var availability = await send(HttpMethod.Get, "/api/admin/swoovr-places/google-preview", "support", null, null);
            check("place cover: availability says Google photos can't be kept", availability.Body.GetProperty("photoImport").GetBoolean() == false);
            var thumb = await host.Raw(HttpMethod.Get, $"/api/admin/swoovr-places/google-photos/{token}?size=thumb", "support");
            check("place cover: a thumbnail is served no-store at 320 px", thumb.StatusCode == HttpStatusCode.OK && thumb.Headers.CacheControl?.NoStore == true
                && thumb.Content.Headers.ContentType?.MediaType == "image/jpeg" && photos.Sides.Last() == GooglePlacePhotos.ThumbSide);
            var large = await host.Raw(HttpMethod.Get, $"/api/admin/swoovr-places/google-photos/{token}?size=large", "support");
            check("place cover: the larger preview is 800 px", large.StatusCode == HttpStatusCode.OK && photos.Sides.Last() == GooglePlacePhotos.PreviewSide);
            check("place cover: a member can't load a preview photo", (await host.Raw(HttpMethod.Get, $"/api/admin/swoovr-places/google-photos/{token}?size=thumb", "member")).StatusCode == HttpStatusCode.Forbidden);
            check("place cover: another staff member can't use someone else's token", (await host.Raw(HttpMethod.Get, $"/api/admin/swoovr-places/google-photos/{token}?size=thumb", "admin")).StatusCode == HttpStatusCode.Gone);
            check("place cover: an unknown size is refused", (await host.Raw(HttpMethod.Get, $"/api/admin/swoovr-places/google-photos/{token}?size=huge", "support")).StatusCode == HttpStatusCode.BadRequest);
            var refused = await send(HttpMethod.Post, $"/api/admin/swoovr-places/{place.Id}/cover/google", "support", new GooglePlacePhotoImport(token, null), null);
            check("place cover: with rehosting off the import is refused with a clear message", refused.Status == HttpStatusCode.Conflict && refused.Raw.Contains("google-photo-import-off") && refused.Raw.Contains("authorised"));
            await using var db = new SwoovrDbContext(options);
            check("place cover: a refused import stores nothing", !await db.SwoovrPlacePhotos.AnyAsync() && !await db.MediaItems.AnyAsync() && (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any()));
            var view = await send(HttpMethod.Get, $"/api/admin/swoovr-places/{place.Id}/cover", "support", null, null);
            check("place cover: the view says uploads work and Google import doesn't", view.Status == HttpStatusCode.OK && view.Body.GetProperty("uploadsAvailable").GetBoolean()
                && !view.Body.GetProperty("googleImportAllowed").GetBoolean() && view.Body.GetProperty("cover").ValueKind == JsonValueKind.Null);
        }

        // ---- Rehost gate on ----
        await using (var host = await Host.StartAsync(connection, folder, keycloak, principals, screening, photos, rehost: true))
        {
            var send = Sender(host);
            var services = host.App.Services;
            string Cover(Guid id) => $"/api/admin/swoovr-places/{id}/cover";
            MultipartFormDataContent Upload(byte[] data, string? alt = null, string? credit = null)
            {
                var form = new MultipartFormDataContent { { new ByteArrayContent(data), "file", "cover.jpg" } };
                if (alt is not null) form.Add(new StringContent(alt), "alt");
                if (credit is not null) form.Add(new StringContent(credit), "credit");
                return form;
            }
            async Task Screen(ScreeningVerdict verdict)
            {
                screening.Next = verdict;
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                foreach (var id in await db.MediaItems.Where(i => i.Status == MediaStatus.Pending && i.RemovedAt == null).Select(i => i.Id).ToListAsync())
                {
                    await using var one = services.CreateAsyncScope();
                    await one.ServiceProvider.GetRequiredService<MediaPipeline>().ScreenAsync(id, DateTimeOffset.UtcNow, default);
                }
            }
            async Task<SwoovrPlaceCover?> MemberCover(Guid id)
            {
                await using var scope = services.CreateAsyncScope();
                return await PlaceCoverEndpoints.MemberCoverAsync(scope.ServiceProvider.GetRequiredService<SwoovrDbContext>(), scope.ServiceProvider.GetRequiredService<MediaLinks>(), id, DateTimeOffset.UtcNow, default);
            }
            async Task<List<SwoovrPlacePhoto>> Rows(Guid id) { await using var db = new SwoovrDbContext(options); return await db.SwoovrPlacePhotos.AsNoTracking().Where(p => p.PlaceId == id).ToListAsync(); }

            // Authorisation.
            check("place cover: anonymous callers are refused", (await send(HttpMethod.Get, Cover(place.Id), null, null, null)).Status == HttpStatusCode.Unauthorized);
            foreach (var who in new[] { "member", "business", "legal" })
                check($"place cover: {who} is refused", (await send(HttpMethod.Get, Cover(place.Id), who, null, null)).Status == HttpStatusCode.Forbidden
                    && (await send(HttpMethod.Put, Cover(place.Id), who, null, Upload(jpeg))).Status == HttpStatusCode.Forbidden
                    && (await send(HttpMethod.Delete, Cover(place.Id), who, null, null)).Status == HttpStatusCode.Forbidden);
            check("place cover: an Admin without MFA elevation can't change it", (await send(HttpMethod.Put, Cover(place.Id), "admin-unelevated", null, Upload(jpeg))).Status == HttpStatusCode.Forbidden);
            check("place cover: an unknown place is 404", (await send(HttpMethod.Get, Cover(Guid.NewGuid()), "support", null, null)).Status == HttpStatusCode.NotFound
                && (await send(HttpMethod.Put, Cover(Guid.NewGuid()), "support", null, Upload(jpeg))).Status == HttpStatusCode.NotFound);

            // No photo is valid.
            check("place cover: a place without a photo has no cover and the member card none", (await send(HttpMethod.Get, Cover(bare.Id), "support", null, null)).Body.GetProperty("cover").ValueKind == JsonValueKind.Null
                && await MemberCover(bare.Id) is null);

            // Google import end to end: fetched server-side, through the pipeline, into the store, as the cover once it passes.
            var preview = await send(HttpMethod.Post, "/api/admin/swoovr-places/google-preview", "support", new GooglePlacePreviewRequest("https://maps.app.goo.gl/FictionalCoverLink"), null);
            var token = preview.Body.GetProperty("place").GetProperty("photos")[1].GetProperty("token").GetString()!;
            var imported = await send(HttpMethod.Post, Cover(place.Id) + "/google", "support", new GooglePlacePhotoImport(token, "The café's front"), null);
            check("place cover: a Google import is accepted and waits for its checks", imported.Status == HttpStatusCode.Accepted && imported.Body.GetProperty("cover").ValueKind == JsonValueKind.Null
                && imported.Body.GetProperty("pending").GetProperty("state").GetString() == "checking" && imported.Body.GetProperty("pending").GetProperty("source").GetString() == "google");
            check("place cover: the import fetched the 1600 px media for the chosen photo", photos.Sides.Last() == GooglePlacePhotos.ImportSide && photos.Names.Last().EndsWith(PhotoRef + "2", StringComparison.Ordinal));
            check("place cover: the member card shows nothing while it's checked", await MemberCover(place.Id) is null);
            await Screen(ScreeningVerdict.Passed);
            var view = await send(HttpMethod.Get, Cover(place.Id), "support", null, null);
            var first = view.Body.GetProperty("cover");
            check("place cover: once it passes it is the cover, with the photographer's attribution", first.GetProperty("state").GetString() == "approved"
                && first.GetProperty("attribution").GetString() == "Photo: Second Fictional Photographer · Google Maps" && first.GetProperty("altText").GetString() == "The café's front"
                && first.GetProperty("link").GetString()!.StartsWith("api/media/", StringComparison.Ordinal) && view.Body.GetProperty("pending").ValueKind == JsonValueKind.Null);
            var card = await MemberCover(place.Id);
            check("place cover: the member card shows the approved cover and its credit", card is { Width: > 0, Height: > 0, AltText: "The café's front", Attribution: "Photo: Second Fictional Photographer · Google Maps" }
                && card.Link.StartsWith("api/media/", StringComparison.Ordinal));
            var served = await host.Http.GetAsync("/api/media/" + card!.Link["api/media/".Length..]);
            check("place cover: the member link serves the re-encoded image", served.StatusCode == HttpStatusCode.OK && MediaPolicy.Sniff(await served.Content.ReadAsByteArrayAsync()) == "image/jpeg");
            Guid firstMedia;
            await using (var db = new SwoovrDbContext(options))
            {
                var item = await db.MediaItems.SingleAsync();
                firstMedia = item.Id;
                check("place cover: the stored object is in the private store under photos/", item is { Purpose: PlacePhotoPolicy.Purpose, Status: MediaStatus.Passed, ContentType: "image/jpeg" }
                    && item.ObjectKey == MediaKeys.Photo(item.Id) && File.Exists(Path.Combine(folder, "photos", item.Id.ToString("N"))) && !File.Exists(Path.Combine(folder, "quarantine", item.Id.ToString("N"))));
                check("place cover: the stored copy is the pipeline's re-encoding, not Google's bytes", !item.Sha256.SequenceEqual(MediaPolicy.Hash(photos.Bytes)));
            }

            // Expired tokens and a duplicate click change nothing.
            photos.Expired = true;
            var stale = await send(HttpMethod.Post, Cover(place.Id) + "/google", "support", new GooglePlacePhotoImport(token, null), null);
            check("place cover: an expired photo name answers 410 and keeps the cover", stale.Status == HttpStatusCode.Gone && stale.Raw.Contains("google-photo-expired")
                && (await Rows(place.Id)).Count(r => r.State == PlacePhotoState.Active) == 1 && (await Rows(place.Id)).Count == 1);
            photos.Expired = false;
            check("place cover: a forged token is refused", (await send(HttpMethod.Post, Cover(place.Id) + "/google", "support", new GooglePlacePhotoImport("forged-" + token[7..], null), null)).Status == HttpStatusCode.Gone);

            // Authorised upload, flagged: waits for review and never replaces the cover until approved.
            check("place cover: an over-long credit is refused", (await send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(jpeg, credit: new string('c', 201)))).Status == HttpStatusCode.BadRequest);
            check("place cover: not an image is refused and changes nothing", (await send(HttpMethod.Put, Cover(place.Id), "support", null, Upload("not a photo"u8.ToArray()))).Status is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType
                && (await Rows(place.Id)).Count == 1);
            var uploaded = await send(HttpMethod.Put, Cover(place.Id), "admin", null, Upload(MediaChecks.SyntheticJpeg(700, 500), "Inside the café", "Photo: Fictional Studio"));
            check("place cover: an authorised upload is accepted with its credit", uploaded.Status == HttpStatusCode.Accepted && uploaded.Body.GetProperty("pending").GetProperty("source").GetString() == "upload"
                && uploaded.Body.GetProperty("pending").GetProperty("attribution").GetString() == "Photo: Fictional Studio");
            await Screen(ScreeningVerdict.Uncertain);
            view = await send(HttpMethod.Get, Cover(place.Id), "support", null, null);
            check("place cover: a flagged upload waits for photo review and the cover stays", view.Body.GetProperty("pending").GetProperty("state").GetString() == "in-review"
                && view.Body.GetProperty("cover").GetProperty("id").GetGuid() == first.GetProperty("id").GetGuid() && (await MemberCover(place.Id))!.Attribution!.Contains("Google Maps"));
            // The reviewer approves it: it replaces the cover, and the old cover and its object are retired.
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                var waiting = await db.MediaItems.SingleAsync(i => i.Status == MediaStatus.Uncertain);
                var queue = await send(HttpMethod.Get, "/api/admin/media/review", "reviewer", null, null);
                check("place cover: photo review names the destination Place cover", queue.Raw.Contains("\"destination\":\"place\""));
                check("place cover: the reviewer's approval passes it", await scope.ServiceProvider.GetRequiredService<MediaPipeline>().PassAsync(waiting, reviewer.Id, DateTimeOffset.UtcNow, default,
                    new MediaReviewMetadata("APPROVED_STANDARD", null)));
            }
            view = await send(HttpMethod.Get, Cover(place.Id), "support", null, null);
            var rows = await Rows(place.Id);
            check("place cover: the approved upload is the one cover", view.Body.GetProperty("cover").GetProperty("source").GetString() == "upload"
                && rows.Count(r => r.IsCover) == 1 && rows.Single(r => r.IsCover).State == PlacePhotoState.Active && (await MemberCover(place.Id))!.Attribution == "Photo: Fictional Studio");
            await using (var db = new SwoovrDbContext(options))
            {
                check("place cover: the replaced cover is retired and its object deleted", rows.Single(r => r.MediaId == firstMedia).State == PlacePhotoState.Replaced
                    && await db.MediaItems.SingleAsync(i => i.Id == firstMedia) is { Status: MediaStatus.Removed, ObjectKey: null } && !File.Exists(Path.Combine(folder, "photos", firstMedia.ToString("N"))));
            }

            // Rejected: the cover stays; a refused photo shows as not approved.
            await send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(720, 520)));
            await Screen(ScreeningVerdict.Uncertain);
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                var waiting = await db.MediaItems.SingleAsync(i => i.Status == MediaStatus.Uncertain);
                await scope.ServiceProvider.GetRequiredService<MediaPipeline>().RejectAsync(waiting, reviewer.Id, null, DateTimeOffset.UtcNow, default, new MediaReviewMetadata("REJECT_IMAGE_QUALITY", null));
            }
            view = await send(HttpMethod.Get, Cover(place.Id), "support", null, null);
            check("place cover: a rejected photo never replaces the cover", view.Body.GetProperty("pending").GetProperty("state").GetString() == "not-approved"
                && view.Body.GetProperty("cover").GetProperty("source").GetString() == "upload" && (await MemberCover(place.Id))!.Attribution == "Photo: Fictional Studio");

            // PR 871 review: reconsidering a rejected cover promotes it exactly as an approval does (D298: an independent Admin,
            // after a fresh screening pass); the uploader and the Admin who rejected it can't.
            Guid reconsidered;
            await using (var db = new SwoovrDbContext(options))
            {
                reconsidered = (await db.MediaItems.SingleAsync(i => i.Status == MediaStatus.Rejected && i.Purpose == PlacePhotoPolicy.Purpose)).Id;
                db.Set<MediaSafetyAcknowledgement>().Add(new MediaSafetyAcknowledgement { StaffAccountId = staffAdmin.Id, Version = PhotoReviewPolicy.NoticeVersion, AcknowledgedAt = DateTimeOffset.UtcNow });
                db.Set<MediaSafetyAcknowledgement>().Add(new MediaSafetyAcknowledgement { StaffAccountId = support.Id, Version = PhotoReviewPolicy.NoticeVersion, AcknowledgedAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync();
            }
            screening.Next = ScreeningVerdict.Passed;
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                var own = await db.MediaItems.SingleAsync(i => i.Id == reconsidered);
                check("place cover: the uploader can't reconsider their own rejected cover", own.AccountId == support.Id
                    && !await scope.ServiceProvider.GetRequiredService<MediaPipeline>().ReconsiderAsync(own, support.Id, "Own photo", DateTimeOffset.UtcNow, default));
            }
            check("place cover: the Admin who rejected it can't reconsider it", (await send(HttpMethod.Post, $"/api/admin/media/{reconsidered}/reconsider", "reviewer",
                new PhotoAppealResolution("approve", "Fictional second look"), null)).Status == HttpStatusCode.Forbidden);
            var studioCover = (await Rows(place.Id)).Single(r => r.IsCover);
            var reconsider = await send(HttpMethod.Post, $"/api/admin/media/{reconsidered}/reconsider", "admin", new PhotoAppealResolution("approve", "Fictional second look"), null);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: after the reconsideration commits, the replaced cover is removed and its object deleted", reconsider.Status == HttpStatusCode.OK
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == studioCover.MediaId) is { Status: MediaStatus.Removed, RemovedAt: not null, ObjectKey: null }
                    && !File.Exists(Path.Combine(folder, "photos", studioCover.MediaId.ToString("N"))));
            rows = await Rows(place.Id);
            view = await send(HttpMethod.Get, Cover(place.Id), "support", null, null);
            check("place cover: an independent Admin's reconsideration makes it the one cover", reconsider.Status == HttpStatusCode.OK
                && rows.Single(r => r.MediaId == reconsidered) is { State: PlacePhotoState.Active, IsCover: true } && rows.Count(r => r.IsCover) == 1
                && view.Body.GetProperty("cover").GetProperty("id").GetGuid() == rows.Single(r => r.MediaId == reconsidered).Id && view.Body.GetProperty("pending").ValueKind == JsonValueKind.Null);
            check("place cover: the cover it replaced is retired and members see the new one", rows.Count(r => r.State == PlacePhotoState.Replaced) >= 2
                && (await MemberCover(place.Id)) is { } shownNow && shownNow.Attribution != "Photo: Fictional Studio");
            var reconsideredRow = rows.Single(r => r.MediaId == reconsidered).Id.ToString();
            await using (var db = new SwoovrDbContext(options))
                check("place cover: a reconsidered cover is passed and audited as approved", await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == reconsidered) is { Status: MediaStatus.Passed, RemovedAt: null }
                    && await db.AuditEntries.AnyAsync(a => a.Action == "swoovr-place.cover-approved" && a.TargetId == place.Id.ToString() && a.Detail == reconsideredRow));

            // Overlapping uploads leave exactly one waiting; a withdrawn one is never promoted.
            var racing = await Task.WhenAll(send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(740, 540))),
                send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(760, 560))));
            rows = await Rows(place.Id);
            check("place cover: overlapping uploads leave exactly one waiting", racing.All(r => r.Status == HttpStatusCode.Accepted) && rows.Count(r => r.State == PlacePhotoState.Pending) == 1);
            await Screen(ScreeningVerdict.Passed);
            rows = await Rows(place.Id);
            check("place cover: after screening there is still exactly one cover", rows.Count(r => r.IsCover) == 1 && rows.Count(r => r.State == PlacePhotoState.Active) == 1);

            // PR 884/874/877/885 review: an approved cover a reviewer takes down stops showing to members at once; an independent
            // Admin's reconsideration restores it as the cover without deleting anything; a replaced one is refused and kept.
            var current = (await Rows(place.Id)).Single(r => r.IsCover);
            var shownLink = (await MemberCover(place.Id))!.Link;
            string Object(Guid media) => Path.Combine(folder, "photos", media.ToString("N"));
            var takenDown = await send(HttpMethod.Post, $"/api/admin/media/{current.MediaId}/decision", "reviewer", new MediaDecision("reject", null, "REJECT_IMAGE_QUALITY"), null);
            check("place cover: a reviewer can take down the approved cover", takenDown.Status == HttpStatusCode.OK);
            check("place cover: a taken-down cover is hidden from members (card and image link)", await MemberCover(place.Id) is null
                && (await host.Http.GetAsync("/api/media/" + shownLink["api/media/".Length..])).StatusCode != HttpStatusCode.OK);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: a taken-down cover keeps its object for reconsideration", await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId) is { Status: MediaStatus.Rejected, RemovedAt: null, ObjectKey: not null }
                    && File.Exists(Object(current.MediaId)));
            var restore = await send(HttpMethod.Post, $"/api/admin/media/{current.MediaId}/reconsider", "admin", new PhotoAppealResolution("approve", "Fictional second look"), null);
            rows = await Rows(place.Id);
            check("place cover: reconsidering the taken-down cover restores it as the one cover", restore.Status == HttpStatusCode.OK
                && rows.Single(r => r.Id == current.Id) is { State: PlacePhotoState.Active, IsCover: true, RemovedAt: null } && rows.Count(r => r.IsCover) == 1);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: the restored cover is shown to members again, its object kept and audited as restored", await MemberCover(place.Id) is { } back
                    && (await host.Http.GetAsync("/api/media/" + back.Link["api/media/".Length..])).StatusCode == HttpStatusCode.OK
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId) is { Status: MediaStatus.Passed, RemovedAt: null, ObjectKey: not null }
                    && File.Exists(Object(current.MediaId))
                    && await db.AuditEntries.AnyAsync(a => a.Action == "swoovr-place.cover-restored" && a.TargetId == place.Id.ToString() && a.Detail == current.Id.ToString()));

            // The current cover back in photo review (escalated for a second look): approving it restores it, deleting nothing.
            await using (var db = new SwoovrDbContext(options))
                await db.MediaItems.Where(i => i.Id == current.MediaId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Uncertain));
            check("place cover: a cover in review is hidden from members", await MemberCover(place.Id) is null);
            var approved = await send(HttpMethod.Post, $"/api/admin/media/{current.MediaId}/decision", "reviewer", new MediaDecision("approve", null, "APPROVED_STANDARD"), null);
            rows = await Rows(place.Id);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: approving the cover in review restores it and deletes nothing", approved.Status == HttpStatusCode.OK
                    && rows.Single(r => r.Id == current.Id) is { State: PlacePhotoState.Active, IsCover: true } && rows.Count(r => r.IsCover) == 1
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId) is { Status: MediaStatus.Passed, RemovedAt: null, ObjectKey: not null }
                    && File.Exists(Object(current.MediaId)) && await MemberCover(place.Id) is not null);

            // Taken down, then replaced by a newer approved cover: reconsidering the old one is refused and its object is kept.
            await send(HttpMethod.Post, $"/api/admin/media/{current.MediaId}/decision", "reviewer", new MediaDecision("reject", null, "REJECT_IMAGE_QUALITY"), null);
            await send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(770, 570), "Newer", "Photo: Fictional Newer"));
            await Screen(ScreeningVerdict.Passed);
            rows = await Rows(place.Id);
            check("place cover: a newer approved cover replaces the taken-down one", rows.Single(r => r.Id == current.Id).State == PlacePhotoState.Replaced
                && (await MemberCover(place.Id))!.Attribution == "Photo: Fictional Newer");
            var refused = await send(HttpMethod.Post, $"/api/admin/media/{current.MediaId}/reconsider", "admin", new PhotoAppealResolution("approve", "Fictional second look"), null);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: reconsidering a replaced cover is refused and keeps its object", refused.Status != HttpStatusCode.OK
                    && (await Rows(place.Id)).Single(r => r.Id == current.Id) is { State: PlacePhotoState.Replaced, IsCover: false }
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId) is { Status: MediaStatus.Rejected, ObjectKey: not null }
                    && File.Exists(Object(current.MediaId)) && (await MemberCover(place.Id))!.Attribution == "Photo: Fictional Newer");
            // Even were its media not marked removed, the replaced photo is refused by its place state: nothing is staged or deleted.
            DateTimeOffset? retiredAt;
            await using (var db = new SwoovrDbContext(options))
            {
                retiredAt = (await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId)).RemovedAt;
                await db.MediaItems.Where(i => i.Id == current.MediaId).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, (DateTimeOffset?)null));
            }
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                var replacedMedia = await db.MediaItems.SingleAsync(i => i.Id == current.MediaId);
                var decisions = await db.Set<MediaDecisionRecord>().CountAsync(d => d.MediaId == current.MediaId);
                check("place cover: the pipeline refuses to reconsider a replaced cover by its place state", !await scope.ServiceProvider.GetRequiredService<MediaPipeline>().ReconsiderAsync(replacedMedia, staffAdmin.Id, "Fictional", DateTimeOffset.UtcNow, default)
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == current.MediaId) is { Status: MediaStatus.Rejected, RemovedAt: null, ObjectKey: not null }
                    && await db.Set<MediaDecisionRecord>().CountAsync(d => d.MediaId == current.MediaId) == decisions && File.Exists(Object(current.MediaId))
                    && (await Rows(place.Id)).Single(r => r.Id == current.Id).State == PlacePhotoState.Replaced);
            }
            await using (var db = new SwoovrDbContext(options))
                await db.MediaItems.Where(i => i.Id == current.MediaId).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, retiredAt));

            // PR 871 review: a reconsideration inside a caller's transaction (as an appeal runs it) deletes no object before that
            // transaction commits. Rolled back: the previous cover and its object are untouched. Committed: the previous cover is
            // marked removed at once and the media worker's deferred sweep then deletes its object.
            await send(HttpMethod.Put, Cover(bare.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(610, 410), "Old", "Photo: Fictional Old"));
            await Screen(ScreeningVerdict.Passed);
            var oldCover = (await Rows(bare.Id)).Single(r => r.IsCover);
            await send(HttpMethod.Put, Cover(bare.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(620, 420)));
            await Screen(ScreeningVerdict.Uncertain);
            var waitingCover = (await Rows(bare.Id)).Single(r => r.State == PlacePhotoState.Pending);
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                await scope.ServiceProvider.GetRequiredService<MediaPipeline>().RejectAsync(await db.MediaItems.SingleAsync(i => i.Id == waitingCover.MediaId), reviewer.Id, null,
                    DateTimeOffset.UtcNow, default, new MediaReviewMetadata("REJECT_IMAGE_QUALITY", null));
            }
            screening.Next = ScreeningVerdict.Passed;
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                await using var outer = await db.Database.BeginTransactionAsync();
                var promotedInside = await scope.ServiceProvider.GetRequiredService<MediaPipeline>().ReconsiderAsync(await db.MediaItems.SingleAsync(i => i.Id == waitingCover.MediaId),
                    staffAdmin.Id, "Fictional second look", DateTimeOffset.UtcNow, default, notifyOutcome: false);
                var keptInside = File.Exists(Object(oldCover.MediaId));
                await outer.RollbackAsync();
                check("place cover: inside a caller's transaction the previous cover's object isn't deleted before commit", promotedInside && keptInside);
            }
            await using (var db = new SwoovrDbContext(options))
                check("place cover: rolled back, the previous cover and its object are untouched", (await Rows(bare.Id)).Single(r => r.Id == oldCover.Id) is { State: PlacePhotoState.Active, IsCover: true }
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == oldCover.MediaId) is { Status: MediaStatus.Passed, RemovedAt: null, ObjectKey: not null }
                    && File.Exists(Object(oldCover.MediaId)) && (await MemberCover(bare.Id))!.Attribution == "Photo: Fictional Old"
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == waitingCover.MediaId) is { Status: MediaStatus.Rejected });
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
                await using var outer = await db.Database.BeginTransactionAsync();
                var promoted = await scope.ServiceProvider.GetRequiredService<MediaPipeline>().ReconsiderAsync(await db.MediaItems.SingleAsync(i => i.Id == waitingCover.MediaId),
                    staffAdmin.Id, "Fictional second look", DateTimeOffset.UtcNow, default, notifyOutcome: false);
                await outer.CommitAsync();
                check("place cover: committed, the reconsidered photo is the cover and the previous one is hidden at once", promoted
                    && (await Rows(bare.Id)).Single(r => r.Id == waitingCover.Id) is { State: PlacePhotoState.Active, IsCover: true }
                    && (await Rows(bare.Id)).Single(r => r.Id == oldCover.Id).State == PlacePhotoState.Replaced
                    && await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == oldCover.MediaId) is { RemovedAt: not null } && (await MemberCover(bare.Id))!.Attribution != "Photo: Fictional Old");
            }
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<MediaPipeline>().SweepAsync(DateTimeOffset.UtcNow, default, deferredOnly: true);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: the deferred sweep then deletes the previous cover's object", await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == oldCover.MediaId) is { Status: MediaStatus.Removed, ObjectKey: null }
                    && !File.Exists(Object(oldCover.MediaId)));

            // Removal.
            var removed = await send(HttpMethod.Delete, Cover(place.Id), "support", null, null);
            rows = await Rows(place.Id);
            check("place cover: removing leaves no cover, nothing waiting and the member card falls back", removed.Status == HttpStatusCode.OK && removed.Body.GetProperty("cover").ValueKind == JsonValueKind.Null
                && removed.Body.GetProperty("pending").ValueKind == JsonValueKind.Null && !rows.Any(r => r.IsCover || r.State is PlacePhotoState.Active or PlacePhotoState.Pending) && await MemberCover(place.Id) is null);
            check("place cover: removing twice is harmless", (await send(HttpMethod.Delete, Cover(place.Id), "support", null, null)).Status == HttpStatusCode.OK);

            // PR 884 review: a cover belongs to the place. Deleting the account of the staff member who added it (D170's media
            // step) leaves it on the place card and served.
            await send(HttpMethod.Put, Cover(place.Id), "support", null, Upload(MediaChecks.SyntheticJpeg(780, 580), "Kept", "Photo: Fictional Keeper"));
            await Screen(ScreeningVerdict.Passed);
            var kept = (await Rows(place.Id)).Single(r => r.IsCover);
            await using (var db = new SwoovrDbContext(options))
            {
                await MediaPipeline.RemoveAllAsync(db, support.Id, DateTimeOffset.UtcNow, default);
                check("place cover: deleting the uploader's media leaves the cover", await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == kept.MediaId) is { Status: MediaStatus.Passed, RemovedAt: null }
                    && await MemberCover(place.Id) is { Attribution: "Photo: Fictional Keeper" } keptCover
                    && (await host.Http.GetAsync("/api/media/" + keptCover.Link["api/media/".Length..])).StatusCode == HttpStatusCode.OK);
            }
            // PR 884 review: removing while the media store isn't configured still records the removal on the media, and the
            // sweep deletes the object once a store is back.
            await using (var storeless = await Host.StartAsync(connection, folder, keycloak, principals, screening, photos, rehost: true, store: false))
            {
                var offline = await Sender(storeless)(HttpMethod.Delete, Cover(place.Id), "support", null, null);
                await using var db = new SwoovrDbContext(options);
                var media = await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == kept.MediaId);
                check("place cover: removing without a store saves the removal on the media too", offline.Status == HttpStatusCode.OK && media.RemovedAt is not null && media.ObjectKey is not null
                    && (await Rows(place.Id)).Single(r => r.Id == kept.Id).State == PlacePhotoState.Removed && await MemberCover(place.Id) is null);
            }
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<MediaPipeline>().SweepAsync(DateTimeOffset.UtcNow, default, deferredOnly: true);
            await using (var db = new SwoovrDbContext(options))
                check("place cover: the sweep then deletes the removed cover's object", await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == kept.MediaId) is { Status: MediaStatus.Removed, ObjectKey: null }
                    && !File.Exists(Path.Combine(folder, "photos", kept.MediaId.ToString("N"))));

            await using (var db = new SwoovrDbContext(options))
            {
                check("place cover: changes are audited with ids and the source only", await db.AuditEntries.AnyAsync(a => a.Action == "swoovr-place.cover-added" && a.TargetId == place.Id.ToString() && a.Detail!.StartsWith("source=google"))
                    && await db.AuditEntries.AnyAsync(a => a.Action == "swoovr-place.cover-approved") && await db.AuditEntries.AnyAsync(a => a.Action == "swoovr-place.cover-removed" && a.ActorAccountId == support.Id));
                check("place cover: no place photo is ever on a profile, in an album or a chat", !await db.MediaPlacements.AnyAsync() && !await db.PhotoAlbumItems.AnyAsync()
                    && await db.MediaItems.AllAsync(i => i.Purpose == PlacePhotoPolicy.Purpose && i.ConversationId == null && i.AlbumId == null));
                // No Google photo name, media address or key anywhere in the database.
                await using var dump = new NpgsqlConnection(connection); await dump.OpenAsync();
                var leaks = new List<string>();
                await using (var tables = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'", dump))
                await using (var reader = await tables.ExecuteReaderAsync()) while (await reader.ReadAsync()) leaks.Add(reader.GetString(0));
                var found = new List<string>();
                foreach (var table in leaks)
                {
                    await using var probe = new NpgsqlCommand($"SELECT count(*) FROM \"{table}\" t WHERE t::text LIKE '%{PhotoRef}%' OR t::text LIKE '%googleusercontent%' OR t::text LIKE '%{PlaceId}/photos%' OR t::text LIKE '%{FakePhotos.KeyMarker}%'", dump);
                    if ((long)(await probe.ExecuteScalarAsync())! > 0) found.Add(table);
                }
                check("place cover: the database holds no Google photo name, media address or key (" + string.Join(",", found) + ")", found.Count == 0);
            }
        }
    }

    static Func<HttpMethod, string, string?, object?, HttpContent?, Task<(HttpStatusCode Status, JsonElement Body, string Raw)>> Sender(Host host) => async (method, path, who, body, content) =>
    {
        using var response = await host.Raw(method, path, who, content ?? (body is null ? null : JsonContent.Create(body)));
        var raw = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, raw.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
    };

    sealed class Host : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }

        public async Task<HttpResponseMessage> Raw(HttpMethod method, string path, string? who, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            if (who is not null) request.Headers.Add("X-Cover-Check-User", who);
            return await Http.SendAsync(request);
        }

        public static async Task<Host> StartAsync(string connection, string folder, KeycloakOptions keycloak, IReadOnlyDictionary<string, ClaimsPrincipal> principals, IMediaScreening screening,
            FakePhotos photos, bool rehost, bool store = true)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Swoovr"] = connection, ["Staff:LocalPasswords"] = "true", ["Phone:Required"] = "false",
                ["Founders:Secrets:1"] = Convert.ToHexString(Enumerable.Repeat((byte)43, 32).ToArray()),
                ["Media:Store"] = store ? "local" : "none", ["Media:Local:Path"] = folder, ["Media:Screening:Worker"] = "false",
                ["Places:Photos:GoogleRehostAllowed"] = rehost ? "true" : "false",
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
            // Mocked Google provider: one place with two photos, and its media.
            builder.Services.AddSingleton<IPlaceDetailsProvider>(photos);
            builder.Services.AddSingleton<IPlacePhotoProvider>(photos);
            builder.Services.AddSingleton(principals);
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>(Scheme, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<MemberMutationAuthority>();
            app.UseMiddleware<MfaPrivilegedMiddleware>();
            Swoovr.Api.Places.SwoovrPlaceEndpoints.Map(app);
            MediaEndpoints.Map(app);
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
            Task.FromResult(Request.Headers["X-Cover-Check-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }

    /// <summary>Mocked Google place details and photo media (no outbound request).</summary>
    sealed class FakePhotos : IPlaceDetailsProvider, IPlacePhotoProvider
    {
        public const string KeyMarker = "fictional-maps-key-cover-checks";
        public byte[] Bytes { get; } = MediaChecks.SyntheticJpeg(900, 600);
        public bool Expired { get; set; }
        public List<string> Names { get; } = [];
        public List<int> Sides { get; } = [];
        public PlaceLookupStatus? Unavailable => null;
        public Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken) => Task.FromResult(new PlaceLookup(PlaceLookupStatus.Found,
            new ProviderPlace(PlaceId, "Fictional Cover Café", "cafe", ["cafe"], "1 Fictional Lane, Adelaide SA 5000, Australia", [], null, -34.9, 138.6, null, null, null, null,
                "OPERATIONAL", null, null, 630,
                [new ProviderPlacePhoto($"places/{PlaceId}/photos/{PhotoRef}1", 1200, 800, [new ProviderPhotoAuthor("Fictional Photographer", "https://maps.google.com/maps/contrib/1")]),
                 new ProviderPlacePhoto($"places/{PlaceId}/photos/{PhotoRef}2", 1200, 800, [new ProviderPhotoAuthor("Second Fictional Photographer", null)])])));
        // D530's re-run check (merged with the chain, 3 December 2026): the same fictional place by its ID.
        public Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken) => LookupAsync(new Uri("https://maps.app.goo.gl/x"), cancellationToken);
        public Task<PlacePhotoMedia> MediaAsync(string photoName, int maxSide, CancellationToken cancellationToken)
        {
            Names.Add(photoName); Sides.Add(maxSide);
            return Task.FromResult(Expired ? new PlacePhotoMedia(PlaceLookupStatus.NotFound) : new PlacePhotoMedia(PlaceLookupStatus.Found, Bytes, "image/jpeg"));
        }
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
