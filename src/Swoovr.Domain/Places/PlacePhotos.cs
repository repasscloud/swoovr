using System.Text.RegularExpressions;

namespace Swoovr.Domain;

/// <summary>
/// D532 (issue 828): one photo Google's Place Details listed for a place. Transient: its resource name expires and must never
/// be stored (Google's Places policies); Swoovr only keeps it inside a short-lived encrypted preview token. Authors are the
/// photographers' attributions, shown wherever the photo is shown.
/// </summary>
public sealed record ProviderPlacePhoto(string Name, int Width, int Height, IReadOnlyList<ProviderPhotoAuthor> Authors);

/// <summary>D532: a photographer's display name and profile link (https only), as Google's authorAttributions give them.</summary>
public sealed record ProviderPhotoAuthor(string Name, string? Uri);

/// <summary>D532: a photo's bytes from Places API (New) getMedia, or why there are none. NotFound means the photo name expired.</summary>
public sealed record PlacePhotoMedia(PlaceLookupStatus Status, byte[]? Data = null, string? ContentType = null);

/// <summary>
/// D532 (issue 828): fetches one Google place photo on demand, server-side only, at a bounded size. Unavailable is Disabled or
/// MissingKey when the provider can't be used at all, else null. Never called for a member (no member route exists).
/// </summary>
public interface IPlacePhotoProvider
{
    PlaceLookupStatus? Unavailable { get; }
    Task<PlacePhotoMedia> MediaAsync(string photoName, int maxSide, CancellationToken cancellationToken);
}

/// <summary>
/// D532 (issue 828): the rules for Google place photos. Names must be places/{id}/photos/{ref} (they become a request path);
/// the media address getMedia answers with must be https on Google's photo host, default port, no user info, before Swoovr
/// fetches it. Sizes are bounded: a 320 px thumbnail, an 800 px larger preview, and 1600 px for an import.
/// </summary>
public static partial class GooglePlacePhotos
{
    public const int MaxPhotos = 10;
    public const int ThumbSide = 320;
    public const int PreviewSide = 800;
    public const int ImportSide = 1600;
    /// <summary>Google's getMedia accepts 1 to 4800 pixels per side.</summary>
    public const int MaxSide = 4800;
    public const string Attribution = "Google Maps";

    public static bool IsPhotoName(string? value) => value is { Length: > 16 and <= 1600 } && PhotoName().IsMatch(value);

    /// <summary>The photo's media host: lh3–lh6.googleusercontent.com over https on the default port, nothing else.</summary>
    public static bool IsMediaHost(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.HostNameType == UriHostNameType.Dns && MediaHost().IsMatch(uri.IdnHost.ToLowerInvariant());

    /// <summary>The attribution text kept with an imported cover: "Photo: {authors} · Google Maps" (authors left out when none).</summary>
    public static string CoverAttribution(IReadOnlyList<string> authors)
    {
        var names = string.Join(", ", authors.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Take(3));
        var text = names.Length == 0 ? "Photo: " + Attribution : $"Photo: {names} · {Attribution}";
        return text.Length > PlacePhotoPolicy.CreditMax ? text[..PlacePhotoPolicy.CreditMax] : text;
    }

    [GeneratedRegex(@"^places/[A-Za-z0-9_-]{1,512}/photos/[A-Za-z0-9_-]{1,1024}$")]
    private static partial Regex PhotoName();

    [GeneratedRegex(@"^lh[3-6]\.googleusercontent\.com$")]
    private static partial Regex MediaHost();
}

/// <summary>D532: where a place photo came from. Upload: an authorised staff upload. Google: imported from a Google Maps preview.</summary>
public enum PlacePhotoSource { Upload, Google }

/// <summary>
/// D532: a place photo's life. Pending: uploaded, going through the media pipeline (its MediaItem says checking, in review or
/// refused). Active: the place's cover (one at most). Replaced: an approved newer cover took over. Removed: staff removed it,
/// or a newer upload withdrew it while it was still pending.
/// </summary>
public enum PlacePhotoState { Pending, Active, Replaced, Removed }

/// <summary>
/// D532 (issue 828): a photo of a Swoovr place: the metadata, and the MediaItem (purpose "place-cover") that holds the stored,
/// re-encoded image under the existing private media store (R2) and its moderation state. No provider resource name, media
/// address or raw provider data is ever kept here. One place has at most one Active cover (a unique index); the model already
/// carries SortOrder for a later gallery. Future partner reuse (#826/#827): the same service, scoped to the owning organisation.
/// </summary>
public sealed class SwoovrPlacePhoto
{
    public Guid Id { get; set; }
    public Guid PlaceId { get; set; }
    public Guid MediaId { get; set; }
    public PlacePhotoSource Source { get; set; }
    public PlacePhotoState State { get; set; }
    public bool IsCover { get; set; }
    public int SortOrder { get; set; }
    /// <summary>The credit shown with the photo (a Google photographer's attribution, or a staff-entered credit).</summary>
    public string? Attribution { get; set; }
    public string? AltText { get; set; }
    /// <summary>The staff member who added it (also the MediaItem's uploading account).</summary>
    public Guid AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}

public static class PlacePhotoPolicy
{
    /// <summary>The MediaItem purpose for a place photo: never on a profile, in an album or a chat.</summary>
    public const string Purpose = "place-cover";
    public const int AltMax = 200;
    public const int CreditMax = 200;

    public static string Wire(PlacePhotoSource source) => source == PlacePhotoSource.Google ? "google" : "upload";

    /// <summary>Trimmed text without control characters; empty is null. Null when too long (the caller refuses).</summary>
    public static (string? Text, bool Ok) Clean(string? value, int max)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return (null, true);
        return text.Length > max || text.Any(char.IsControl) ? (null, false) : (text, true);
    }
}
