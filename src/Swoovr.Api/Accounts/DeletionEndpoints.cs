using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Swoovr.Contracts;
using Swoovr.Domain;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Accounts;

/// <summary>
/// Account deletion and data export (Q43, D144; D169–D173). Open to any members-realm account that hasn't been deleted,
/// whatever its beta, age, sanction or pending-deletion state (stores require that anyone can leave). Requesting,
/// cancelling, deleting now and asking for an export need a sign-in within the last five minutes
/// (`Accounts:ReauthSeconds`, default 300); clients send the member through Keycloak with prompt=login first.
/// </summary>
public static class DeletionEndpoints
{
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static void Map(WebApplication app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization();

        me.MapGet("/deletion", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            return denied ?? Results.Ok(await ViewAsync(accounts, current!.Account!, current.Profile, cancellationToken));
        });

        me.MapPost("/deletion", async (DeletionRequest request, ClaimsPrincipal user, AccountResolver accounts, AccountDeletion deletion,
            IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            if (!request.Confirm) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.ConfirmationRequired, "Confirm that you want to delete your account.");
            var now = clock.GetUtcNow();
            var outcome = await deletion.RequestAsync(current!.Account!, current.Profile, Fresh(current, configuration, now), request.Immediately,
                request.DeleteFounderToken, now, cancellationToken);
            // The deletion itself is saved: a renewal that can't be queued now is found by the worker's next look.
            if (outcome.Error == DeletionRequestError.None && accounts.Services.GetService<IBillingProvider>() is { } billing)
                try { await Billing.SyncSubscriptionHandler.AddForDeletionAsync(accounts.Db!, billing, current.Account!, now, cancellationToken); }
                catch (DbUpdateException) { accounts.Db!.ChangeTracker.Clear(); }
            return outcome.Error switch
            {
                DeletionRequestError.StaleSession => Stale(),
                DeletionRequestError.AlreadyPending => Problem(StatusCodes.Status409Conflict, ProblemCodes.DeletionAlreadyPending, "Your account is already being deleted."),
                DeletionRequestError.NotAllowed => Problem(StatusCodes.Status409Conflict, ProblemCodes.DeletionNotAllowed, "This account can't be deleted here. Contact Swoovr support."),
                _ => Results.Ok(await ViewAsync(accounts, current.Account!, current.Profile, cancellationToken) with { SignedOutEverywhere = outcome.SignedOutEverywhere, FounderCodeEmailed = outcome.FounderCodeEmailed }),
            };
        });

        // "Delete now" during the 30-day recovery period: final deletion on the next purge run.
        me.MapPost("/deletion/now", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (account, db, now) = (current!.Account!, accounts.Db!, clock.GetUtcNow());
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, account.Id, cancellationToken);
            await db.Entry(account).ReloadAsync(cancellationToken);
            if (account.Status != AccountStatus.PendingDeletion) return NotPending();
            if (account.DeletionFinalizingAt is not null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.DeletionNotAllowed, "Final deletion has begun and can no longer be cancelled. Contact Swoovr support if you need help.");
            if (!Fresh(current, configuration, now)) return Stale();
            AccountDeletionPolicy.DeleteNow(account, now);
            Audit.Record(db, now, account.Id, "account", "account.deletion-now", "account", account.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await ViewAsync(accounts, account, current.Profile, cancellationToken));
        });

        me.MapDelete("/deletion", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (account, db, now) = (current!.Account!, accounts.Db!, clock.GetUtcNow());
            await using var lifecycle = await AccountLifecycleLease.AcquireAsync(db, account.Id, cancellationToken);
            await db.Entry(account).ReloadAsync(cancellationToken);
            if (account.Status != AccountStatus.PendingDeletion) return NotPending();
            if (account.DeletionFinalizingAt is not null) return Problem(StatusCodes.Status409Conflict, ProblemCodes.DeletionNotAllowed, "Final deletion has begun and can no longer be cancelled. Contact Swoovr support if you need help.");
            if (!Fresh(current, configuration, now)) return Stale();
            AccountDeletionPolicy.Cancel(account);
            Audit.Record(db, now, account.Id, "account", "account.deletion-cancelled", "account", account.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await ViewAsync(accounts, account, current.Profile, cancellationToken));
        });

        me.MapPost("/export", async (ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (account, db, now) = (current!.Account!, accounts.Db!, clock.GetUtcNow());
            if (!Fresh(current, configuration, now)) return Stale();
            var last = await db.DataExports.Where(e => e.AccountId == account.Id).MaxAsync(e => (DateTimeOffset?)e.CreatedAt, cancellationToken);
            if (!AccountDeletionPolicy.ExportAllowed(last, now))
                return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.ExportTooSoon, "You can download your data once a day. Try again tomorrow.");
            var secret = RandomNumberGenerator.GetBytes(32);
            var export = new DataExport { Id = Guid.NewGuid(), AccountId = account.Id, TokenHash = SHA256.HashData(secret), CreatedAt = now, ExpiresAt = now + AccountDeletionPolicy.ExportLifetime };
            db.DataExports.Add(export);
            Audit.Record(db, now, account.Id, "account", "export.requested", "data-export", export.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new ExportTicket("api/me/export/" + Base64Url(secret), export.ExpiresAt));
        });

        me.MapGet("/export/{token}", async (string token, ClaimsPrincipal user, AccountResolver accounts, Verification.VerifiedIdentityStore identities, TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var (current, denied) = await OwnerAsync(user, accounts, cancellationToken);
            if (denied is not null) return denied;
            var (account, db, now) = (current!.Account!, accounts.Db!, clock.GetUtcNow());
            var hash = TryHash(token);
            var export = hash is null ? null : await db.DataExports.SingleOrDefaultAsync(e => e.TokenHash == hash, cancellationToken);
            // Someone else's link, a used or expired one and nonsense all read the same.
            if (!AccountDeletionPolicy.ExportUsable(export, account.Id, now))
                return Problem(StatusCodes.Status404NotFound, ProblemCodes.ExportUnavailable, "This download link has expired or was already used. Ask for a new one.");
            export!.DownloadedAt = now;
            Audit.Record(db, now, account.Id, "account", "export.downloaded", "data-export", export.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            // D203: the member's own photos; refused ones (for any reason) are listed without their image, all alike.
            var pipeline = accounts.Services.GetRequiredService<Media.MediaPipeline>();
            var photos = new List<object>();
            var places = await db.MediaPlacements.Where(p => p.AccountId == account.Id).ToListAsync(cancellationToken);
            foreach (var item in await db.MediaItems.Where(i => i.AccountId == account.Id && i.Purpose == null && i.RemovedAt == null && i.Status != MediaStatus.Removed)
                         .OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken))
            {
                var bytes = await pipeline.ExportBytesAsync(item, cancellationToken);
                photos.Add(new { id = item.Id, state = MediaPolicy.MemberState(item.Status), item.CreatedAt, shownIn = places.Where(p => p.MediaId == item.Id).Select(p => p.Scope).ToList(),
                    albumOnly = item.AlbumOnly, uploadedToAlbum = item.AlbumId, caption = item.Caption,
                    contentType = bytes is null ? null : item.ContentType, sha256 = bytes is null ? null : Convert.ToHexStringLower(item.Sha256),
                    dataBase64 = bytes is null ? null : Convert.ToBase64String(bytes) });
            }
            // D525 (Q208): the member's voice introduction with its audio, listed with the photos (kept like profile photos).
            var voiceModes = await db.VoiceIntroModes.Where(m => m.AccountId == account.Id).Select(m => m.ModeId).ToListAsync(cancellationToken);
            foreach (var item in await db.MediaItems.Where(i => i.AccountId == account.Id && i.Purpose == VoiceIntroPolicy.Purpose && i.RemovedAt == null && i.Status != MediaStatus.Removed)
                         .OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken))
            {
                var bytes = await pipeline.ExportBytesAsync(item, cancellationToken);
                photos.Add(new { id = item.Id, voiceIntroduction = true, state = MediaPolicy.MemberState(item.Status), item.CreatedAt, shownIn = voiceModes, text = item.Caption,
                    contentType = bytes is null ? null : item.ContentType, sha256 = bytes is null ? null : Convert.ToHexStringLower(item.Sha256),
                    dataBase64 = bytes is null ? null : Convert.ToBase64String(bytes) });
            }
            var chatPhotos = new List<object>();
            foreach (var item in await db.MediaItems.Where(i => i.AccountId == account.Id && i.Purpose == AttachmentPolicy.Purpose && i.RemovedAt == null)
                         .OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken))
            {
                var bytes = item.Status == MediaStatus.Passed ? await pipeline.ExportBytesAsync(item, cancellationToken) : null;
                chatPhotos.Add(new { id = item.Id, conversation = item.ConversationId, state = MediaPolicy.MemberState(item.Status), item.CreatedAt,
                    contentType = bytes is null ? null : item.ContentType, sha256 = bytes is null ? null : Convert.ToHexStringLower(item.Sha256),
                    dataBase64 = bytes is null ? null : Convert.ToBase64String(bytes) });
            }
            var document = await DataExportBuilder.BuildAsync(db, account, now, cancellationToken, await identities.OwnAsync(account.Id, cancellationToken), photos, chatPhotos, await accounts.Services.GetRequiredService<Safety.MeetingSafetyStore>().ExportAsync(account.Id,cancellationToken),
                await DobChangeEndpoints.HistoryAsync(db,accounts.Services.GetRequiredService<Verification.IdentityKeys>(),account.Id,cancellationToken),
                await ContactChangeExport.OwnAsync(db,accounts.Services.GetRequiredService<ContactHistoryKeys>(),account.Id,cancellationToken),
                restricted: Swoovr.Api.Profiles.RestrictedDetails.From(accounts.Services));
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(document, ExportJson), "application/json",
                $"swoovr-data-{now:yyyy-MM-dd}.json");
        });
    }

    /// <summary>The caller as a members-realm account that still exists, in any state; the deletion routes' own gate.</summary>
    public static async Task<(CurrentAccount? Current, IResult? Denied)> OwnerAsync(ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken)
    {
        var current = await accounts.ResolveAsync(user, cancellationToken);
        if (current is null) return (null, Results.Unauthorized());
        if (current.Account is null)
            return (null, Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.PersistenceUnavailable, "Accounts are not available."));
        if (current.Facts.Realm != AccountRealm.Members || current.Account.Status == AccountStatus.Deleted) return (null, Results.Forbid());
        return (current, null);
    }

    private static bool Fresh(CurrentAccount current, IConfiguration configuration, DateTimeOffset now) =>
        AccountDeletionPolicy.Fresh(current.Facts.AuthenticatedAt, now,
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Accounts:ReauthSeconds", 300), 30, 900)));

    private static IResult Stale() => Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this.");
    private static IResult NotPending() => Problem(StatusCodes.Status409Conflict, ProblemCodes.DeletionNotPending, "Your account isn't being deleted.");

    /// <summary>D576 (issue 799; B004): with what the member still pays for, whoever bills it, so the page can say what deleting means for it.</summary>
    public static async Task<DeletionView> ViewAsync(AccountResolver accounts, Account account, MemberProfile? profile, CancellationToken cancellationToken)
    {
        var view = View(account, profile);
        return accounts.Services.GetService<Swoovr.Infrastructure.Billing.StripeSettings>() is not { } billing ? view
            : view with { Subscriptions = await Billing.BillingMemberEndpoints.SubscriptionsAsync(accounts.Db!, account.Id, billing.Environment, cancellationToken) };
    }

    public static DeletionView View(Account account, MemberProfile? profile) => new(
        account.Status == AccountStatus.PendingDeletion ? "pending" : "none", account.DeletionRequestedAt, account.DeletionDueAt,
        profile?.FoundingMember == true, account.DeleteFounderToken, FinalizingAt: account.DeletionFinalizingAt);

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? TryHash(string token)
    {
        if (token.Length != 43 || token.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        var bytes = Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + "=");
        return SHA256.HashData(bytes);
    }
}
