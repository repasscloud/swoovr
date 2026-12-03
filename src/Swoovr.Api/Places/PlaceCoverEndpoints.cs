using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Places;

/// <summary>
/// D532 (issue 828): a place's cover photo, for Support and Admin (members never reach these routes and never cause a provider
/// call). Every photo, uploaded or imported from a Google Maps preview, goes through the existing media pipeline (malware scan,
/// decoding and size checks, re-encoding without EXIF/GPS, screening, staff review when flagged) into the private media store
/// (R2) under purpose place-cover; it becomes the cover only once it passes, and the previous cover is retired in the same save.
/// A Google photo is fetched server-side and kept only where Places:Photos:GoogleRehostAllowed is true (DEFAULT false: the
/// import answers 409 google-photo-import-off and only authorised uploads work). No Google photo name or address is stored.
/// Audits carry ids and the source only.
/// Partner extension (#826/#827): the add/remove methods take the place and the acting account and hold no staff policy of
/// their own; a partner route will call them after its organisation-scoped ownership check, never with staff privileges.
/// </summary>
public static class PlaceCoverEndpoints
{
    public const string UploadSource = "upload", GoogleSource = "google";

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin/swoovr-places").RequireAuthorization();
        admin.MapGet("/{id:guid}/cover", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (_, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (!await db.SwoovrPlaces.AnyAsync(p => p.Id == id, token)) return Results.NotFound();
            return Results.Ok(await ViewAsync(db, accounts.Services, id, clock.GetUtcNow(), token));
        });
        // An authorised staff upload (multipart: file, alt, credit). DisableAntiforgery as every API upload: the API takes bearer tokens only.
        admin.MapPut("/{id:guid}/cover", async (Guid id, HttpRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            if (!request.HasFormContentType) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Send the photo as a file.");
            if (request.ContentLength > MediaPolicy.MaxUploadBytes + 64 * 1024)
                return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            IFormCollection form;
            try { form = await request.ReadFormAsync(token); }
            catch (Exception exception) when (exception is InvalidDataException or IOException or BadHttpRequestException)
            { return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That upload couldn't be read."); }
            if (form.Files.GetFile("file") is not { Length: > 0 } file) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Choose a photo.");
            if (file.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            var (alt, altOk) = PlacePhotoPolicy.Clean(form["alt"], PlacePhotoPolicy.AltMax);
            var (credit, creditOk) = PlacePhotoPolicy.Clean(form["credit"], PlacePhotoPolicy.CreditMax);
            if (!altOk || !creditOk) return TextProblem();
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, token);
            return await AddAsync(id, buffer.ToArray(), PlacePhotoSource.Upload, credit, alt, current!.Account!.Id, accounts, clock, token);
        }).DisableAntiforgery();
        // Imports a previewed Google photo: only where this deployment may keep Google photos.
        admin.MapPost("/{id:guid}/cover/google", async (Guid id, GooglePlacePhotoImport? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            PlacePhotoSettings settings, GooglePlacePhotoService photos, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            if (!await accounts.Db!.SwoovrPlaces.AnyAsync(p => p.Id == id, token)) return Results.NotFound();
            if (!settings.GoogleRehostAllowed) return GoogleImportOff();
            var (alt, altOk) = PlacePhotoPolicy.Clean(request?.AltText, PlacePhotoPolicy.AltMax);
            if (!altOk) return TextProblem();
            var actor = current!.Account!.Id;
            var (status, media, reference) = await photos.FetchAsync(request?.Token, GooglePlacePhotos.ImportSide, "staff:" + actor, token);
            if (status != PlaceLookupStatus.Found || media?.Data is not { } bytes) return PhotoProblem(status);
            // The bytes go straight into the pipeline (which keeps only its own re-encoded copy); the photo name and address are dropped here.
            return await AddAsync(id, bytes, PlacePhotoSource.Google, GooglePlacePhotos.CoverAttribution(reference!.Authors), alt, actor, accounts, clock, token);
        });
        admin.MapDelete("/{id:guid}/cover", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (!await db.SwoovrPlaces.AnyAsync(p => p.Id == id, token)) return Results.NotFound();
            await RemoveAsync(id, current!.Account!.Id, accounts.Services, clock.GetUtcNow(), token);
            db.ChangeTracker.Clear();
            return Results.Ok(await ViewAsync(db, accounts.Services, id, clock.GetUtcNow(), token));
        });
        // A previewed Google photo's bytes for Admin's own image route: a 320 px thumbnail or an 800 px larger preview. Never cached
        // (no-store) and never stored; one billed Place Photos call each, within the photo rate limits.
        admin.MapGet("/google-photos/{token}", async (string token, string? size, ClaimsPrincipal user, AccountResolver accounts, GooglePlacePhotoService photos,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "no-store";
            if (size is not (null or "thumb" or "large")) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, "Size is thumb or large.");
            var (status, media, _) = await photos.FetchAsync(token, size == "large" ? GooglePlacePhotos.PreviewSide : GooglePlacePhotos.ThumbSide,
                "staff:" + current!.Account!.Id, cancellationToken);
            if (status != PlaceLookupStatus.Found || media is not { Data: { } bytes, ContentType: { } type }) return PhotoProblem(status);
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(bytes, type);
        });
    }

    /// <summary>
    /// Adds a photo for a place through the media pipeline. It waits as Pending and becomes the cover when it passes
    /// (MediaPipeline.PlaceCoverPassedAsync); an earlier photo still waiting is withdrawn once this one is accepted, so a refused
    /// upload, a duplicate click or a retry never leaves two waiting and never touches the current cover.
    /// </summary>
    public static async Task<IResult> AddAsync(Guid placeId, byte[] upload, PlacePhotoSource source, string? credit, string? alt, Guid actor, AccountResolver accounts,
        TimeProvider clock, CancellationToken token)
    {
        var db = accounts.Db!;
        if (!await db.SwoovrPlaces.AnyAsync(p => p.Id == placeId, token)) return Results.NotFound();
        var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
        if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
        if (upload.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
        await using (var lease = await PlacePhotoLease.AcquireAsync(db, placeId, token))
        {
            var now = clock.GetUtcNow();
            var (item, error) = await pipeline.UploadAsync(actor, upload, null, now, token, deferScreening: true, purpose: PlacePhotoPolicy.Purpose);
            if (error != MediaUploadError.None) return MediaEndpoints.UploadProblem(error);
            var photo = new SwoovrPlacePhoto
            {
                Id = Guid.NewGuid(), PlaceId = placeId, MediaId = item!.Id, Source = source, State = PlacePhotoState.Pending, Attribution = credit, AltText = alt,
                AddedBy = actor, AddedAt = now,
            };
            db.SwoovrPlacePhotos.Add(photo);
            var waiting = await db.SwoovrPlacePhotos.Where(p => p.PlaceId == placeId && p.State == PlacePhotoState.Pending && p.Id != photo.Id).ToListAsync(token);
            foreach (var earlier in waiting) (earlier.State, earlier.RemovedBy, earlier.RemovedAt) = (PlacePhotoState.Removed, actor, now);
            // PR 884 review: the withdrawn media is marked removed in the same save, so the sweep deletes its object even if
            // the immediate deletion below can't run.
            await MarkRemovedAsync(db, waiting.Select(p => p.MediaId).ToList(), now, token);
            Audit.Record(db, now, actor, "account", "swoovr-place.cover-added", "swoovr-place", placeId.ToString(), $"source={PlacePhotoPolicy.Wire(source)};photo={photo.Id}");
            await db.SaveChangesAsync(token);
            foreach (var earlier in waiting)
                if (await db.MediaItems.SingleOrDefaultAsync(i => i.Id == earlier.MediaId, token) is { } media) await pipeline.RemoveAsync(media, actor, now, token);
            // Screening starts only after the earlier upload is withdrawn, so it can never be promoted over this one.
            pipeline.ScheduleScreening(item.Id);
        }
        db.ChangeTracker.Clear();
        return Results.Accepted($"/api/admin/swoovr-places/{placeId}/cover", await ViewAsync(db, accounts.Services, placeId, clock.GetUtcNow(), token));
    }

    /// <summary>Removes the cover and any photo still waiting; members then see the place without a photo.</summary>
    public static async Task RemoveAsync(Guid placeId, Guid actor, IServiceProvider services, DateTimeOffset now, CancellationToken token)
    {
        var db = services.GetRequiredService<SwoovrDbContext>();
        var pipeline = services.GetRequiredService<MediaPipeline>();
        List<SwoovrPlacePhoto> gone;
        await using (var lease = await PlacePhotoLease.AcquireAsync(db, placeId, token))
        {
            gone = await db.SwoovrPlacePhotos.Where(p => p.PlaceId == placeId && (p.State == PlacePhotoState.Pending || p.State == PlacePhotoState.Active)).ToListAsync(token);
            if (gone.Count == 0) return;
            foreach (var photo in gone) (photo.State, photo.IsCover, photo.RemovedBy, photo.RemovedAt) = (PlacePhotoState.Removed, false, actor, now);
            // PR 884 review: the removal intent is saved with the photo state, whether or not the store is configured now; only the
            // physical deletion is left to the pipeline below or, failing that, the media sweep.
            await MarkRemovedAsync(db, gone.Select(p => p.MediaId).ToList(), now, token);
            Audit.Record(db, now, actor, "account", "swoovr-place.cover-removed", "swoovr-place", placeId.ToString(), string.Join(",", gone.Select(p => p.Id)));
            await db.SaveChangesAsync(token);
        }
        // The objects follow the usual media rules (deleted unless a hold or safety retention needs them; the sweep retries).
        if (pipeline.Available)
            foreach (var photo in gone)
                if (await db.MediaItems.SingleOrDefaultAsync(i => i.Id == photo.MediaId, token) is { } media) await pipeline.RemoveAsync(media, actor, now, token);
    }

    /// <summary>Hides the media at once (tracked, saved with the caller's changes); the pipeline or the sweep deletes the object.</summary>
    private static async Task MarkRemovedAsync(SwoovrDbContext db, IReadOnlyList<Guid> mediaIds, DateTimeOffset now, CancellationToken token)
    {
        if (mediaIds.Count == 0) return;
        foreach (var media in await db.MediaItems.Where(i => mediaIds.Contains(i.Id) && i.RemovedAt == null).ToListAsync(token)) media.RemovedAt = now;
    }

    /// <summary>The staff view: the approved cover (with a short-lived member link, shown through Admin's media proxy) and a newer photo waiting.</summary>
    public static async Task<SwoovrPlaceCoverView> ViewAsync(SwoovrDbContext db, IServiceProvider services, Guid placeId, DateTimeOffset now, CancellationToken token)
    {
        var rows = await (from p in db.SwoovrPlacePhotos.AsNoTracking()
                          join m in db.MediaItems.AsNoTracking() on p.MediaId equals m.Id
                          where p.PlaceId == placeId && (p.State == PlacePhotoState.Active || p.State == PlacePhotoState.Pending)
                          orderby p.AddedAt descending
                          select new { Photo = p, Media = m }).ToListAsync(token);
        var staff = rows.Select(r => r.Photo.AddedBy).Distinct().ToList();
        var names = await db.Accounts.AsNoTracking().Where(a => staff.Contains(a.Id)).ToDictionaryAsync(a => a.Id,
            a => string.Join(" ", new[] { a.RegisteredFirstName, a.RegisteredLastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : "Staff", token);
        var links = services.GetRequiredService<MediaLinks>();
        SwoovrPlacePhotoView View(SwoovrPlacePhoto p, MediaItem m) => new(p.Id, p.State == PlacePhotoState.Active && Shown(m) ? "approved" : MediaPolicy.MemberState(m.Status),
            PlacePhotoPolicy.Wire(p.Source), p.Attribution, p.AltText, p.State == PlacePhotoState.Active && Shown(m) ? links.For(m.Id, "member", now) : null, m.Width, m.Height,
            p.AddedAt, names.GetValueOrDefault(p.AddedBy));
        var cover = rows.FirstOrDefault(r => r.Photo.State == PlacePhotoState.Active && Shown(r.Media));
        var pending = rows.FirstOrDefault(r => r.Photo.State == PlacePhotoState.Pending);
        return new SwoovrPlaceCoverView(placeId, cover is null ? null : View(cover.Photo, cover.Media), pending is null ? null : View(pending.Photo, pending.Media),
            services.GetRequiredService<MediaPipeline>().Available, services.GetRequiredService<PlacePhotoSettings>().GoogleRehostAllowed);
    }

    /// <summary>The member card's cover: the Active photo whose image passed and is still there; null otherwise (the card shows the kind mark).</summary>
    public static async Task<SwoovrPlaceCover?> MemberCoverAsync(SwoovrDbContext db, MediaLinks links, Guid placeId, DateTimeOffset now, CancellationToken token)
    {
        var row = await (from p in db.SwoovrPlacePhotos.AsNoTracking()
                         join m in db.MediaItems.AsNoTracking() on p.MediaId equals m.Id
                         where p.PlaceId == placeId && p.State == PlacePhotoState.Active && p.IsCover && m.Status == MediaStatus.Passed && m.RemovedAt == null && m.ObjectKey != null
                         select new { p.AltText, p.Attribution, m.Id, m.Width, m.Height }).FirstOrDefaultAsync(token);
        return row is not null && links.For(row.Id, "member", now) is { } link ? new SwoovrPlaceCover(link, row.Width, row.Height, row.AltText, row.Attribution) : null;
    }

    private static bool Shown(MediaItem m) => m is { Status: MediaStatus.Passed, RemovedAt: null, ObjectKey: not null };

    private static IResult TextProblem() => Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
        $"Keep the description to {PlacePhotoPolicy.AltMax} and the credit to {PlacePhotoPolicy.CreditMax} characters, on one line.");

    public const string GoogleImportOffCode = "google-photo-import-off";
    public const string PhotoExpiredCode = "google-photo-expired";

    public static IResult GoogleImportOff() => Problem(StatusCodes.Status409Conflict, GoogleImportOffCode,
        "This server isn't set up to keep Google Maps photos. Upload a photo you're authorised to use instead.");

    /// <summary>A photo fetch that didn't work: expired (410), rate limit (429), quota or off (503), timeout (504), else 502.</summary>
    public static IResult PhotoProblem(PlaceLookupStatus status) => status switch
    {
        PlaceLookupStatus.NotFound or PlaceLookupStatus.InvalidUrl => Problem(StatusCodes.Status410Gone, PhotoExpiredCode, GooglePlacePhotoService.Message(PlaceLookupStatus.NotFound)),
        PlaceLookupStatus.RateLimited => Problem(StatusCodes.Status429TooManyRequests, "google-photo-rate-limited", GooglePlacePhotoService.Message(status)),
        PlaceLookupStatus.Quota => Problem(StatusCodes.Status503ServiceUnavailable, "google-photo-quota", GooglePlacePhotoService.Message(status)),
        PlaceLookupStatus.Disabled or PlaceLookupStatus.MissingKey => Problem(StatusCodes.Status503ServiceUnavailable, "google-photo-unavailable", GooglePlacePhotoService.Message(status)),
        PlaceLookupStatus.Timeout => Problem(StatusCodes.Status504GatewayTimeout, "google-photo-timeout", GooglePlacePhotoService.Message(status)),
        _ => Problem(StatusCodes.Status502BadGateway, "google-photo-upstream", GooglePlacePhotoService.Message(status)),
    };
}

/// <summary>
/// D532: serialises cover changes for one place (uploads, imports, removal and the pipeline's promotion) across API replicas with a
/// session advisory lock in its own namespace. Taken before the preservation barrier, after an account's media lease.
/// </summary>
public sealed class PlacePhotoLease : IAsyncDisposable
{
    public const int Namespace = 0x504C4345;
    private readonly SwoovrDbContext db;
    private readonly int key;
    private int disposed;
    private PlacePhotoLease(SwoovrDbContext db, int key) { this.db = db; this.key = key; }

    public static async Task<PlacePhotoLease> AcquireAsync(SwoovrDbContext db, Guid place, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        var lease = new PlacePhotoLease(db, AccountLifecycleLease.Key(place));
        try { await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({Namespace}, {lease.key})", token); return lease; }
        catch { await db.Database.CloseConnectionAsync(); throw; }
    }

    /// <summary>
    /// PR 871 review: inside a caller's transaction the place's lease is also held until that transaction ends (a transaction
    /// advisory lock, re-entrant with the session one), so no other cover change runs between this change and its commit.
    /// </summary>
    public static Task HoldUntilCommitAsync(SwoovrDbContext db, Guid place, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Namespace}, {AccountLifecycleLease.Key(place)})", token);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try
        {
            using var release = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({Namespace}, {key})", release.Token);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
