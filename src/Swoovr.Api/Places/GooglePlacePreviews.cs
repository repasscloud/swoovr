using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Threading.RateLimiting;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Places;

namespace Swoovr.Api.Places;

/// <summary>
/// D523 (issue 821): how often Google Maps previews may run in this API process. DEFAULT: 10 a minute per caller and
/// 60 a minute in all (each preview is one resolution and one Place Details call; Google's resolution quota is 600 a
/// minute per project). From GoogleMaps__RateLimit__PerCallerPerMinute and GoogleMaps__RateLimit__GlobalPerMinute.
/// </summary>
public sealed class GooglePlaceLimits : IDisposable
{
    private readonly PartitionedRateLimiter<string> perCaller;
    private readonly RateLimiter global;

    /// <summary>
    /// D529 (PR 872 review): the most one preview may take in all (both Google calls, their retries and backoff). DEFAULT 20
    /// seconds, from GoogleMaps__PreviewDeadlineSeconds (1–25); Admin's preview call waits 30 seconds
    /// (PlaceAdminText.PreviewTimeout), so the API always answers first.
    /// </summary>
    public TimeSpan Deadline { get; }

    public const int MaxDeadlineSeconds = 25;

    public GooglePlaceLimits(int perCallerPerMinute = 10, int globalPerMinute = 60, TimeSpan? deadline = null)
    {
        if (perCallerPerMinute is < 1 or > 1000 || globalPerMinute is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(perCallerPerMinute));
        Deadline = deadline ?? TimeSpan.FromSeconds(20);
        if (Deadline <= TimeSpan.Zero || Deadline > TimeSpan.FromSeconds(MaxDeadlineSeconds)) throw new ArgumentOutOfRangeException(nameof(deadline));
        perCaller = PartitionedRateLimiter.Create<string, string>(caller => RateLimitPartition.GetFixedWindowLimiter(caller,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perCallerPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        global = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions { PermitLimit = globalPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    /// <summary>True when the caller may run one more preview now (both limits).</summary>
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
/// D523 (issue 821): turns a pasted Google Maps link into a transient, typed preview. It holds no authorisation of its
/// own: the endpoint decides who may call it (Support/Admin today; a future partner portal will call it behind an
/// organisation-scoped policy with its own caller key, never staff privileges). Nothing is stored or audited with
/// provider content; there is no automatic publishing.
/// </summary>
/// <remarks>D532 (issue 828): a found place also lists up to ten photos, each as an opaque, caller-bound preview token
/// (GooglePlacePhotoTokens) with its size and photographers; without a token service (or a media link key) no photos are listed.</remarks>
public sealed class GooglePlacePreviewService(IPlaceDetailsProvider provider, GooglePlaceLimits limits, TimeProvider clock, GooglePlacePhotoTokens? photos = null)
{
    public const string Attribution = "Google Maps";

    /// <param name="caller">The rate-limit partition, e.g. "staff:{account id}" or later "org:{organisation id}".</param>
    public async Task<GooglePlacePreview> PreviewAsync(string? link, string caller, CancellationToken cancellationToken)
    {
        if (provider.Unavailable is { } unavailable) return Outcome(unavailable);
        var check = GoogleMapsLinks.Check(link);
        if (!check.Accepted) return Outcome(check.Status);
        if (!limits.TryTake(caller)) return Outcome(PlaceLookupStatus.RateLimited);
        // D529 (PR 872 review): one overall deadline for the whole lookup, so a slow Google can't outlast the caller.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limits.Deadline);
        PlaceLookup result;
        try { result = await provider.LookupAsync(check.Url!, deadline.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Outcome(PlaceLookupStatus.Timeout); }
        return result is { Status: PlaceLookupStatus.Found, Place: { } place } ? Found(place, caller) : Outcome(result.Status == PlaceLookupStatus.Found ? PlaceLookupStatus.UpstreamError : result.Status);
    }

    /// <summary>
    /// D530 (issue 825): Place Details by a stored Place ID (re-run check, apply, link), under the same overall deadline as a
    /// preview: past it the answer is Timeout. Rate limits are the caller's (the endpoint takes a token first).
    /// </summary>
    public async Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken)
    {
        if (provider.Unavailable is { } unavailable) return new(unavailable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limits.Deadline);
        try
        {
            var result = await provider.DetailsAsync(placeId, deadline.Token);
            return result is { Status: PlaceLookupStatus.Found, Place: null } ? new(PlaceLookupStatus.UpstreamError) : result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(PlaceLookupStatus.Timeout); }
    }

    private GooglePlacePreview Outcome(PlaceLookupStatus status) =>
        new(PlaceLookupStatuses.Wire(status), PlaceLookupStatuses.Message(status), null, [], [], clock.GetUtcNow());

    private GooglePlacePreview Found(ProviderPlace p, string caller)
    {
        var missing = new List<string>();
        void Need(string field, bool present) { if (!present) missing.Add(field); }
        Need("displayName", p.Name is not null);
        Need("primaryType", p.PrimaryType is not null);
        Need("types", p.Types.Count > 0);
        Need("formattedAddress", p.FormattedAddress is not null);
        Need("addressComponents", p.AddressParts.Count > 0);
        Need("postalAddress", p.PostalAddress is not null);
        Need("location", p.Latitude is not null && p.Longitude is not null);
        Need("internationalPhoneNumber", p.InternationalPhone is not null);
        Need("nationalPhoneNumber", p.NationalPhone is not null);
        Need("websiteUri", p.Website is not null);
        Need("regularOpeningHours", p.OpeningHours is { Periods.Count: > 0 });
        Need("businessStatus", p.BusinessStatus is not null);
        Need("priceLevel", p.PriceLevel is not null and not "PRICE_LEVEL_UNSPECIFIED");
        Need("googleMapsUri", p.GoogleMapsUri is not null);
        Need("utcOffsetMinutes", p.UtcOffsetMinutes is not null);

        var warnings = new List<string>();
        if (p.BusinessStatus == "CLOSED_PERMANENTLY") warnings.Add("closed-permanently");
        if (p.BusinessStatus == "CLOSED_TEMPORARILY") warnings.Add("closed-temporarily");
        if (p.OpeningHours is not { Periods.Count: > 0 }) warnings.Add("no-opening-hours");
        if (p.Website is { } site && !site.StartsWith("https://", StringComparison.Ordinal)) warnings.Add("website-not-https");

        return new(PlaceLookupStatuses.Wire(PlaceLookupStatus.Found), PlaceLookupStatuses.Message(PlaceLookupStatus.Found), Details(p) with { Photos = Photos(p, caller) },
            missing, warnings, clock.GetUtcNow());
    }

    /// <summary>The provider's place as the typed, transient details staff see (D523); D530's re-run check reuses it.</summary>
    public static GooglePlaceDetails Details(ProviderPlace p) =>
        new GooglePlaceDetails(p.PlaceId, p.Name, p.PrimaryType, p.Types, p.FormattedAddress,
            p.AddressParts.Select(a => new GooglePlaceAddressPart(a.LongText, a.ShortText, a.Types)).ToList(),
            p.PostalAddress is { } postal ? new GooglePlacePostalAddress(postal.RegionCode, postal.PostalCode, postal.AdministrativeArea, postal.Locality,
                postal.Sublocality, postal.AddressLines) : null,
            p.Latitude, p.Longitude, p.InternationalPhone, p.NationalPhone, p.Website,
            (p.OpeningHours?.Periods ?? []).Select(o => new GooglePlaceOpeningPeriod(o.OpenDay, o.OpenHour, o.OpenMinute, o.CloseDay, o.CloseHour, o.CloseMinute)).ToList(),
            p.OpeningHours?.WeekdayDescriptions ?? [], p.BusinessStatus, p.PriceLevel is "PRICE_LEVEL_UNSPECIFIED" ? null : p.PriceLevel, p.GoogleMapsUri,
            p.UtcOffsetMinutes, Attribution);

    /// <summary>D532: the preview's photos as caller-bound tokens; a photo whose token can't be made is left out.</summary>
    private List<GooglePlacePhoto> Photos(ProviderPlace p, string caller) => photos is null ? [] : (p.Photos ?? []).Take(Domain.GooglePlacePhotos.MaxPhotos)
        .Select(photo => photos.Issue(photo, caller) is { } token
            ? new GooglePlacePhoto(token, photo.Width, photo.Height, photo.Authors.Select(a => new GooglePlacePhotoAuthor(a.Name, a.Uri)).ToList()) : null)
        .OfType<GooglePlacePhoto>().ToList();
}

/// <summary>D523: configuration and registration (GoogleMaps__Enabled default false; GoogleMaps__ApiKey an operator secret).</summary>
public static class GooglePlaceSetup
{
    public static IServiceCollection AddSwoovrGooglePlaces(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new GoogleMapsOptions(configuration.GetValue("GoogleMaps:Enabled", false), configuration["GoogleMaps:ApiKey"]);
        services.AddSingleton(options);
        // No redirects (the resolution API answers directly) and no HTTP client logging (request headers carry the key).
        services.AddHttpClient<IPlaceDetailsProvider, GoogleMapsPlaceClient>(http => http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddSingleton(new GooglePlaceLimits(configuration.GetValue("GoogleMaps:RateLimit:PerCallerPerMinute", 10),
            configuration.GetValue("GoogleMaps:RateLimit:GlobalPerMinute", 60), TimeSpan.FromSeconds(configuration.GetValue("GoogleMaps:PreviewDeadlineSeconds", 20))));
        services.AddScoped<GooglePlacePreviewService>();
        // D532 (issue 828): photos. The same Google client fetches them (same key, same no-redirect, no-logging handler); the
        // tokens hide photo names from browsers; Places:Photos:GoogleRehostAllowed (DEFAULT false) decides whether a Google
        // photo may be kept as a cover here. Authorised staff uploads work either way.
        services.TryAddTransient<IPlacePhotoProvider>(sp => sp.GetRequiredService<IPlaceDetailsProvider>() as IPlacePhotoProvider ?? new UnavailablePlacePhotoProvider());
        services.AddScoped<GooglePlacePhotoTokens>();
        services.AddSingleton(new GooglePlacePhotoLimits(configuration.GetValue("Places:Photos:RateLimit:PerCallerPerMinute", 60),
            configuration.GetValue("Places:Photos:RateLimit:GlobalPerMinute", 300), TimeSpan.FromSeconds(configuration.GetValue("Places:Photos:DeadlineSeconds", 8))));
        services.AddScoped<GooglePlacePhotoService>();
        services.AddSingleton(new PlacePhotoSettings(configuration.GetValue("Places:Photos:GoogleRehostAllowed", false)));
        // D529 (issue 824): a found preview's suggested form values use D524's normaliser (the phone port is registered by the API).
        services.TryAddSingleton<IPlacePhoneNormalizer, LibPhonePlacePhoneNormalizer>();
        services.AddSingleton<PlaceDetailsNormalizer>();
        return services;
    }
}
