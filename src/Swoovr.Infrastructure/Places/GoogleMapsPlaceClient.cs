using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Places;

/// <summary>
/// D523 (issue 821): Google Maps provider settings, from configuration only (GoogleMaps__Enabled, default false;
/// GoogleMaps__ApiKey, an operator secret). ToString never shows the key.
/// </summary>
public sealed class GoogleMapsOptions
{
    /// <summary>Maps Experience agent tools: resolves full and shortened Google Maps links to a Places resource name.</summary>
    public static readonly Uri ResolveEndpoint = new("https://mapstools.googleapis.com/v1:resolveMapsUrls");
    /// <summary>Places API (New): GET places/{id}.</summary>
    public static readonly Uri PlacesBase = new("https://places.googleapis.com/v1/");
    /// <summary>
    /// The only fields Swoovr asks for. No ratings, review counts or reviews (not approved, #820). D532 (issue 828) adds photos:
    /// up to ten references with their sizes and photographers' attributions, shown transiently and never stored.
    /// </summary>
    public const string FieldMask = "id,displayName,primaryType,types,formattedAddress,addressComponents,postalAddress,location,"
        + "internationalPhoneNumber,nationalPhoneNumber,websiteUri,regularOpeningHours,businessStatus,priceLevel,googleMapsUri,utcOffsetMinutes,photos";
    public static readonly IReadOnlyList<string> Fields = FieldMask.Split(',');

    public GoogleMapsOptions(bool enabled, string? apiKey, TimeSpan? attemptTimeout = null, int maxAttempts = 3, TimeSpan? retryDelay = null)
    {
        if (maxAttempts is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        Enabled = enabled;
        // A key with spaces or control characters could split a header; treat it as missing rather than send it.
        ApiKey = string.IsNullOrWhiteSpace(apiKey) || apiKey.Trim().Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c > '~') ? null : apiKey.Trim();
        AttemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(5);
        MaxAttempts = maxAttempts;
        RetryDelay = retryDelay ?? TimeSpan.FromMilliseconds(250);
    }

    public bool Enabled { get; }
    public string? ApiKey { get; }
    public bool HasKey => ApiKey is not null;
    /// <summary>DEFAULT 5 seconds per HTTP attempt.</summary>
    public TimeSpan AttemptTimeout { get; }
    /// <summary>DEFAULT 3 attempts per call (1 + 2 retries) for timeouts, transport errors and 500/502/503/504.</summary>
    public int MaxAttempts { get; }
    /// <summary>DEFAULT 250 ms before the first retry, doubled for each later one.</summary>
    public TimeSpan RetryDelay { get; }

    public override string ToString() => $"GoogleMapsOptions(enabled={Enabled}, key={(HasKey ? "set" : "missing")})";
}

/// <summary>
/// D523 (issue 821): the server-side Google Maps provider, after the owner's google-place.sh prototype.
/// 1. POST mapstools.googleapis.com/v1:resolveMapsUrls {"urls":[link]} → entities[0].place ("places/…").
/// 2. GET places.googleapis.com/v1/places/{id} with an explicit X-Goog-FieldMask.
/// The key travels only in the X-Goog-Api-Key header (never a URL). Only those two fixed Google hosts are ever contacted;
/// the pasted link is request data, never fetched, and redirects are not followed (the handler refuses them). Logs carry
/// the stage and HTTP status only: no key, link, place id or response body. Responses are read with a size cap and
/// reduced to typed fields; nothing is stored.
/// </summary>
/// <remarks>
/// D532 (issue 828): also <see cref="IPlacePhotoProvider"/>. One photo is fetched in two steps: GET places.googleapis.com
/// /v1/{photo name}/media?maxWidthPx&amp;maxHeightPx&amp;skipHttpRedirect=true (key in the header) answers with a photoUri; that
/// address is fetched only when it is https on Google's photo host (GooglePlacePhotos.IsMediaHost), without the key, without
/// following redirects, with a size cap and the image type recognised from the bytes.
/// </remarks>
public sealed class GoogleMapsPlaceClient(HttpClient http, GoogleMapsOptions options, ILogger<GoogleMapsPlaceClient> log) : IPlaceDetailsProvider, IPlacePhotoProvider
{
    public const int MaxResponseBytes = 256 * 1024;
    /// <summary>D532: the most a photo's bytes may be (the member photo limit).</summary>
    public const int MaxPhotoBytes = MediaPolicy.MaxUploadBytes;
    const int MaxText = 512;

