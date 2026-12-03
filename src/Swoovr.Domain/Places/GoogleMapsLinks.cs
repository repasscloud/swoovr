using System.Text.RegularExpressions;

namespace Swoovr.Domain;

/// <summary>
/// D523 (issue 821): the outcome of a Google Maps place lookup. Wire values (PlaceLookupStatuses.Wire) are stable:
/// found, disabled, missing-key, invalid-url, ambiguous, not-found, quota, rate-limited, upstream-error.
/// </summary>
/// <summary>D529 (PR 872 review) appends Timeout: the whole preview ran past its overall deadline.</summary>
public enum PlaceLookupStatus { Found, Disabled, MissingKey, InvalidUrl, Ambiguous, NotFound, Quota, RateLimited, UpstreamError, Timeout }

public static class PlaceLookupStatuses
{
    public static string Wire(PlaceLookupStatus status) => status switch
    {
        PlaceLookupStatus.Found => "found",
        PlaceLookupStatus.Disabled => "disabled",
        PlaceLookupStatus.MissingKey => "missing-key",
        PlaceLookupStatus.InvalidUrl => "invalid-url",
        PlaceLookupStatus.Ambiguous => "ambiguous",
        PlaceLookupStatus.NotFound => "not-found",
        PlaceLookupStatus.Quota => "quota",
        PlaceLookupStatus.RateLimited => "rate-limited",
        PlaceLookupStatus.Timeout => "timeout",
        _ => "upstream-error",
    };

    /// <summary>Staff-facing text. Never names the key, the link or anything Google returned.</summary>
    public static string Message(PlaceLookupStatus status) => status switch
    {
        PlaceLookupStatus.Found => "Google Maps found this place. Check the details before using them.",
        PlaceLookupStatus.Disabled => "Google Maps import is turned off. Add the place by hand.",
        PlaceLookupStatus.MissingKey => "Google Maps import isn't set up on this server. Add the place by hand.",
        PlaceLookupStatus.InvalidUrl => "Paste a Google Maps place link (google.com/maps/place/… or maps.app.goo.gl/…).",
        PlaceLookupStatus.Ambiguous => "This link is a search, directions or a map view, not one place. Open the place in Google Maps and share its link.",
        PlaceLookupStatus.NotFound => "Google Maps couldn't match this link to one place.",
        PlaceLookupStatus.Quota => "Google Maps' usage limit has been reached. Try again later or add the place by hand.",
        PlaceLookupStatus.RateLimited => "Too many Google Maps lookups just now. Wait a minute and try again.",
        PlaceLookupStatus.Timeout => "Google Maps didn't answer in time. Try again in a moment, or add the place by hand.",
        _ => "Google Maps didn't answer properly. Try again later or add the place by hand.",
    };
}

/// <summary>The result of checking a pasted link: a canonical https link when accepted, else the reason it isn't.</summary>
public sealed record MapsLinkCheck(Uri? Url, PlaceLookupStatus Status)
{
    public bool Accepted => Url is not null;
}

/// <summary>
/// D523 (issue 821): the strict allow-list for Google Maps links staff paste. Swoovr never fetches the link itself: an
/// accepted link is only sent, as data, to Google's documented resolution API (mapstools.googleapis.com), which also
/// resolves shortened maps.app.goo.gl links, so no redirect is ever followed and no user-chosen host is ever contacted.
/// Accepted: https, no user info, default port, and either
/// <list type="bullet">
/// <item>maps.app.goo.gl/&lt;token&gt; (one path segment of letters, digits, _ or -), or</item>
/// <item>(www.|maps.)google.&lt;com | cc | co.cc | com.cc&gt;/maps/place/… .</item>
/// </list>
/// Google links to a search, directions or a bare map view (/maps/search, /maps/dir, /maps/@, ?q=) name no single place
/// and are "ambiguous"; everything else is "invalid-url".
/// </summary>
public static partial class GoogleMapsLinks
{
    public const int MaxLength = 2048;
    public const string ShortHost = "maps.app.goo.gl";

