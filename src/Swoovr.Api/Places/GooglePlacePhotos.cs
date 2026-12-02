using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Swoovr.Api.Media;
using Swoovr.Domain;

namespace Swoovr.Api.Places;

/// <summary>A Google photo reference read back from a preview token: the (expiring) photo name and its authors' names.</summary>
public sealed record GooglePhotoReference(string Name, IReadOnlyList<string> Authors);

/// <summary>
/// D532 (issue 828): opaque preview tokens for Google place photos. A token is the photo name, its authors' names, the caller
/// and an expiry (DEFAULT 15 minutes), encrypted and authenticated with AES-GCM under a key derived from the media link key
/// (label "swoovr:google-photo-preview:v1"), so every API replica reads it without stored state. The photo name never reaches
/// a browser, a log or the database; a token another caller presents, or an expired or altered one, reads as nothing.
/// </summary>
public sealed class GooglePlacePhotoTokens(MediaLinks links, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    public const int MaxLength = 4096;
    private static readonly byte[] Label = "swoovr:google-photo-preview:v1"u8.ToArray();
    private static readonly byte[] Associated = "gpp1"u8.ToArray();
    private byte[]? Key => links.Key is { } key ? HMACSHA256.HashData(key, Label) : null;

    public string? Issue(ProviderPlacePhoto photo, string caller)
    {
        if (Key is not { } key || !GooglePlacePhotos.IsPhotoName(photo.Name)) return null;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload(photo.Name, photo.Authors.Select(a => a.Name).ToList(), caller,
            (clock.GetUtcNow() + Lifetime).ToUnixTimeSeconds()));
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var cipher = new byte[payload.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using (var aes = new AesGcm(key, tag.Length)) aes.Encrypt(nonce, payload, cipher, tag, Associated);
        var token = Base64Url(nonce.Concat(tag).Concat(cipher).ToArray());
        return token.Length > MaxLength ? null : token;
    }

    public GooglePhotoReference? Read(string? token, string caller)
    {
        if (Key is not { } key || token is not { Length: > 40 and <= MaxLength } || token.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        byte[] data;
        try { data = Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + new string('=', (4 - token.Length % 4) % 4)); }
        catch (FormatException) { return null; }
        const int nonceSize = 12, tagSize = 16;
        if (data.Length <= nonceSize + tagSize) return null;
        var plain = new byte[data.Length - nonceSize - tagSize];
        try
        {
            using var aes = new AesGcm(key, tagSize);
            aes.Decrypt(data.AsSpan(0, nonceSize), data.AsSpan(nonceSize + tagSize), data.AsSpan(nonceSize, tagSize), plain, Associated);
        }
        catch (CryptographicException) { return null; }
        Payload? payload;
        try { payload = JsonSerializer.Deserialize<Payload>(plain); }
        catch (JsonException) { return null; }
        if (payload is null || payload.C != caller || DateTimeOffset.FromUnixTimeSeconds(payload.E) <= clock.GetUtcNow() || !GooglePlacePhotos.IsPhotoName(payload.N)) return null;
        return new GooglePhotoReference(payload.N, payload.A ?? []);
    }

    private sealed record Payload(string N, List<string>? A, string C, long E);

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// D532: how often Google place photos may be fetched in this API process. DEFAULT: 60 a minute per caller and 300 a minute in
/// all (one preview shows up to ten thumbnails; each fetch is one billed Place Photos call), and 8 seconds per photo for the
/// whole fetch (Admin waits 10). From Places:Photos:RateLimit:PerCallerPerMinute, Places:Photos:RateLimit:GlobalPerMinute and
/// Places:Photos:DeadlineSeconds (1–25).
/// </summary>
public sealed class GooglePlacePhotoLimits : IDisposable
{
    private readonly PartitionedRateLimiter<string> perCaller;
    private readonly RateLimiter global;
    public TimeSpan Deadline { get; }

    public GooglePlacePhotoLimits(int perCallerPerMinute = 60, int globalPerMinute = 300, TimeSpan? deadline = null)
    {
        if (perCallerPerMinute is < 1 or > 1000 || globalPerMinute is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(perCallerPerMinute));
        Deadline = deadline ?? TimeSpan.FromSeconds(8);
        if (Deadline <= TimeSpan.Zero || Deadline > TimeSpan.FromSeconds(GooglePlaceLimits.MaxDeadlineSeconds)) throw new ArgumentOutOfRangeException(nameof(deadline));
        perCaller = PartitionedRateLimiter.Create<string, string>(caller => RateLimitPartition.GetFixedWindowLimiter(caller,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perCallerPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        global = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions { PermitLimit = globalPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    public bool TryTake(string caller)
    {
        using var own = perCaller.AttemptAcquire(caller);
        if (!own.IsAcquired) return false;
        using var all = global.AttemptAcquire();
        return all.IsAcquired;
    }

    public void Dispose() { perCaller.Dispose(); global.Dispose(); }
}

/// <summary>
/// D532 (issue 828): fetches one previewed Google place photo for a caller, on demand: token check (caller-bound, unexpired),
/// rate limits, one overall deadline. It has no authorisation of its own (the endpoint decides; a later partner portal will
/// call it with an "org:{id}" caller behind an organisation-scoped policy, #826/#827). The bytes are returned, never stored here.
/// </summary>
public sealed class GooglePlacePhotoService(IPlacePhotoProvider provider, GooglePlacePhotoTokens tokens, GooglePlacePhotoLimits limits)
{
    public async Task<(PlaceLookupStatus Status, PlacePhotoMedia? Media, GooglePhotoReference? Reference)> FetchAsync(string? token, int side, string caller,
        CancellationToken cancellationToken)
    {
        if (provider.Unavailable is { } unavailable) return (unavailable, null, null);
        // An expired, altered or someone else's token reads like an expired photo name: retrieve the place again.
        if (tokens.Read(token, caller) is not { } reference) return (PlaceLookupStatus.NotFound, null, null);
        if (!limits.TryTake(caller)) return (PlaceLookupStatus.RateLimited, null, reference);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limits.Deadline);
        PlacePhotoMedia media;
        try { media = await provider.MediaAsync(reference.Name, side, deadline.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return (PlaceLookupStatus.Timeout, null, reference); }
        return media is { Status: PlaceLookupStatus.Found, Data: { Length: > 0 } } ? (PlaceLookupStatus.Found, media, reference)
            : (media.Status == PlaceLookupStatus.Found ? PlaceLookupStatus.UpstreamError : media.Status, null, reference);
    }

    /// <summary>Staff-facing text for a photo outcome (NotFound: the preview expired).</summary>
    public static string Message(PlaceLookupStatus status) => status switch
    {
        PlaceLookupStatus.NotFound => "This photo's preview has expired. Retrieve the place from Google Maps again to choose a photo.",
        PlaceLookupStatus.RateLimited => "Too many Google Maps photos just now. Wait a minute and try again.",
        _ => PlaceLookupStatuses.Message(status),
    };
}

/// <summary>D532: the photo provider when the place provider isn't Google's client (it can't fetch photos).</summary>
public sealed class UnavailablePlacePhotoProvider : IPlacePhotoProvider
{
    public PlaceLookupStatus? Unavailable => PlaceLookupStatus.Disabled;
    public Task<PlacePhotoMedia> MediaAsync(string photoName, int maxSide, CancellationToken cancellationToken) => Task.FromResult(new PlacePhotoMedia(PlaceLookupStatus.Disabled));
}

/// <summary>D532: whether this deployment may keep Google-sourced photos (Places:Photos:GoogleRehostAllowed, DEFAULT false).</summary>
public sealed record PlacePhotoSettings(bool GoogleRehostAllowed);
