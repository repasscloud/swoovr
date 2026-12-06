using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Media;

/// <summary>
/// Q208 (D525, #449): a member's voice introduction. One clip of up to 30 seconds and 2 MB (m4a, mp3, webm or ogg), scanned
/// for malware and re-encoded by the pinned ffmpeg, then decided by staff in the photo review queue before anyone else can
/// hear it (208.2 A). It shows only in the modes the member picks, and others can report it. Free for every member (208.3 A)
/// and kept like profile photos (208.4 A).
/// Privacy Notice 0.26 (D540, from 3 December 2026) describes voice introductions. The feature is off unless `Profiles:Voice:Enabled`;
/// HostingPolicy refuses it outside local and UAT while an earlier notice is in force (Q219). While off, these routes
/// answer 404 and profiles carry no clip.
/// </summary>
public static class VoiceIntroEndpoints
{
    public const string Switch = "Profiles:Voice:Enabled";

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue(Switch, false);

    /// <summary>
    /// PR 870 review: the switch as seen from a context's application services (profile versions are captured from many places
    /// that only hold the context). No application services or configuration reads as off, like the switch's default.
    /// </summary>
    public static bool Enabled(SwoovrDbContext db) =>
        Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>(db).FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()
            ?.ApplicationServiceProvider?.GetService<IConfiguration>() is { } configuration && Enabled(configuration);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/me/voice").RequireAuthorization().AddEndpointFilter(async (context, next) =>
            Enabled(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()) ? await next(context)
                : Problem(StatusCodes.Status404NotFound, ProblemCodes.NotAvailable, "That isn't available."));
        api.MapGet("", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            return denied ?? Results.Ok(await OwnAsync(accounts, current!.Profile!.AccountId, clock.GetUtcNow(), cancellationToken));
        });
        api.MapPost("", async (HttpRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            // DEFAULT (D525): a restriction that names photo uploads stops new voice clips too (both are profile media).
            if (current!.Enforcement.NoPhotoUploads) return RestrictedProblem(current.Enforcement, "photos", "You can't add a voice introduction right now.");
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available || pipeline.Audio is not { Available: true }) return Unavailable();
            if (!request.HasFormContentType) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.VoiceInvalid, "Send the voice clip as a file.");
            if (request.ContentLength > VoiceIntroPolicy.MaxUploadBytes + 64 * 1024) return TooBig();
            var (db, me, now) = (accounts.Db!, current.Profile!.AccountId, clock.GetUtcNow());
            IFormCollection form;
            try { form = await request.ReadFormAsync(cancellationToken); }
            catch (Exception exception) when (exception is InvalidDataException or IOException or BadHttpRequestException)
            { return Problem(StatusCodes.Status400BadRequest, ProblemCodes.VoiceInvalid, "That upload couldn't be read."); }
            if (form.Files.GetFile("file") is not { } file) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.VoiceInvalid, "Choose a voice clip.");
            if (file.Length > VoiceIntroPolicy.MaxUploadBytes) return TooBig();
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, cancellationToken);
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, me, cancellationToken);
            if (!await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == me && a.Status == AccountStatus.Active, cancellationToken)) return Results.Forbid();
            await using var mediaLease = await AccountLifecycleLease.AcquireMediaAsync(db, me, cancellationToken);
            if (await db.MediaItems.CountAsync(i => i.AccountId == me && i.Purpose == VoiceIntroPolicy.Purpose && i.CreatedAt > now - TimeSpan.FromHours(1), cancellationToken) >= VoiceIntroPolicy.UploadsPerHour)
                return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.UploadLimit, "You've recorded a lot of clips in the last hour. Try again later.");
            var live = await db.MediaItems.Where(i => i.AccountId == me && i.Purpose == VoiceIntroPolicy.Purpose && i.RemovedAt == null && i.Status != MediaStatus.Removed)
                .OrderByDescending(i => i.CreatedAt).ToListAsync(cancellationToken);
            var shown = live.FirstOrDefault(i => i.Status == MediaStatus.Passed);
            var (item, audio, scan) = await pipeline.UploadVoiceAsync(me, buffer.ToArray(), shown?.Id, now, cancellationToken);
            if (item is null) return scan != MediaUploadError.None ? ScanProblem(scan) : AudioProblem(audio);
            // One clip per member (208.1 A): an earlier clip still waiting, or refused, goes now; the approved one stays
            // until this one is approved (MediaPipeline.PassCoreAsync retires it in the same save).
            foreach (var older in live.Where(i => i.Id != shown?.Id)) await pipeline.RemoveAsync(older, me, now, cancellationToken);
            // The written introduction follows the newest clip, screened again for its new source.
            if (live.FirstOrDefault()?.Caption is { } text) await SetTextAsync(accounts, item, me, text, now, cancellationToken);
            return Results.Accepted("/api/me/voice", await OwnAsync(accounts, me, now, cancellationToken));
        }).DisableAntiforgery();
        api.MapDelete("", async (ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
            if (!pipeline.Available) return Unavailable();
            foreach (var item in await db.MediaItems.Where(i => i.AccountId == me && i.Purpose == VoiceIntroPolicy.Purpose && i.RemovedAt == null).ToListAsync(cancellationToken))
                await pipeline.RemoveAsync(item, me, now, cancellationToken);
            return Results.Ok(await OwnAsync(accounts, me, now, cancellationToken));
        });
        api.MapPut("/modes", async (VoiceModesUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var modes = update.Modes ?? [];
            var available = await db.ConnectionModes.Where(m => m.Available).Select(m => m.Id).ToListAsync(cancellationToken);
            if (modes.Distinct().Count() != modes.Count || modes.Any(m => !available.Contains(m)))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidPlacement, "Choose from your connection modes.");
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.VoiceIntroModes.Where(m => m.AccountId == me).ExecuteDeleteAsync(cancellationToken);
            db.VoiceIntroModes.AddRange(modes.Select(m => new VoiceIntroMode { AccountId = me, ModeId = m }));
            Audit.Record(db, now, me, "account", "voice.modes", "account", me.ToString(), $"modes:{modes.Count}");
            await db.SaveChangesAsync(cancellationToken);
            await Profiles.ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(await OwnAsync(accounts, me, now, cancellationToken));
        });
        api.MapPut("/text", async (VoiceTextUpdate update, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await MemberAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (db, me, now) = (accounts.Db!, current!.Profile!.AccountId, clock.GetUtcNow());
            var text = PhotoCaptionPolicy.Clean(update.Text);
            switch (PhotoCaptionPolicy.Check(text))
            {
                case PictureTextError.None: break;
                case PictureTextError.ContactDetails:
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.ProfileTextContact, "Remove phone numbers, email addresses, links and handles, then try again.");
                default:
                    return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidProfile, $"Keep it to {PhotoCaptionPolicy.Max} characters on one line.");
            }
            // The newest live clip carries it (and the approved one too while a newer clip is checked, so it shows now).
            var clips = await db.MediaItems.Where(i => i.AccountId == me && i.Purpose == VoiceIntroPolicy.Purpose && i.RemovedAt == null && i.Status != MediaStatus.Removed)
                .ToListAsync(cancellationToken);
            if (clips.Count == 0) return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownPhoto, "Add a voice clip first.");
            foreach (var clip in clips) await SetTextAsync(accounts, clip, me, text, now, cancellationToken);
            return Results.Ok(await OwnAsync(accounts, me, now, cancellationToken));
        });
    }

    /// <summary>The written introduction on one clip: screened like a photo caption (D463), and audited without its words.</summary>
    private static async Task SetTextAsync(AccountResolver accounts, MediaItem clip, Guid me, string? text, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (clip.Caption == text) return;
        var db = accounts.Db!;
        clip.CaptionRevision = text is null ? null
            : accounts.Services.GetRequiredService<Swoovr.Api.Moderation.TextHarmQueue>().Enqueue(me, TextHarmSource.PhotoCaption, clip.Id, null, text, now);
        clip.Caption = text;
        Audit.Record(db, now, me, "account", "voice.text.updated", "media", clip.Id.ToString(), text is null ? "removed" : "set");
        await db.SaveChangesAsync(cancellationToken);
        await Profiles.ProfilePrivacy.CaptureAsync(db, me, now, ProfileChangeOrigin.Member, cancellationToken);
    }

    public static async Task<MyVoiceView> OwnAsync(AccountResolver accounts, Guid me, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = accounts.Db!;
        var links = accounts.Services.GetRequiredService<MediaLinks>();
        var pipeline = accounts.Services.GetRequiredService<MediaPipeline>();
        var clips = await db.MediaItems.AsNoTracking().Where(i => i.AccountId == me && i.Purpose == VoiceIntroPolicy.Purpose && i.RemovedAt == null && i.Status != MediaStatus.Removed)
            .OrderByDescending(i => i.CreatedAt).ToListAsync(cancellationToken);
        var newest = clips.FirstOrDefault();
        var shown = clips.FirstOrDefault(i => i.Status == MediaStatus.Passed);
        // A blocked clip reads like any refusal and has no link (procedure §4).
        VoiceClipView? View(MediaItem? item) => item is null ? null : new VoiceClipView(item.Id, VoiceIntroPolicy.MemberState(item.Status),
            item.Status == MediaStatus.Blocked ? null : links.For(item.Id, "voice-own", now), item.CreatedAt);
        var modes = await db.VoiceIntroModes.AsNoTracking().Where(m => m.AccountId == me).Select(m => m.ModeId).OrderBy(m => m).ToListAsync(cancellationToken);
        return new MyVoiceView(pipeline.Available && pipeline.Audio is { Available: true }, View(newest), shown is not null && shown.Id != newest?.Id ? View(shown) : null,
            modes, (shown ?? newest)?.Caption, VoiceIntroPolicy.MaxSeconds, VoiceIntroPolicy.MaxUploadBytes);
    }

    /// <summary>
    /// D525: each shown mode's voice introduction for a viewer the profile is already shown to: the approved clip, only in the
    /// modes the member chose, only while the switch is on. Empty otherwise.
    /// </summary>
    public static async Task<Dictionary<string, VoiceIntroView>> ShownAsync(SwoovrDbContext db, IConfiguration configuration, MediaLinks links, Guid account,
        IReadOnlyList<string> shownModes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Enabled(configuration)) return [];
        var chosen = await db.VoiceIntroModes.AsNoTracking().Where(m => m.AccountId == account).Select(m => m.ModeId).ToListAsync(cancellationToken);
        var modes = VoiceIntroPolicy.ShownIn(chosen, shownModes);
        if (modes.Count == 0) return [];
        var clip = await db.MediaItems.AsNoTracking().Where(i => i.AccountId == account && i.Purpose == VoiceIntroPolicy.Purpose && i.Status == MediaStatus.Passed && i.RemovedAt == null)
            .OrderByDescending(i => i.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (clip is null || links.For(clip.Id, "voice", now) is not { } link) return [];
        return modes.ToDictionary(m => m, _ => new VoiceIntroView(clip.Id, link, clip.Caption));
    }

    private static IResult Unavailable() => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.VoiceUnavailable, "Voice clips are unavailable right now.");
    private static IResult TooBig() => Problem(StatusCodes.Status413PayloadTooLarge, ProblemCodes.VoiceTooBig, "Voice clips can be up to 2 MB.");

    private static IResult ScanProblem(MediaUploadError error) => error switch
    {
        MediaUploadError.Malware => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.VoiceInvalid, "That file can't be used. Choose a different clip."),
        MediaUploadError.ScanUnsupported => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.VoiceInvalid, "That clip couldn't be checked. Choose a different clip."),
        _ => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PhotoCheckUnavailable, "Voice clips can't be checked right now. Try again in a few minutes."),
    };

    public static IResult AudioProblem(AudioUploadError error) => error switch
    {
        AudioUploadError.TooBig => TooBig(),
        AudioUploadError.TooLong => Problem(StatusCodes.Status400BadRequest, ProblemCodes.VoiceTooLong, $"Keep your voice introduction to {VoiceIntroPolicy.MaxSeconds} seconds."),
        AudioUploadError.UnsupportedType => Problem(StatusCodes.Status415UnsupportedMediaType, ProblemCodes.VoiceUnsupported, "Use an M4A, MP3, WebM or Ogg audio file."),
        AudioUploadError.Unavailable => Unavailable(),
        _ => Problem(StatusCodes.Status400BadRequest, ProblemCodes.VoiceInvalid, "That clip couldn't be read."),
    };
}
