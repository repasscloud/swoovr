using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swoovr.Api.Places;
using Swoovr.Domain;
using Swoovr.Infrastructure.Places;

/// <summary>
/// D523 (issue 821): the Google Maps provider against a fake HTTP handler. The link allow-list and SSRF cases, the exact
/// resolution and Place Details requests (key in a header only, explicit field mask without ratings; D532 adds photos), success, not
/// found, quota, timeouts, bounded retry, oversized or hostile answers, key and link redaction in logs, the preview's
/// missing fields and warnings, and the rate limits. Fictional key and places only; no outbound request.
/// </summary>
static class GooglePlaceProviderChecks
{
    const string Key = "fictional-maps-key-never-log-7Qz";
    const string PlaceId = "ChIJFictionalPlace_0001-x";
    const string Link = "https://www.google.com/maps/place/Fictional+Cafe/@-34.92,138.60,17z/data=!3m1!4b1";
    const string Short = "https://maps.app.goo.gl/FictionalToken123";

    public static async Task Run()
    {
        var count = 0; void Check(string name, bool ok) { if (!ok) throw new Exception("Google places: " + name); count++; }

        // ---- Link allow-list (nothing here is ever fetched; an accepted link is only sent to Google as data) ----
        foreach (var good in new[] { Link, Short, Short + "?g_st=ic", "https://google.com/maps/place/X", "https://www.google.com.au/maps/place/Fictional",
                     "https://maps.google.com/maps/place/Fictional", "https://www.google.co.uk/maps/place/Fictional", "  " + Short + "  ", "https://WWW.Google.COM/maps/place/Upper" })
            Check("accepts " + good.Trim(), GoogleMapsLinks.Check(good) is { Accepted: true, Url.Scheme: "https" });
        Check("drops the fragment and keeps the query", GoogleMapsLinks.Check(Short + "?g_st=ic#frag")!.Url!.AbsoluteUri == Short + "?g_st=ic");
        foreach (var bad in new[] { null, "", "   ", "not a link", "/maps/place/X", "http://www.google.com/maps/place/X", "ftp://maps.app.goo.gl/abc",
                     "javascript:alert(1)", "data:text/html,x", "file:///etc/passwd", "https://evil.example/maps/place/X", "https://google.com.evil.example/maps/place/X",
                     "https://maps.app.goo.gl.evil.example/abc", "https://evilgoogle.com/maps/place/X", "https://www.google.com@evil.example/maps/place/X",
                     "https://user:pass@www.google.com/maps/place/X", "https://www.google.com:8443/maps/place/X", "https://127.0.0.1/maps/place/X",
                     "https://[::1]/maps/place/X", "https://localhost/maps/place/X", "https://169.254.169.254/latest/meta-data", "https://goo.gl/maps/abc",
                     "https://maps.app.goo.gl/", "https://maps.app.goo.gl/a/b", "https://maps.app.goo.gl/abc%2F..%2Fx", "https://www.google.com/",
                     "https://www.google.com/search?q=cafe", "https://www.google.com/maps/place/", "https://www.google.com./maps/place/X",
                     "https://www.google.com/maps/place/X\nHost: evil", "https://www.google.com/maps/place/X y", "https://www.google.com\\@evil.example/maps/place/X",
                     "https://www.google.toolong/maps/place/X", "https://www.google.com/maps/place/" + new string('a', GoogleMapsLinks.MaxLength) })
            Check("refuses " + (bad ?? "null").Replace("\n", "\\n")[..Math.Min(60, (bad ?? "null").Length)], GoogleMapsLinks.Check(bad) is { Accepted: false, Status: PlaceLookupStatus.InvalidUrl });
        foreach (var vague in new[] { "https://www.google.com/maps/search/cafe+adelaide", "https://www.google.com/maps/dir/A/B", "https://www.google.com/maps/@-34.9,138.6,15z",
                     "https://maps.google.com/?q=restaurant", "https://www.google.com/maps?q=fictional+cafe" })
            Check("search, directions or map view is ambiguous: " + vague, GoogleMapsLinks.Check(vague) is { Accepted: false, Status: PlaceLookupStatus.Ambiguous });
        foreach (var resource in new[] { "places/" + PlaceId, "places/abc" })
            Check("place resource accepted " + resource, GoogleMapsLinks.IsPlaceResource(resource));
        foreach (var resource in new[] { null, "", "places/", "places/../admin", "places/a/b", "places/a?b", "https://evil.example/x", "places/a b", "PLACES/abc", "places/a%2Fb" })
            Check("place resource refused " + resource, !GoogleMapsLinks.IsPlaceResource(resource));

        // ---- Field mask: exactly the approved fields, never ratings, reviews or photos ----
        // D532 (issue 828): photos are added (transient previews only); ratings and reviews still never are.
        Check("field mask is the approved list", GoogleMapsOptions.FieldMask == "id,displayName,primaryType,types,formattedAddress,addressComponents,postalAddress,location,"
            + "internationalPhoneNumber,nationalPhoneNumber,websiteUri,regularOpeningHours,businessStatus,priceLevel,googleMapsUri,utcOffsetMinutes,photos");
        Check("field mask asks for no ratings or reviews", !GoogleMapsOptions.Fields.Any(f => f is "rating" or "userRatingCount" or "reviews" or "*"));

        // ---- Success: the two exact requests ----
        var logs = new Logs();
        var requests = new List<(HttpMethod Method, Uri Uri, string? Key, string? Mask, string Body)>();
        var fake = new Fake(async (request, token) =>
        {
            requests.Add((request.Method, request.RequestUri!, request.Headers.TryGetValues("X-Goog-Api-Key", out var k) ? k.Single() : null,
                request.Headers.TryGetValues("X-Goog-FieldMask", out var m) ? m.Single() : null, request.Content is null ? "" : await request.Content.ReadAsStringAsync(token)));
            return request.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, Resolved()) : Json(200, Details());
        });
        var result = await Client(fake, logs).LookupAsync(new Uri(Short), default);
        Check("found", result is { Status: PlaceLookupStatus.Found, Place: not null });
        Check("two requests only", requests.Count == 2);
        Check("resolution: POST to the documented endpoint", requests[0].Method == HttpMethod.Post && requests[0].Uri.AbsoluteUri == "https://mapstools.googleapis.com/v1:resolveMapsUrls");
        Check("resolution: the link only as JSON data", JsonDocument.Parse(requests[0].Body).RootElement.GetProperty("urls") is var urls && urls.GetArrayLength() == 1 && urls[0].GetString() == Short);
        Check("details: GET places/{id}", requests[1].Method == HttpMethod.Get && requests[1].Uri.AbsoluteUri == "https://places.googleapis.com/v1/places/" + PlaceId);
        Check("details: explicit field mask", requests[1].Mask == GoogleMapsOptions.FieldMask);
        Check("key only in the header", requests.All(r => r.Key == Key && !r.Uri.AbsoluteUri.Contains(Key) && !r.Body.Contains(Key)));
        Check("only Google's two API hosts are contacted (the pasted link never is)", requests.All(r => r.Uri.Host is "mapstools.googleapis.com" or "places.googleapis.com" && r.Uri.Scheme == "https"));
        var place = result.Place!;
        Check("typed fields", place is { PlaceId: PlaceId, Name: "Fictional Grounds Café", PrimaryType: "cafe", FormattedAddress: "7 Fictional St, Adelaide SA 5000, Australia",
            Latitude: -34.9285, Longitude: 138.6007, InternationalPhone: "+61 8 0000 0000", NationalPhone: "(08) 0000 0000", Website: "https://grounds.example.test/",
            BusinessStatus: "OPERATIONAL", PriceLevel: "PRICE_LEVEL_MODERATE", UtcOffsetMinutes: 630 }
            && place.Types.SequenceEqual(["cafe", "food", "establishment"]) && place.AddressParts.Count == 2 && place.AddressParts[0] is { LongText: "Adelaide", ShortText: "Adelaide" }
            && place.PostalAddress is { RegionCode: "AU", PostalCode: "5000", AdministrativeArea: "SA", Locality: "Adelaide" } && place.PostalAddress.AddressLines.SequenceEqual(["7 Fictional St"])
            && place.OpeningHours is { Periods.Count: 2 } hours && hours.Periods[0] == new ProviderOpeningPeriod(1, 7, 0, 1, 15, 30) && hours.Periods[1] == new ProviderOpeningPeriod(0, 0, 0, null, null, null)
            && hours.WeekdayDescriptions.Count == 1 && place.GoogleMapsUri == "https://maps.google.com/?cid=1");
        Check("logs never hold the key or the link", logs.All.All(l => !l.Contains(Key) && !l.Contains("FictionalToken123") && !l.Contains(PlaceId)));
        Check("options never show the key", new GoogleMapsOptions(true, Key).ToString() == "GoogleMapsOptions(enabled=True, key=set)" && !new GoogleMapsOptions(true, Key).ToString().Contains(Key));