    /// <summary>The wait between attempts. Replaceable so checks run without real delays.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public PlaceLookupStatus? Unavailable => !options.Enabled ? PlaceLookupStatus.Disabled : !options.HasKey ? PlaceLookupStatus.MissingKey : null;

    public async Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken)
    {
        if (Unavailable is { } unavailable) return new(unavailable);
        // Defence in depth: only a link the allow-list accepts is ever sent, even if a caller skipped the check.
        var check = GoogleMapsLinks.Check(mapsLink.OriginalString);
        if (!check.Accepted) return new(check.Status);

        var resolved = await AttemptAsync("resolve", () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, GoogleMapsOptions.ResolveEndpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { urls = new[] { check.Url!.AbsoluteUri } }), Encoding.UTF8, "application/json"),
            };
            return request;
        }, ReadResolution, cancellationToken);
        if (resolved.Status != PlaceLookupStatus.Found) return new(resolved.Status);

        return await DetailsByResourceAsync(resolved.Value!, cancellationToken);
    }

    /// <summary>D530 (issue 825): Place Details by a stored Place ID (re-run check, link). Refused ids never leave the server.</summary>
    public async Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken)
    {
        if (Unavailable is { } unavailable) return new(unavailable);
        if (!PlaceProvenance.ValidPlaceId(placeId)) return new(PlaceLookupStatus.NotFound);
        return await DetailsByResourceAsync("places/" + placeId, cancellationToken);
    }

    private async Task<PlaceLookup> DetailsByResourceAsync(string resource, CancellationToken cancellationToken)
    {
        var details = await AttemptAsync("details", () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(GoogleMapsOptions.PlacesBase, resource));
            request.Headers.TryAddWithoutValidation("X-Goog-FieldMask", GoogleMapsOptions.FieldMask);
            return request;
        }, (status, body) => ReadDetails(status, body, resource), cancellationToken);
        return details.Status == PlaceLookupStatus.Found ? new(PlaceLookupStatus.Found, details.Place) : new(details.Status);
    }

    private sealed record Step(PlaceLookupStatus Status, string? Value = null, ProviderPlace? Place = null, bool Retry = false);

    private async Task<Step> AttemptAsync(string stage, Func<HttpRequestMessage> build, Func<HttpStatusCode, string, Step> interpret, CancellationToken cancellationToken)
    {
        var last = new Step(PlaceLookupStatus.UpstreamError);
        for (var attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            if (attempt > 1) await Delay(options.RetryDelay * Math.Pow(2, attempt - 2), cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.AttemptTimeout);
            try
            {
                using var request = build();
                request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", options.ApiKey);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var body = await ReadCappedAsync(response.Content, timeout.Token);
                last = body is null ? new Step(PlaceLookupStatus.UpstreamError) : interpret(response.StatusCode, body);
                if (!last.Retry)
                {
                    if (last.Status is not (PlaceLookupStatus.Found or PlaceLookupStatus.NotFound))
                        log.LogWarning("Google Maps {Stage} returned {Status}: {Outcome}.", stage, (int)response.StatusCode, PlaceLookupStatuses.Wire(last.Status));
                    return last;
                }
                log.LogWarning("Google Maps {Stage} attempt {Attempt} returned {Status}; retrying if attempts remain.", stage, attempt, (int)response.StatusCode);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                log.LogWarning("Google Maps {Stage} attempt {Attempt} timed out.", stage, attempt);
                last = new Step(PlaceLookupStatus.UpstreamError, Retry: true);
            }
            catch (HttpRequestException error)
            {
                // The message can hold a host or address; log only the error kind.
                log.LogWarning("Google Maps {Stage} attempt {Attempt} failed in transport ({Kind}).", stage, attempt, error.HttpRequestError);
                last = new Step(PlaceLookupStatus.UpstreamError, Retry: true);
            }
            catch (IOException error) when (!cancellationToken.IsCancellationRequested)
            {
                // PR 866 review: a body cut short (HttpIOException, premature end) or a reset while reading is transient too.
                log.LogWarning("Google Maps {Stage} attempt {Attempt} failed reading the answer ({Kind}).", stage, attempt,
                    error is HttpIOException http ? http.HttpRequestError.ToString() : "io");
                last = new Step(PlaceLookupStatus.UpstreamError, Retry: true);
            }
        }
        return last with { Status = PlaceLookupStatus.UpstreamError, Retry = false };
    }

    private static async Task<string?> ReadCappedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaxResponseBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaxResponseBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken)) > 0) total += read;
        return total > MaxResponseBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>Shared HTTP outcomes. Null: a 2xx the caller reads.</summary>
    private static Step? Classify(HttpStatusCode status, string body) => (int)status switch
    {
        >= 200 and < 300 => null,
        404 => new(PlaceLookupStatus.NotFound),
        429 => new(PlaceLookupStatus.Quota),
        // Quota can also be reported as 403 RESOURCE_EXHAUSTED; any other 403 is the key's restrictions or a disabled API.
        403 when body.Contains("RESOURCE_EXHAUSTED", StringComparison.Ordinal) => new(PlaceLookupStatus.Quota),
        500 or 502 or 503 or 504 => new(PlaceLookupStatus.UpstreamError, Retry: true),
        _ => new(PlaceLookupStatus.UpstreamError),
    };

    private static Step ReadResolution(HttpStatusCode status, string body)
    {
        // 400 INVALID_ARGUMENT here is a link Google refuses as malformed (our own key problems also say API_KEY_INVALID).
        if (status == HttpStatusCode.BadRequest && !body.Contains("API_KEY", StringComparison.Ordinal)) return new(PlaceLookupStatus.InvalidUrl);
        if (Classify(status, body) is { } failed) return failed;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(PlaceLookupStatus.UpstreamError);
            if (root.TryGetProperty("failedRequests", out var failures) && failures.ValueKind == JsonValueKind.Object
                && failures.TryGetProperty("0", out var failure) && failure.ValueKind == JsonValueKind.Object)
            {
                var code = failure.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                // google.rpc codes: 3 INVALID_ARGUMENT "Failed to resolve Maps URL to a place"; 13 INTERNAL (retry the item).
                return code switch { 3 => new(PlaceLookupStatus.NotFound), 13 => new(PlaceLookupStatus.UpstreamError, Retry: true), _ => new(PlaceLookupStatus.UpstreamError) };
            }
            if (!root.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Array || entities.GetArrayLength() == 0)
                return new(PlaceLookupStatus.NotFound);
            // One link was sent, so more than one entity means Google didn't settle on one place.
            if (entities.GetArrayLength() > 1) return new(PlaceLookupStatus.Ambiguous);
            var place = entities[0].ValueKind == JsonValueKind.Object && entities[0].TryGetProperty("place", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (place is null) return new(PlaceLookupStatus.NotFound);
            // The resource name becomes a request path: only places/<id> with a safe id is used.
            return GoogleMapsLinks.IsPlaceResource(place) ? new(PlaceLookupStatus.Found, place) : new(PlaceLookupStatus.UpstreamError);
        }
        catch (JsonException) { return new(PlaceLookupStatus.UpstreamError); }
    }

    private static Step ReadDetails(HttpStatusCode status, string body, string resource)
    {
        // A place id Google no longer knows comes back as 404 NOT_FOUND or 400 INVALID_ARGUMENT.
        if (status == HttpStatusCode.BadRequest && !body.Contains("API_KEY", StringComparison.Ordinal)) return new(PlaceLookupStatus.NotFound);
        if (Classify(status, body) is { } failed) return failed;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(PlaceLookupStatus.UpstreamError);
            var id = Text(root, "id") is { } given && GoogleMapsLinks.IsPlaceResource("places/" + given) ? given : resource["places/".Length..];
            var location = Object(root, "location");
            var place = new ProviderPlace(
                id,
                Object(root, "displayName") is { } name ? Text(name, "text") : null,
                Text(root, "primaryType"),
                Strings(root, "types"),
                Text(root, "formattedAddress"),
                Array(root, "addressComponents").Select(part => new ProviderAddressPart(Text(part, "longText"), Text(part, "shortText"), Strings(part, "types")))
                    .Take(40).ToList(),
                Object(root, "postalAddress") is { } postal
                    ? new ProviderPostalAddress(Text(postal, "regionCode"), Text(postal, "postalCode"), Text(postal, "administrativeArea"), Text(postal, "locality"),
                        Text(postal, "sublocality"), Strings(postal, "addressLines"))
                    : null,
                location is { } l ? Coordinate(l, "latitude", 90) : null,
                location is { } m ? Coordinate(m, "longitude", 180) : null,
                Text(root, "internationalPhoneNumber"),
                Text(root, "nationalPhoneNumber"),
                WebLink(Text(root, "websiteUri")),
                Object(root, "regularOpeningHours") is { } hours ? Hours(hours) : null,
                Text(root, "businessStatus"),
                Text(root, "priceLevel"),
                WebLink(Text(root, "googleMapsUri")),
                root.TryGetProperty("utcOffsetMinutes", out var offset) && offset.ValueKind == JsonValueKind.Number && offset.TryGetInt32(out var minutes)
                    && minutes is >= -14 * 60 and <= 14 * 60 ? minutes : null,
                Photos(root, id));
            return new(PlaceLookupStatus.Found, Place: place);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return new(PlaceLookupStatus.UpstreamError);
        }
    }

    /// <summary>
    /// D532: up to ten photos of this place. A name that isn't places/{this id}/photos/{ref} is skipped (it would become a request
    /// path), as is one without a usable size. Authors keep a display name and an https profile link only.
    /// </summary>
    private static IReadOnlyList<ProviderPlacePhoto> Photos(JsonElement root, string id)
    {
        var photos = new List<ProviderPlacePhoto>();
        foreach (var photo in Array(root, "photos"))
        {
            if (photos.Count == GooglePlacePhotos.MaxPhotos) break;
            var name = photo.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (!GooglePlacePhotos.IsPhotoName(name) || !name!.StartsWith("places/" + id + "/photos/", StringComparison.Ordinal)) continue;
            int Side(string field) => photo.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var px) && px is > 0 and <= 100_000 ? px : 0;
            var (width, height) = (Side("widthPx"), Side("heightPx"));
            if (width == 0 || height == 0) continue;
            var authors = Array(photo, "authorAttributions").Select(a => (Name: Text(a, "displayName"), Uri: WebLink(Text(a, "uri"))))
                .Where(a => a.Name is not null).Take(5)
                .Select(a => new ProviderPhotoAuthor(a.Name!.Length > 120 ? a.Name[..120] : a.Name, a.Uri is { } u && u.StartsWith("https://", StringComparison.Ordinal) ? u : null)).ToList();
            photos.Add(new ProviderPlacePhoto(name, width, height, authors));
        }
        return photos;
    }

    /// <summary>
    /// D532 (issue 828): one photo's bytes, at most <paramref name="maxSide"/> pixels on its longer side. NotFound when Google no
    /// longer knows the name (it expired: retrieve the place again). The caller's deadline bounds the whole fetch.
    /// </summary>
    public async Task<PlacePhotoMedia> MediaAsync(string photoName, int maxSide, CancellationToken cancellationToken)
    {
        if (Unavailable is { } unavailable) return new(unavailable);
        if (!GooglePlacePhotos.IsPhotoName(photoName) || maxSide is < 1 or > GooglePlacePhotos.MaxSide) return new(PlaceLookupStatus.InvalidUrl);
        var located = await AttemptAsync("photo", () =>
        {
            var uri = new Uri(GoogleMapsOptions.PlacesBase, $"{photoName}/media?maxWidthPx={maxSide}&maxHeightPx={maxSide}&skipHttpRedirect=true");
            return new HttpRequestMessage(HttpMethod.Get, uri);
        }, ReadPhotoUri, cancellationToken);
        if (located.Status != PlaceLookupStatus.Found) return new(located.Status);
        // The media address must be Google's photo host before anything is fetched from it; the key never goes there.
        if (!Uri.TryCreate(located.Value, UriKind.Absolute, out var media) || !GooglePlacePhotos.IsMediaHost(media))
        {
            log.LogWarning("Google Maps photo media address was refused (not the allowed host).");
            return new(PlaceLookupStatus.UpstreamError);
        }
        PlacePhotoMedia last = new(PlaceLookupStatus.UpstreamError);
        for (var attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            if (attempt > 1) await Delay(options.RetryDelay * Math.Pow(2, attempt - 2), cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.AttemptTimeout);
            var retry = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, media);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                if (status is 500 or 502 or 503 or 504) retry = true;
                else if (status == 429) return new(PlaceLookupStatus.Quota);
                else if (status is 404 or 410) return new(PlaceLookupStatus.NotFound);
                else if (status != 200)
                {
                    // A redirect (3xx) is never followed; any other answer is an upstream error.
                    log.LogWarning("Google Maps photo bytes returned {Status}.", status);
                    return new(PlaceLookupStatus.UpstreamError);
                }
                else
                {
                    var data = await ReadBytesCappedAsync(response.Content, MaxPhotoBytes, timeout.Token);
                    if (data is null || MediaPolicy.Sniff(data) is not { } type)
                    {
                        log.LogWarning("Google Maps photo bytes were refused (oversized or not an image).");
                        return new(PlaceLookupStatus.UpstreamError);
                    }
                    return new(PlaceLookupStatus.Found, data, type);
                }
                log.LogWarning("Google Maps photo bytes attempt {Attempt} returned {Status}; retrying if attempts remain.", attempt, status);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { retry = true; log.LogWarning("Google Maps photo bytes attempt {Attempt} timed out.", attempt); }
            catch (HttpRequestException error) { retry = true; log.LogWarning("Google Maps photo bytes attempt {Attempt} failed in transport ({Kind}).", attempt, error.HttpRequestError); }
            catch (IOException) when (!cancellationToken.IsCancellationRequested) { retry = true; log.LogWarning("Google Maps photo bytes attempt {Attempt} failed reading the answer.", attempt); }
            if (!retry) break;
        }
        return last;
    }

    private static async Task<byte[]?> ReadBytesCappedAsync(HttpContent content, int max, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > max) return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>D532: getMedia with skipHttpRedirect answers {"name": …, "photoUri": …}. 400 or 404: the name expired.</summary>
    private static Step ReadPhotoUri(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.BadRequest && !body.Contains("API_KEY", StringComparison.Ordinal)) return new(PlaceLookupStatus.NotFound);
        if (Classify(status, body) is { } failed) return failed;
        try
        {
            using var json = JsonDocument.Parse(body);
            var uri = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("photoUri", out var u) && u.ValueKind == JsonValueKind.String
                ? u.GetString() : null;
            return uri is { Length: > 0 and <= 4096 } ? new(PlaceLookupStatus.Found, uri) : new(PlaceLookupStatus.UpstreamError);
        }
        catch (JsonException) { return new(PlaceLookupStatus.UpstreamError); }
    }

    private static ProviderOpeningHours Hours(JsonElement hours)
    {
        var periods = new List<ProviderOpeningPeriod>();
        foreach (var period in Array(hours, "periods").Take(50))
        {
            if (Object(period, "open") is not { } open || Point(open) is not { } start) continue;
            var end = Object(period, "close") is { } close ? Point(close) : null;
            periods.Add(new(start.Day, start.Hour, start.Minute, end?.Day, end?.Hour, end?.Minute));
        }
        return new(periods, Strings(hours, "weekdayDescriptions").Take(7).ToList());
    }

    private static (int Day, int Hour, int Minute)? Point(JsonElement point)
    {
        int? Int(string name) => point.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
        var (day, hour, minute) = (Int("day"), Int("hour") ?? 0, Int("minute") ?? 0);
        return day is >= 0 and <= 6 && hour is >= 0 and <= 24 && minute is >= 0 and <= 59 ? (day.Value, hour, minute) : null;
    }

    private static JsonElement? Object(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList() : [];

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Clean(x.GetString())).OfType<string>().Take(40).ToList() : [];

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString()) : null;

    /// <summary>Trimmed, without control characters, at most 512 characters; empty is null.</summary>
    private static string? Clean(string? value)
    {
        if (value is null) return null;
        var text = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : text.Length > MaxText ? text[..MaxText] : text;
    }

    private static double? Coordinate(JsonElement e, string name, double limit) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d) <= limit ? d : null;

    /// <summary>Only absolute http(s) links are kept; anything else (javascript:, data:, relative) is dropped.</summary>
    private static string? WebLink(string? value) =>
        value is not null && Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
}