    public static MapsLinkCheck Check(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return Invalid;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || !uri.IsDefaultPort || uri.HostNameType != UriHostNameType.Dns || text.Contains('\\'))
            return Invalid;
        // The host as typed (IdnHost is the ASCII form); a trailing dot or any other spelling is refused.
        var host = uri.IdnHost.ToLowerInvariant();
        var path = uri.AbsolutePath;
        if (host == ShortHost)
            return ShortPath().IsMatch(path) ? Accept(uri, host) : Invalid;
        if (!GoogleHost().IsMatch(host)) return Invalid;
        if (path.StartsWith("/maps/place/", StringComparison.Ordinal) && path.Length > "/maps/place/".Length && !path.Contains("/../", StringComparison.Ordinal))
            return Accept(uri, host);
        if (path.StartsWith("/maps/search", StringComparison.Ordinal) || path.StartsWith("/maps/dir", StringComparison.Ordinal)
            || path.StartsWith("/maps/@", StringComparison.Ordinal) || (path is "/maps" or "/maps/" or "/") && HasQuery(uri, "q"))
            return new(null, PlaceLookupStatus.Ambiguous);
        return Invalid;
    }

    /// <summary>A Places resource name from the resolution API: places/&lt;id&gt;, id letters, digits, _ or - only.</summary>
    public static bool IsPlaceResource(string? value) => value is { Length: > 7 and <= 520 } && PlaceResource().IsMatch(value);

    private static readonly MapsLinkCheck Invalid = new(null, PlaceLookupStatus.InvalidUrl);

    private static MapsLinkCheck Accept(Uri uri, string host) =>
        new(new UriBuilder(Uri.UriSchemeHttps, host) { Path = uri.AbsolutePath, Query = uri.Query.TrimStart('?') }.Uri, PlaceLookupStatus.Found);

    private static bool HasQuery(Uri uri, string name) =>
        uri.Query.TrimStart('?').Split('&').Any(pair => pair.Split('=')[0].Equals(name, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^/[A-Za-z0-9_-]{1,64}/?$")]
    private static partial Regex ShortPath();

    [GeneratedRegex(@"^(www\.|maps\.)?google\.(com|[a-z]{2}|co\.[a-z]{2}|com\.[a-z]{2})$")]
    private static partial Regex GoogleHost();

    [GeneratedRegex(@"^places/[A-Za-z0-9_-]{1,512}$")]
    private static partial Regex PlaceResource();
}

/// <summary>
/// D523: a place as Google's Place Details (New) returned it, already reduced to the fields Swoovr asked for. Transient:
/// it is shown to staff as a preview and never stored (the #820 legal gate). D532 (issue 828): up to ten photo references,
/// whose names expire and are never stored either.
/// </summary>
public sealed record ProviderPlace(string PlaceId, string? Name, string? PrimaryType, IReadOnlyList<string> Types, string? FormattedAddress,
    IReadOnlyList<ProviderAddressPart> AddressParts, ProviderPostalAddress? PostalAddress, double? Latitude, double? Longitude,
    string? InternationalPhone, string? NationalPhone, string? Website, ProviderOpeningHours? OpeningHours, string? BusinessStatus,
    string? PriceLevel, string? GoogleMapsUri, int? UtcOffsetMinutes, IReadOnlyList<ProviderPlacePhoto>? Photos = null);

public sealed record ProviderAddressPart(string? LongText, string? ShortText, IReadOnlyList<string> Types);

public sealed record ProviderPostalAddress(string? RegionCode, string? PostalCode, string? AdministrativeArea, string? Locality,
    string? Sublocality, IReadOnlyList<string> AddressLines);

/// <summary>Weekly hours. Day 0 is Sunday (Google's convention); a period without a close is open all the time.</summary>
public sealed record ProviderOpeningHours(IReadOnlyList<ProviderOpeningPeriod> Periods, IReadOnlyList<string> WeekdayDescriptions);

public sealed record ProviderOpeningPeriod(int OpenDay, int OpenHour, int OpenMinute, int? CloseDay, int? CloseHour, int? CloseMinute);

public sealed record PlaceLookup(PlaceLookupStatus Status, ProviderPlace? Place = null);

/// <summary>
/// D523: looks up one accepted Google Maps link (GoogleMapsLinks.Check) and returns the place or a clear status.
/// Unavailable is Disabled or MissingKey when the provider can't be used at all, else null.
/// </summary>
public interface IPlaceDetailsProvider
{
    PlaceLookupStatus? Unavailable { get; }
    Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken);
    /// <summary>
    /// D530 (issue 825): Place Details for a stored Google Place ID (a re-run check or a link), with the same field mask, size
    /// caps, retries and logging rules as a link lookup. An id PlaceProvenance.ValidPlaceId refuses never reaches the provider.
    /// </summary>
    Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken);
}