        // ---- Disabled, missing or unsafe key: no request at all ----
        foreach (var (options, expected) in new[] { (new GoogleMapsOptions(false, Key), PlaceLookupStatus.Disabled), (new GoogleMapsOptions(true, null), PlaceLookupStatus.MissingKey),
                     (new GoogleMapsOptions(true, "  "), PlaceLookupStatus.MissingKey), (new GoogleMapsOptions(true, "key\r\nX-Evil: 1"), PlaceLookupStatus.MissingKey) })
        {
            var calls = 0;
            var client = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => { calls++; throw new Exception("must not be called"); })), options, logs.For<GoogleMapsPlaceClient>());
            Check("unavailable " + expected, client.Unavailable == expected && (await client.LookupAsync(new Uri(Short), default)).Status == expected && calls == 0);
        }
        // An unaccepted link given straight to the client is refused before any request.
        {
            var calls = 0;
            var client = Client(new Fake((_, _) => { calls++; throw new Exception("must not be called"); }), logs);
            Check("client re-checks the allow-list", (await client.LookupAsync(new Uri("https://169.254.169.254/latest/meta-data"), default)).Status == PlaceLookupStatus.InvalidUrl && calls == 0);
        }

        // ---- D530 (issue 825): Place Details by a stored Place ID (re-run check, link) ----
        {
            var byId = new List<(Uri Uri, string? Key, string? Mask)>();
            var client = Client(new Fake((request, _) =>
            {
                byId.Add((request.RequestUri!, request.Headers.TryGetValues("X-Goog-Api-Key", out var k) ? k.Single() : null,
                    request.Headers.TryGetValues("X-Goog-FieldMask", out var m) ? m.Single() : null));
                return Task.FromResult(Json(200, Details()));
            }), logs);
            var again = await client.DetailsAsync(PlaceId, default);
            Check("by id: found with one details request only (no resolution)", again is { Status: PlaceLookupStatus.Found, Place.PlaceId: PlaceId } && byId.Count == 1
                && byId[0].Uri.AbsoluteUri == "https://places.googleapis.com/v1/places/" + PlaceId && byId[0].Mask == GoogleMapsOptions.FieldMask && byId[0].Key == Key);
            foreach (var hostile in new[] { "", "../admin", "a/b", "a?b", "a b", "https://evil.example/x", new string('a', PlaceProvenance.PlaceIdMax + 1) })
                Check("by id: refused id never sent " + hostile[..Math.Min(20, hostile.Length)], (await client.DetailsAsync(hostile, default)).Status == PlaceLookupStatus.NotFound && byId.Count == 1);
            var off = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => throw new Exception("must not be called"))), new GoogleMapsOptions(false, Key), logs.For<GoogleMapsPlaceClient>());
            Check("by id: disabled asks nothing", (await off.DetailsAsync(PlaceId, default)).Status == PlaceLookupStatus.Disabled);
            async Task<(PlaceLookupStatus, int)> ById(Func<int, HttpResponseMessage> answer)
            {
                var calls = 0;
                var c = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => Task.FromResult(answer(++calls)))), new GoogleMapsOptions(true, Key, TimeSpan.FromMilliseconds(200)),
                    logs.For<GoogleMapsPlaceClient>()) { Delay = (_, _) => Task.CompletedTask };
                return ((await c.DetailsAsync(PlaceId, default)).Status, calls);
            }
            Check("by id: 404 is not-found", await ById(_ => Json(404, "{\"error\":{\"status\":\"NOT_FOUND\"}}")) == (PlaceLookupStatus.NotFound, 1));
            Check("by id: 400 (an obsolete id) is not-found", await ById(_ => Json(400, "{\"error\":{\"status\":\"INVALID_ARGUMENT\"}}")) == (PlaceLookupStatus.NotFound, 1));
            Check("by id: 429 is quota, not retried", await ById(_ => Json(429, "{}")) == (PlaceLookupStatus.Quota, 1));
            Check("by id: 503 is retried, then upstream-error", await ById(_ => Json(503, "{}")) == (PlaceLookupStatus.UpstreamError, 3));
        }

        // ---- Not found, ambiguous, quota, upstream ----
        async Task<(PlaceLookupStatus Status, int Calls)> Run(Func<int, HttpRequestMessage, HttpResponseMessage> answer, int attempts = 3)
        {
            var calls = 0;
            var client = new GoogleMapsPlaceClient(new HttpClient(new Fake((request, _) => Task.FromResult(answer(++calls, request)))),
                new GoogleMapsOptions(true, Key, TimeSpan.FromMilliseconds(200), attempts), logs.For<GoogleMapsPlaceClient>()) { Delay = (_, _) => Task.CompletedTask };
            return ((await client.LookupAsync(new Uri(Link), default)).Status, calls);
        }
        Check("resolution failure code 3 is not-found", await Run((_, _) => Json(200, "{\"entities\":[{}],\"failedRequests\":{\"0\":{\"code\":3,\"message\":\"Failed to resolve Maps URL to a place.\"}}}")) == (PlaceLookupStatus.NotFound, 1));
        Check("resolution with no entities is not-found", await Run((_, _) => Json(200, "{}")) == (PlaceLookupStatus.NotFound, 1));
        Check("resolution with two entities is ambiguous", await Run((_, _) => Json(200, "{\"entities\":[{\"place\":\"places/a\"},{\"place\":\"places/b\"}]}")) == (PlaceLookupStatus.Ambiguous, 1));
        Check("resolution 400 is invalid-url", await Run((_, _) => Json(400, "{\"error\":{\"code\":400,\"status\":\"INVALID_ARGUMENT\"}}")) == (PlaceLookupStatus.InvalidUrl, 1));
        Check("resolution 400 API_KEY_INVALID is upstream-error", (await Run((_, _) => Json(400, "{\"error\":{\"code\":400,\"status\":\"INVALID_ARGUMENT\",\"details\":[{\"reason\":\"API_KEY_INVALID\"}]}}"))).Status == PlaceLookupStatus.UpstreamError);
        Check("details 404 is not-found", await Run((n, r) => n == 1 ? Json(200, Resolved()) : Json(404, "{\"error\":{\"status\":\"NOT_FOUND\"}}")) == (PlaceLookupStatus.NotFound, 2));
        Check("resolution 429 is quota, not retried", await Run((_, _) => Json(429, "{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\"}}")) == (PlaceLookupStatus.Quota, 1));
        Check("details 429 is quota, not retried", await Run((n, _) => n == 1 ? Json(200, Resolved()) : Json(429, "{}")) == (PlaceLookupStatus.Quota, 2));
        Check("403 RESOURCE_EXHAUSTED is quota", (await Run((_, _) => Json(403, "{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\"}}"))).Status == PlaceLookupStatus.Quota);
        Check("403 PERMISSION_DENIED (key restrictions) is upstream-error, not retried", await Run((_, _) => Json(403, "{\"error\":{\"status\":\"PERMISSION_DENIED\"}}")) == (PlaceLookupStatus.UpstreamError, 1));
        Check("a hostile place resource is never requested", await Run((_, _) => Json(200, "{\"entities\":[{\"place\":\"places/../../admin\"}]}")) == (PlaceLookupStatus.UpstreamError, 1));
        Check("a place resource pointing elsewhere is never requested", await Run((_, _) => Json(200, "{\"entities\":[{\"place\":\"https://evil.example/x\"}]}")) == (PlaceLookupStatus.UpstreamError, 1));
        Check("non-JSON answer is upstream-error", (await Run((_, _) => Json(200, "<html>"))).Status == PlaceLookupStatus.UpstreamError);
        Check("oversized answer is upstream-error", (await Run((_, _) => Json(200, "{\"entities\":[{\"place\":\"places/" + new string('a', GoogleMapsPlaceClient.MaxResponseBytes) + "\"}]}"))).Status == PlaceLookupStatus.UpstreamError);
        Check("a redirect is not followed", await Run((_, _) => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/") }, Content = new StringContent("") }) == (PlaceLookupStatus.UpstreamError, 1));

        // ---- Bounded retry ----
        Check("503 then success retries once", await Run((n, r) => n == 1 ? Json(503, "{}") : r.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, Resolved()) : Json(200, Details())) == (PlaceLookupStatus.Found, 3));
        Check("500 every time stops after 3 attempts", await Run((_, _) => Json(500, "{}")) == (PlaceLookupStatus.UpstreamError, 3));
        Check("502 with a single attempt configured is not retried", await Run((_, _) => Json(502, "{}"), attempts: 1) == (PlaceLookupStatus.UpstreamError, 1));
        Check("per-item INTERNAL (code 13) is retried", await Run((n, r) => n == 1 ? Json(200, "{\"entities\":[{}],\"failedRequests\":{\"0\":{\"code\":13}}}")
            : r.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, Resolved()) : Json(200, Details())) == (PlaceLookupStatus.Found, 3));
        Check("transport failure is retried then upstream-error", await Run((_, _) => throw new HttpRequestException("fictional failure " + Key)) == (PlaceLookupStatus.UpstreamError, 3));
        // PR 866 review: a body that fails mid-read (HttpIOException, an IOException) is retried, then a typed upstream-error.
        Check("body cut short mid-read is retried then upstream-error", await Run((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new BrokenStream(new HttpIOException(HttpRequestError.ResponseEnded, "fictional premature end " + Key))) }) == (PlaceLookupStatus.UpstreamError, 3));
        Check("plain IOException mid-read is retried and can recover", await Run((n, r) => n == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream(new IOException("fictional reset"))) }
            : r.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, Resolved()) : Json(200, Details())) == (PlaceLookupStatus.Found, 3));
        {
            using var cancel = new CancellationTokenSource();
            var client = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => { cancel.Cancel(); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StreamContent(new BrokenStream(new IOException("fictional read after cancel"))) }); })),
                new GoogleMapsOptions(true, Key, TimeSpan.FromSeconds(2)), logs.For<GoogleMapsPlaceClient>()) { Delay = (_, _) => Task.CompletedTask };
            var escaped = false;
            try { await client.LookupAsync(new Uri(Link), cancel.Token); } catch (Exception error) when (error is OperationCanceledException or IOException) { escaped = true; }
            Check("a read failure after the caller cancelled is not retried", escaped);
        }
        {
            var delays = new List<TimeSpan>();
            var client = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => Task.FromResult(Json(503, "{}")))), new GoogleMapsPlaceClientTestOptions().Options, logs.For<GoogleMapsPlaceClient>())
            { Delay = (d, _) => { delays.Add(d); return Task.CompletedTask; } };
            await client.LookupAsync(new Uri(Link), default);
            Check("backoff doubles from 250 ms", delays.SequenceEqual([TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500)]));
        }

        // ---- Timeouts ----
        {
            var calls = 0;
            var slow = new GoogleMapsPlaceClient(new HttpClient(new Fake(async (_, token) => { calls++; await Task.Delay(TimeSpan.FromSeconds(10), token); return Json(200, Resolved()); })),
                new GoogleMapsOptions(true, Key, TimeSpan.FromMilliseconds(50)), logs.For<GoogleMapsPlaceClient>()) { Delay = (_, _) => Task.CompletedTask };
            var started = DateTime.UtcNow;
            Check("each attempt times out and the call ends as upstream-error", (await slow.LookupAsync(new Uri(Link), default)).Status == PlaceLookupStatus.UpstreamError && calls == 3);
            Check("timeouts are bounded", DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
            var slowForCaller = new GoogleMapsPlaceClient(new HttpClient(new Fake(async (_, token) => { await Task.Delay(TimeSpan.FromSeconds(10), token); return Json(200, "{}"); })),
                new GoogleMapsOptions(true, Key, TimeSpan.FromSeconds(5)), logs.For<GoogleMapsPlaceClient>());
            var propagated = false;
            try { await slowForCaller.LookupAsync(new Uri(Link), cancel.Token); } catch (OperationCanceledException) { propagated = true; }
            Check("the caller's cancellation is not retried", propagated);
        }
        Check("failures never log the key, link or provider message", logs.All.Count > 0 && logs.All.All(l => !l.Contains(Key) && !l.Contains("Fictional+Cafe") && !l.Contains("fictional failure")));

        // ---- Hostile details content is reduced to safe typed values ----
        {
            var hostile = "{\"id\":\"../x\",\"displayName\":{\"text\":\"Bad\\u0000Name\\u001b\"},\"websiteUri\":\"javascript:alert(1)\",\"googleMapsUri\":\"https://u:p@evil.example/\","
                + "\"location\":{\"latitude\":123,\"longitude\":\"x\"},\"utcOffsetMinutes\":99999,\"types\":[1,\"cafe\",{}],\"formattedAddress\":\"" + new string('a', 2000) + "\","
                + "\"regularOpeningHours\":{\"periods\":[{\"open\":{\"day\":9,\"hour\":1}},{\"open\":{\"day\":2,\"hour\":8,\"minute\":0}}]}}";
            var client = Client(new Fake((r, _) => Task.FromResult(r.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, Resolved()) : Json(200, hostile))), logs);
            var p = (await client.LookupAsync(new Uri(Link), default)).Place!;
            Check("hostile: id falls back to the resolved one", p.PlaceId == PlaceId);
            Check("hostile: control characters removed", p.Name == "BadName");
            Check("hostile: non-web links dropped", p.Website is null && p.GoogleMapsUri is null);
            Check("hostile: impossible coordinates and offsets dropped", p.Latitude is null && p.Longitude is null && p.UtcOffsetMinutes is null);
            Check("hostile: only string types kept", p.Types.SequenceEqual(["cafe"]));
            Check("hostile: text capped", p.FormattedAddress!.Length == 512);
            Check("hostile: invalid opening periods skipped", p.OpeningHours!.Periods.Count == 1 && p.OpeningHours.Periods[0].OpenDay == 2);
        }

        // ---- Preview service: states, missing fields, warnings, limits ----
        var clock = TimeProvider.System;
        GooglePlacePreviewService Service(IPlaceDetailsProvider provider, int perCaller = 10, int global = 60) => new(provider, new GooglePlaceLimits(perCaller, global), clock);
        var full = new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, place));
        var preview = await Service(full).PreviewAsync(Short, "staff:a", default);
        Check("preview: found with typed details and attribution", preview is { Status: "found", Place: { PlaceId: PlaceId, Attribution: "Google Maps", PriceLevel: "PRICE_LEVEL_MODERATE" } }
            && preview.Place.OpeningPeriods.Count == 2 && preview.MissingFields.Count == 0 && preview.Warnings.Count == 0);
        var sparse = place with { Website = "http://grounds.example.test/", NationalPhone = null, OpeningHours = null, BusinessStatus = "CLOSED_PERMANENTLY", PriceLevel = "PRICE_LEVEL_UNSPECIFIED", PostalAddress = null };
        preview = await Service(new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, sparse))).PreviewAsync(Link, "staff:a", default);
        Check("preview: missing fields named", preview.MissingFields.SequenceEqual(["postalAddress", "nationalPhoneNumber", "regularOpeningHours", "priceLevel"]));
        Check("preview: warnings", preview.Warnings.SequenceEqual(["closed-permanently", "no-opening-hours", "website-not-https"]) && preview.Place!.PriceLevel is null);
        Check("preview: typed only, no ratings even when Google sends them", !JsonSerializer.Serialize(preview).Contains("rating", StringComparison.OrdinalIgnoreCase));
        foreach (var status in new[] { PlaceLookupStatus.NotFound, PlaceLookupStatus.Ambiguous, PlaceLookupStatus.Quota, PlaceLookupStatus.UpstreamError, PlaceLookupStatus.InvalidUrl })
        {
            var p = await Service(new StubProvider(new PlaceLookup(status))).PreviewAsync(Link, "staff:a", default);
            Check("preview: " + status, p.Status == PlaceLookupStatuses.Wire(status) && p.Place is null && p.Message.Length > 0 && !p.Message.Contains("Fictional"));
        }
        var disabled = new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, place)) { Off = PlaceLookupStatus.Disabled };
        Check("preview: disabled before anything else", (await Service(disabled).PreviewAsync(Link, "staff:a", default)).Status == "disabled" && disabled.Calls == 0);
        var noKey = new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, place)) { Off = PlaceLookupStatus.MissingKey };
        Check("preview: missing key", (await Service(noKey).PreviewAsync(Link, "staff:a", default)).Status == "missing-key" && noKey.Calls == 0);
        var counted = new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, place));
        Check("preview: invalid link never reaches the provider", (await Service(counted).PreviewAsync("https://evil.example/maps/place/x", "staff:a", default)).Status == "invalid-url" && counted.Calls == 0);
        Check("preview: ambiguous link never reaches the provider", (await Service(counted).PreviewAsync("https://www.google.com/maps/search/cafe", "staff:a", default)).Status == "ambiguous" && counted.Calls == 0);
        var limited = Service(counted, perCaller: 2, global: 3);
        var statuses = new List<string>();
        foreach (var caller in new[] { "staff:a", "staff:a", "staff:a", "staff:b", "staff:c" }) statuses.Add((await limited.PreviewAsync(Link, caller, default)).Status);
        // D529 (PR 872 review): one overall deadline for the whole lookup; a slow provider gives a typed timeout, never a hang.
        var sluggish = new SlowProvider();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var late = await new GooglePlacePreviewService(sluggish, new GooglePlaceLimits(deadline: TimeSpan.FromMilliseconds(150)), clock).PreviewAsync(Link, "staff:slow", default);
        Check("preview: past the overall deadline is a typed timeout", late is { Status: "timeout", Place: null } && late.Message.Contains("in time") && waited.Elapsed < TimeSpan.FromSeconds(5) && sluggish.Cancelled);
        Check("preview: the default deadline is 20 s and bounded", new GooglePlaceLimits().Deadline == TimeSpan.FromSeconds(20)
            && Throws(() => new GooglePlaceLimits(deadline: TimeSpan.FromSeconds(26))) && Throws(() => new GooglePlaceLimits(deadline: TimeSpan.Zero)));
        using (var gone = new CancellationTokenSource())
        {
            gone.CancelAfter(50);
            var abandoned = false;
            try { await new GooglePlacePreviewService(new SlowProvider(), new GooglePlaceLimits(), clock).PreviewAsync(Link, "staff:gone", gone.Token); }
            catch (OperationCanceledException) { abandoned = true; }
            Check("preview: a caller that went away is not reported as a Google timeout", abandoned);
        }
        // D530 (issue 825): a re-run check, apply or link by Place ID has the same overall deadline.
        var slowDetails = new SlowProvider();
        waited.Restart();
        var lateDetails = await new GooglePlacePreviewService(slowDetails, new GooglePlaceLimits(deadline: TimeSpan.FromMilliseconds(150)), clock).DetailsAsync(PlaceId, default);
        Check("details by id: past the overall deadline is a typed timeout", lateDetails.Status == PlaceLookupStatus.Timeout && waited.Elapsed < TimeSpan.FromSeconds(5) && slowDetails.Cancelled);
        using (var gone = new CancellationTokenSource())
        {
            gone.CancelAfter(50);
            var abandoned = false;
            try { await new GooglePlacePreviewService(new SlowProvider(), new GooglePlaceLimits(), clock).DetailsAsync(PlaceId, gone.Token); }
            catch (OperationCanceledException) { abandoned = true; }
            Check("details by id: a caller that went away is not a timeout", abandoned);
        }
        Check("details by id: off asks nothing", (await Service(new StubProvider(new PlaceLookup(PlaceLookupStatus.Found, place)) { Off = PlaceLookupStatus.Disabled }).DetailsAsync(PlaceId, default)).Status
            == PlaceLookupStatus.Disabled);
        Check("details by id: a timeout is recorded as an error", PlaceRechecks.Failure(PlaceLookupStatus.Timeout) == PlaceCheckOutcome.Error);
        static bool Throws(Action action) { try { action(); return false; } catch (ArgumentOutOfRangeException) { return true; } }
        Check("preview: per-caller then global rate limits", statuses.SequenceEqual(["found", "found", "rate-limited", "found", "rate-limited"]) && counted.Calls == 3);

        // ---- Configuration: off by default, registered with the API's providers ----
        IServiceProvider Provider(Dictionary<string, string?> values)
        {
            var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton(TimeProvider.System);
            services.AddSwoovrGooglePlaces(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
            return services.BuildServiceProvider();
        }
        Check("config: disabled by default", Provider([]).GetRequiredService<IPlaceDetailsProvider>().Unavailable == PlaceLookupStatus.Disabled);
        Check("config: enabled without a key is missing-key", Provider(new() { ["GoogleMaps:Enabled"] = "true" }).GetRequiredService<IPlaceDetailsProvider>().Unavailable == PlaceLookupStatus.MissingKey);
        Check("config: enabled with a key is ready", Provider(new() { ["GoogleMaps:Enabled"] = "true", ["GoogleMaps:ApiKey"] = Key }).GetRequiredService<IPlaceDetailsProvider>().Unavailable is null);
        Check("config: the registered options are redacted", Provider(new() { ["GoogleMaps:Enabled"] = "true", ["GoogleMaps:ApiKey"] = Key }).GetRequiredService<GoogleMapsOptions>().ToString().Contains("key=set"));

        Console.WriteLine($"PASS: {count} Google Maps place provider checks (fake HTTP; no outbound request).");
    }

    static GoogleMapsPlaceClient Client(Fake fake, Logs logs) =>
        new(new HttpClient(fake), new GoogleMapsOptions(true, Key, TimeSpan.FromSeconds(2)), logs.For<GoogleMapsPlaceClient>()) { Delay = (_, _) => Task.CompletedTask };

    static string Resolved() => "{\"entities\":[{\"place\":\"places/" + PlaceId + "\"}],\"saveToMapsUrl\":\"https://www.google.com/maps/@?api=1\"}";

    static string Details() => """
        {"id":"ChIJFictionalPlace_0001-x","displayName":{"text":"Fictional Grounds Café","languageCode":"en"},"primaryType":"cafe",
         "types":["cafe","food","establishment"],"formattedAddress":"7 Fictional St, Adelaide SA 5000, Australia",
         "addressComponents":[{"longText":"Adelaide","shortText":"Adelaide","types":["locality","political"],"languageCode":"en"},
                              {"longText":"South Australia","shortText":"SA","types":["administrative_area_level_1"]}],
         "postalAddress":{"regionCode":"AU","languageCode":"en","postalCode":"5000","administrativeArea":"SA","locality":"Adelaide","addressLines":["7 Fictional St"]},
         "location":{"latitude":-34.9285,"longitude":138.6007},"internationalPhoneNumber":"+61 8 0000 0000","nationalPhoneNumber":"(08) 0000 0000",
         "websiteUri":"https://grounds.example.test/","regularOpeningHours":{"openNow":true,"periods":[{"open":{"day":1,"hour":7,"minute":0},"close":{"day":1,"hour":15,"minute":30}},
         {"open":{"day":0,"hour":0,"minute":0}}],"weekdayDescriptions":["Monday: 7:00 AM – 3:30 PM"]},"businessStatus":"OPERATIONAL","priceLevel":"PRICE_LEVEL_MODERATE",
         "googleMapsUri":"https://maps.google.com/?cid=1","utcOffsetMinutes":630,"rating":4.9,"userRatingCount":12}
        """;

    static HttpResponseMessage Json(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    sealed class GoogleMapsPlaceClientTestOptions { public GoogleMapsOptions Options { get; } = new(true, Key, TimeSpan.FromMilliseconds(200)); }

    sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    /// <summary>A response body that fails on the first read.</summary>
    sealed class BrokenStream(Exception failure) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw failure;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException<int>(failure);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException<int>(failure);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    sealed class SlowProvider : IPlaceDetailsProvider
    {
        public bool Cancelled { get; private set; }
        public PlaceLookupStatus? Unavailable => null;
        public async Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return new(PlaceLookupStatus.NotFound);
        }
        public Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken) => LookupAsync(new Uri("https://maps.app.goo.gl/x"), cancellationToken);
    }

    sealed class StubProvider(PlaceLookup answer) : IPlaceDetailsProvider
    {
        public int Calls { get; private set; }
        public PlaceLookupStatus? Off { get; init; }
        public PlaceLookupStatus? Unavailable => Off;
        public Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken) { Calls++; return Task.FromResult(answer); }
        public Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken) { Calls++; return Task.FromResult(answer); }
    }

    sealed class Logs
    {
        public List<string> All { get; } = [];
        public ILogger<T> For<T>() => new Logger<T>(this);
        sealed class Logger<T>(Logs sink) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => sink.All.Add(formatter(state, exception) + (exception?.ToString() ?? ""));
        }
    }
}
