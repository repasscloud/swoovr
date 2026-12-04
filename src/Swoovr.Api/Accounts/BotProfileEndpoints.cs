using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Media;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Accounts;

/// <summary>
/// Issue 763 (D505, DEFAULT): Admin → Bots → Profile. An official bot's headline, short bio, description, languages and
/// capabilities, and its one profile photo. The same gate as every bot route (<see cref="BotEndpoints.GateAsync"/>: Admin, a
/// recent sign-in for a change, MFA through <see cref="MfaPrivilegedMiddleware"/>, no conflict of interest). Saves are
/// optimistic: each names the revision it read and loses to a newer save (409 revision-conflict). The photo goes through the
/// member photo pipeline (malware scan, re-encoding, screening, review), uploaded on the bot account's behalf, and members see
/// it only once it passes. Audits carry ids and machine values only, never the text.
/// </summary>
public static class BotProfileEndpoints
{
    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin/bots").RequireAuthorization();
        admin.MapGet("/{id:guid}/profile", ReadAsync);
        admin.MapPut("/{id:guid}/profile", SaveAsync);
        admin.MapPut("/{id:guid}/photo", async (Guid id, HttpRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            if (!request.HasFormContentType) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Send the photo as a file.");
            if (request.ContentLength > MediaPolicy.MaxUploadBytes + 64 * 1024)
                return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            IFormCollection form;
            try { form = await request.ReadFormAsync(token); }
            catch (Exception exception) when (exception is InvalidDataException or IOException or BadHttpRequestException)
            { return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "That upload couldn't be read."); }
            if (form.Files.GetFile("file") is not { Length: > 0 } file) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.PhotoInvalid, "Choose a photo.");
            if (file.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, token);
            return await SetPhotoAsync(id, buffer.ToArray(), user, accounts, clock, token);
        }).DisableAntiforgery();
        admin.MapDelete("/{id:guid}/photo", RemovePhotoAsync);
    }

    public static async Task<IResult> ReadAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (_, denied) = await BotEndpoints.GateAsync(user, accounts, id, false, clock, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        return await BotAsync(db, id, token) is { } bot ? Results.Ok(await ViewAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), bot.Account, bot.Profile, clock.GetUtcNow(), token))
            : NotABot();
    }

    /// <summary>Replaces the details whole when ExpectedRevision is still current; blank text clears a field.</summary>
    public static async Task<IResult> SaveAsync(Guid id, BotProfileDetailsRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        if (await BotAsync(db, id, token) is not { } bot) return NotABot();
        switch (BotProfileDetailsPolicy.Check(request.Headline, request.ShortBio, request.Description, request.Languages, request.Capabilities))
        {
            case BotProfileDetailsError.None: break;
            case BotProfileDetailsError.UnknownLanguage: return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownLanguage, "Choose only the listed languages.");
            case BotProfileDetailsError.UnknownCapability or BotProfileDetailsError.TooMany:
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownCapability, "Choose only the listed capabilities.");
            default:
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile,
                    $"Write a headline of up to {BotProfileDetailsPolicy.HeadlineMax} characters, a short bio of up to {BotProfileDetailsPolicy.ShortBioMax} and a description of up to {BotProfileDetailsPolicy.DescriptionMax:N0}, as plain text.");
        }
        var (headline, bio, description) = (BotProfileDetailsPolicy.Clean(request.Headline), BotProfileDetailsPolicy.Clean(request.ShortBio), BotProfileDetailsPolicy.Clean(request.Description));
        var languages = BotProfileDetailsPolicy.Ordered(request.Languages, BotProfileDetailsPolicy.Languages);
        var capabilities = BotProfileDetailsPolicy.Ordered(request.Capabilities, BotProfileDetailsPolicy.Capabilities);
        var (now, actor) = (clock.GetUtcNow(), current!.Account!.Id);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (request.ExpectedRevision == 0)
        {
            db.BotProfileDetails.Add(new BotProfileDetails
            {
                AccountId = id, Headline = headline, ShortBio = bio, Description = description, Languages = languages, Capabilities = capabilities,
                Revision = 1, UpdatedAt = now, UpdatedBy = actor,
            });
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { return RevisionConflict(); }
        }
        else
        {
            var changed = await db.BotProfileDetails.Where(d => d.AccountId == id && d.Revision == request.ExpectedRevision).ExecuteUpdateAsync(u => u
                .SetProperty(d => d.Headline, headline).SetProperty(d => d.ShortBio, bio).SetProperty(d => d.Description, description)
                .SetProperty(d => d.Languages, languages).SetProperty(d => d.Capabilities, capabilities)
                .SetProperty(d => d.Revision, d => d.Revision + 1).SetProperty(d => d.UpdatedAt, now).SetProperty(d => d.UpdatedBy, actor), token);
            if (changed != 1) return RevisionConflict();
        }
        Audit.Record(db, now, actor, "account", "bot.profile-updated", "account", id.ToString(), $"revision:{request.ExpectedRevision + 1}");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        // PR 781 review: a profile version of what members now see, so a reported headline, bio or description stays recoverable.
        await Profiles.ProfilePrivacy.CaptureAsync(db, id, now, ProfileChangeOrigin.Staff, token);
        db.ChangeTracker.Clear();
        return Results.Ok(await ViewAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), bot.Account, bot.Profile, now, token));
    }

    /// <summary>
    /// Sets (or replaces) the bot's one photo. Any earlier upload still being checked is withdrawn first; the approved photo stays
    /// until the new one passes, then the pipeline retires it in the same save (MediaPipeline.PassCoreAsync), so members never see
    /// both or neither. Only for a bot profile without sign-in: a member an Admin marked as a bot manages their own photos.
    /// </summary>
    public static async Task<IResult> SetPhotoAsync(Guid id, byte[] upload, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        if (await BotAsync(db, id, token) is not { } bot) return NotABot();
        if (!BotProfiles.WithoutSignIn(bot.Account)) return SignsIn();
        var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
        if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
        if (upload.Length > MediaPolicy.MaxUploadBytes) return Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.PhotoTooBig, "Photos can be up to 10 MB.");
        var actor = current!.Account!.Id;
        // PR 781 review: under the account and media leases, so overlapping uploads are serialised with each other and with
        // screening, and an earlier upload still being checked is withdrawn only once the new one has been accepted (a refused
        // upload leaves it alone). The pipeline's removal takes the same media lease again on this session (re-entrant).
        await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, id, token);
        if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == id && a.Status == AccountStatus.Active, token)) return NotABot();
        await using var media = await AccountLifecycleLease.AcquireMediaAsync(db, id, token);
        var now = clock.GetUtcNow();
        var approved = await Library(db, id).Where(i => i.Status == MediaStatus.Passed).OrderByDescending(i => i.CreatedAt).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(token);
        var (item, error) = await pipeline.UploadAsync(id, upload, approved, now, token, deferScreening: true);
        if (error != MediaUploadError.None) return MediaEndpoints.UploadProblem(error);
        foreach (var waiting in await Library(db, id).Where(i => i.Id != item!.Id && (i.Status == MediaStatus.Pending || i.Status == MediaStatus.Uncertain)).ToListAsync(token))
            await pipeline.RemoveAsync(waiting, actor, now, token);
        Audit.Record(db, now, actor, "account", "bot.photo-set", "account", id.ToString(), item!.Id.ToString());
        await db.SaveChangesAsync(token);
        // Screening starts only after the older upload is withdrawn, so the new photo can never be retired by it.
        pipeline.ScheduleScreening(item.Id);
        db.ChangeTracker.Clear();
        return Results.Accepted($"/api/admin/bots/{id}/profile", await ViewAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), bot.Account, bot.Profile, now, token));
    }

    /// <summary>Removes the bot's photo, and any photo still being checked; members then see the bird tile.</summary>
    public static async Task<IResult> RemovePhotoAsync(Guid id, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        if (await BotAsync(db, id, token) is not { } bot) return NotABot();
        if (!BotProfiles.WithoutSignIn(bot.Account)) return SignsIn();
        var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
        if (!pipeline.Available) return Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.MediaUnavailable, "Photos aren't available right now.");
        var (now, actor) = (clock.GetUtcNow(), current!.Account!.Id);
        var items = await Library(db, id).ToListAsync(token);
        foreach (var item in items) await pipeline.RemoveAsync(item, actor, now, token);
        if (items.Count > 0)
        {
            Audit.Record(db, now, actor, "account", "bot.photo-removed", "account", id.ToString(), string.Join(",", items.Select(i => i.Id)));
            await db.SaveChangesAsync(token);
            await Profiles.ProfilePrivacy.CaptureAsync(db, id, now, ProfileChangeOrigin.Staff, token);
        }
        db.ChangeTracker.Clear();
        return Results.Ok(await ViewAsync(db, accounts.Services.GetRequiredService<MediaLinks>(), bot.Account, bot.Profile, now, token));
    }

    /// <summary>The bot's profile photos that are still there: never chat, album, evidence or verification images.</summary>
    private static IQueryable<MediaItem> Library(SwoovrDbContext db, Guid id) =>
        db.MediaItems.Where(i => i.AccountId == id && i.Purpose == null && i.AlbumId == null && !i.AlbumOnly && i.RemovedAt == null && i.Status != MediaStatus.Removed);

    private static async Task<(Account Account, MemberProfile Profile)?> BotAsync(SwoovrDbContext db, Guid id, CancellationToken token)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Realm == AccountRealm.Members && a.Status != AccountStatus.Deleted, token);
        var profile = account is null ? null : await db.MemberProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == id && p.Bot, token);
        return account is null || profile is null ? null : (account, profile);
    }

    /// <summary>The Admin view: the details, the approved photo (a member link, shown through Admin's media proxy) and a newer one still being checked or refused.</summary>
    public static async Task<BotProfileDetailsView> ViewAsync(SwoovrDbContext db, MediaLinks links, Account account, MemberProfile profile, DateTimeOffset now, CancellationToken token)
    {
        var details = await db.BotProfileDetails.AsNoTracking().SingleOrDefaultAsync(d => d.AccountId == account.Id, token);
        var items = await Library(db, account.Id).AsNoTracking().OrderByDescending(i => i.CreatedAt).ToListAsync(token);
        var approved = items.FirstOrDefault(i => i.Status == MediaStatus.Passed);
        var newer = items.FirstOrDefault() is { } latest && latest != approved ? latest : null;
        BotPhotoView? Photo(MediaItem? i) => i is null ? null
            : new(i.Id, MediaPolicy.MemberState(i.Status), i.Status == MediaStatus.Passed ? links.For(i.Id, "member", now) : null, i.CreatedAt);
        return new BotProfileDetailsView(account.Id, profile.DisplayName, details?.Headline, details?.ShortBio, details?.Description, details?.Languages ?? [],
            details?.Capabilities ?? [], details?.Revision ?? 0, !BotProfiles.WithoutSignIn(account), Photo(approved), Photo(newer));
    }

    /// <summary>The public block on a bot's profile (null for a person): only what an Admin wrote, in the closed lists' order.</summary>
    public static async Task<PersonBotView?> PublicAsync(SwoovrDbContext db, MemberProfile profile, CancellationToken token)
    {
        if (!profile.Bot) return null;
        var details = await db.BotProfileDetails.AsNoTracking().SingleOrDefaultAsync(d => d.AccountId == profile.AccountId, token);
        return new PersonBotView(details?.Headline, details?.ShortBio, details?.Description,
            BotProfileDetailsPolicy.Ordered(details?.Languages, BotProfileDetailsPolicy.Languages), BotProfileDetailsPolicy.Ordered(details?.Capabilities, BotProfileDetailsPolicy.Capabilities));
    }

    /// <summary>
    /// Issue 763: a bot's profile as members see it: its details block, and none of the human-only facts (age, distance, gender,
    /// orientation, pronouns, verification dates, online status, trips, the text picture, published details, shared interests,
    /// looking-for chips) whatever the stored records say. Only the bot badge.
    /// </summary>
    public static PersonProfile AsBot(PersonProfile person, PersonBotView bot)
    {
        static PhotoView? Plain(PhotoView? photo) => photo is null ? null : photo with { PhotoVerifiedAt = null, PhotoVerifiedAge = null };
        return person with
        {
            Bot = bot, About = null, Age = null, Gender = null, Pronouns = null, Distance = null, PictureText = null, Online = false, Travel = null, Available = null, Updated = null, Active = null, // D542, D544: no freshness or activity band on a bot
            Photo = Plain(person.Photo), Badges = person.Badges.Where(b => b.Badge == "bot").ToList(),
            Modes = person.Modes.Select(m => m with
            {
                About = null, Intentions = [], Orientation = null, Details = null, SharedInterests = null, MainPhoto = Plain(m.MainPhoto), Voice = null,
                Photos = m.Photos?.Select(p => p with { PhotoVerifiedAt = null, PhotoVerifiedAge = null }).ToList(),
            }).ToList(),
        };
    }

    private static IResult NotABot() => Problem(StatusCodes.Status404NotFound, ProblemCodes.NotABot, "That account isn't an official bot.");
    private static IResult SignsIn() => Problem(StatusCodes.Status409Conflict, ProblemCodes.BotSignsIn, "This bot signs in and manages its own photos.");
    private static IResult RevisionConflict() => Problem(StatusCodes.Status409Conflict, ProblemCodes.RevisionConflict, "Someone saved this bot's profile since you opened it. Reload and try again.");
}
