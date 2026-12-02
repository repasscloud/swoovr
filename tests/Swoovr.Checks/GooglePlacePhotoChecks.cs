using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Media;
using Swoovr.Api.Places;
using Swoovr.Domain;
using Swoovr.Infrastructure.Places;

/// <summary>
/// D532 (issue 828): Google place photos against a fake HTTP handler, with mocked provider media. Details list up to ten photo
/// references with sizes and attributions (hostile ones skipped); getMedia is asked with bounded sizes and skipHttpRedirect,
/// the key only in its header; the photoUri it answers with is fetched only on Google's photo host (https, default port, no
/// user info), never with the key and never following a redirect; expired names, quota, oversized and non-image answers are
/// typed outcomes; preview tokens are opaque, caller-bound, expiring and tamper-proof; the photo service enforces rate limits
/// and one deadline; nothing logs the key, a photo name or its address. Fictional key, places and photographers only.
/// </summary>
static class GooglePlacePhotoChecks
{
    const string Key = "fictional-maps-key-never-log-photos-9Lk";
    const string PlaceId = "ChIJFictionalPhotoPlace_01";
    const string PhotoRef = "AUc7FictionalPhotoRef_0001-xyz";
    static string Name(int i = 1) => $"places/{PlaceId}/photos/{PhotoRef}{i}";
    const string MediaUri = "https://lh3.googleusercontent.com/place-photos/FictionalMediaPath=s320";

    public static async Task Run()
    {
        var count = 0; void Check(string name, bool ok) { if (!ok) throw new Exception("Google place photos: " + name); count++; }
        var logs = new List<string>();

        // ---- Names, hosts and attribution text ----
        Check("photo name accepted", GooglePlacePhotos.IsPhotoName(Name()));
        foreach (var bad in new[] { null, "", "places/x", "places/a/photos/", "places/a/photos/b/c", "places/../photos/x", "https://lh3.googleusercontent.com/x", "places/a/photos/b?c=1" })
            Check("photo name refused " + bad, !GooglePlacePhotos.IsPhotoName(bad));
        foreach (var good in new[] { MediaUri, "https://lh5.googleusercontent.com/p/x" })
            Check("media host accepted " + good, GooglePlacePhotos.IsMediaHost(new Uri(good)));
        foreach (var bad in new[] { "http://lh3.googleusercontent.com/x", "https://lh3.googleusercontent.com:8443/x", "https://u:p@lh3.googleusercontent.com/x",
                     "https://evil.example/x", "https://lh3.googleusercontent.com.evil.example/x", "https://googleusercontent.com/x", "https://lh9.googleusercontent.com/x",
                     "https://127.0.0.1/x", "https://169.254.169.254/latest/meta-data", "file:///etc/passwd" })
            Check("media host refused " + bad, !GooglePlacePhotos.IsMediaHost(new Uri(bad)));
        Check("cover attribution names the photographers and Google Maps", GooglePlacePhotos.CoverAttribution(["Fictional Photographer", "Second Fictional"]) == "Photo: Fictional Photographer, Second Fictional · Google Maps"
            && GooglePlacePhotos.CoverAttribution([]) == "Photo: Google Maps" && GooglePlacePhotos.CoverAttribution([new string('n', 400)]).Length == PlacePhotoPolicy.CreditMax);

        // ---- Details: up to ten photos, typed; hostile ones skipped ----
        var photos = string.Join(",", Enumerable.Range(1, 12).Select(i =>
            $"{{\"name\":\"{Name(i)}\",\"widthPx\":{1000 + i},\"heightPx\":750,\"authorAttributions\":[{{\"displayName\":\"Fictional Photographer {i}\",\"uri\":\"https://maps.google.com/maps/contrib/1\",\"photoUri\":\"https://lh3.googleusercontent.com/a/x\"}}]}}"));
        var hostile = "{\"name\":\"places/OtherPlace/photos/x1\",\"widthPx\":10,\"heightPx\":10},{\"name\":\"" + Name(99) + "\",\"widthPx\":0,\"heightPx\":10},"
            + "{\"name\":\"" + Name(98) + "\",\"widthPx\":10,\"heightPx\":10,\"authorAttributions\":[{\"displayName\":\"Bad\\u0000Name\",\"uri\":\"javascript:alert(1)\"}]},";
        var details = "{\"id\":\"" + PlaceId + "\",\"displayName\":{\"text\":\"Fictional Photo Café\"},\"photos\":[" + hostile + photos + "]}";
        var requests = new List<HttpRequestMessage>();
        var client = Client(new Fake((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(request.RequestUri!.Host == "mapstools.googleapis.com" ? Json(200, "{\"entities\":[{\"place\":\"places/" + PlaceId + "\"}]}") : Json(200, details));
        }), logs);
        var found = await client.LookupAsync(new Uri("https://maps.app.goo.gl/FictionalPhotoToken"), default);
        var list = found.Place!.Photos!;
        Check("details: at most ten photos", list.Count == GooglePlacePhotos.MaxPhotos);
        Check("details: another place's photo and a sizeless one are skipped", list.All(p => p.Name.StartsWith($"places/{PlaceId}/photos/", StringComparison.Ordinal)) && list.All(p => p.Width > 0 && p.Height > 0));
        Check("details: a hostile attribution is cleaned (no control characters, no javascript: link)", list[0] is { Name: var n0, Authors: [{ Name: "BadName", Uri: null }] } && n0 == Name(98));
        Check("details: sizes and photographers typed", list[1] is { Width: 1001, Height: 750, Authors: [{ Name: "Fictional Photographer 1", Uri: "https://maps.google.com/maps/contrib/1" }] });
        Check("details: the field mask asks for photos", requests[1].Headers.GetValues("X-Goog-FieldMask").Single().EndsWith(",photos", StringComparison.Ordinal));

        // ---- getMedia then the bytes ----
        var jpeg = MediaChecks.SyntheticJpeg(320, 240);
        var sent = new List<(Uri Uri, string? Key)>();
        Func<HttpRequestMessage, HttpResponseMessage>? answer = null;
        var media = Client(new Fake((request, _) =>
        {
            sent.Add((request.RequestUri!, request.Headers.TryGetValues("X-Goog-Api-Key", out var k) ? k.Single() : null));
            return Task.FromResult(answer!(request));
        }), logs);
        HttpResponseMessage Located(string uri) => Json(200, "{\"name\":\"" + Name() + "/media\",\"photoUri\":\"" + uri + "\"}");
        answer = r => r.RequestUri!.Host == "places.googleapis.com" ? Located(MediaUri) : Bytes(jpeg);
        var ok = await media.MediaAsync(Name(), GooglePlacePhotos.ThumbSide, default);
        Check("media: found, typed from the bytes", ok is { Status: PlaceLookupStatus.Found, ContentType: "image/jpeg" } && ok.Data!.SequenceEqual(jpeg));
        Check("media: getMedia with bounded sizes and skipHttpRedirect", sent.Count == 2 && sent[0].Uri.AbsoluteUri == $"https://places.googleapis.com/v1/{Name()}/media?maxWidthPx=320&maxHeightPx=320&skipHttpRedirect=true");
        Check("media: the key goes to Places only, never to the photo host", sent[0].Key == Key && sent[1].Key is null && sent[1].Uri.AbsoluteUri == MediaUri);
        async Task<(PlaceLookupStatus Status, int Calls)> Media(Func<HttpRequestMessage, HttpResponseMessage> respond, string name = "", int side = 320)
        {
            sent.Clear(); answer = respond;
            return ((await media.MediaAsync(name.Length == 0 ? Name() : name, side, default)).Status, sent.Count);
        }
        foreach (var hostileUri in new[] { "https://evil.example/x.jpg", "http://lh3.googleusercontent.com/x", "https://lh3.googleusercontent.com.evil.example/x", "https://127.0.0.1/x", "not a uri" })
            Check("media: a photoUri off the allowed host is never fetched: " + hostileUri, await Media(r => Located(hostileUri)) == (PlaceLookupStatus.UpstreamError, 1));
        Check("media: an expired name (400) is not-found", await Media(_ => Json(400, "{\"error\":{\"status\":\"INVALID_ARGUMENT\"}}")) == (PlaceLookupStatus.NotFound, 1));
        Check("media: an expired name (404) is not-found", await Media(_ => Json(404, "{}")) == (PlaceLookupStatus.NotFound, 1));
        Check("media: quota is not retried", await Media(_ => Json(429, "{}")) == (PlaceLookupStatus.Quota, 1));
        Check("media: a redirect from the photo host is not followed", await Media(r => r.RequestUri!.Host == "places.googleapis.com" ? Located(MediaUri)
            : new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/") }, Content = new StringContent("") }) == (PlaceLookupStatus.UpstreamError, 2));
        Check("media: a non-image answer is refused", await Media(r => r.RequestUri!.Host == "places.googleapis.com" ? Located(MediaUri) : Bytes("<html>"u8.ToArray())) == (PlaceLookupStatus.UpstreamError, 2));
        Check("media: an oversized answer is refused", await Media(r => r.RequestUri!.Host == "places.googleapis.com" ? Located(MediaUri)
            : Bytes(jpeg.Concat(new byte[GoogleMapsPlaceClient.MaxPhotoBytes]).ToArray())) == (PlaceLookupStatus.UpstreamError, 2));
        Check("media: 503 from the photo host is retried", await Media(r => r.RequestUri!.Host == "places.googleapis.com" ? Located(MediaUri)
            : sent.Count(x => x.Uri.Host != "places.googleapis.com") == 1 ? Json(503, "{}") : Bytes(jpeg)) == (PlaceLookupStatus.Found, 3));
        Check("media: a bad photo name never reaches Google", await Media(_ => throw new Exception("must not be called"), name: "places/../admin") == (PlaceLookupStatus.InvalidUrl, 0));
        Check("media: an unbounded size is refused", await Media(_ => throw new Exception("must not be called"), side: 5000) == (PlaceLookupStatus.InvalidUrl, 0));
        var off = new GoogleMapsPlaceClient(new HttpClient(new Fake((_, _) => throw new Exception("must not be called"))), new GoogleMapsOptions(false, Key), new ListLogger(logs));
        Check("media: disabled answers without a request", (await off.MediaAsync(Name(), 320, default)).Status == PlaceLookupStatus.Disabled);
        Check("media: logs hold no key, photo name or address", logs.Count > 0 && logs.All(l => !l.Contains(Key) && !l.Contains(PhotoRef) && !l.Contains("FictionalMediaPath") && !l.Contains("evil.example")));

        // ---- Preview tokens ----
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Media:LinkKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()) }).Build();
        var links = new MediaLinks(config, new Founders(null!, config, null!, NullLogger<Founders>.Instance));
        var tokens = new GooglePlacePhotoTokens(links, clock);
        var photo = new ProviderPlacePhoto(Name(), 1200, 900, [new ProviderPhotoAuthor("Fictional Photographer", null)]);
        var token = tokens.Issue(photo, "staff:a")!;
        Check("token: opaque (no photo name, place or reference inside)", token.Length < GooglePlacePhotoTokens.MaxLength && !token.Contains(PlaceId) && !token.Contains(PhotoRef)
            && !Encoding.UTF8.GetString(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + new string('=', (4 - token.Length % 4) % 4))).Contains(PhotoRef));
        Check("token: reads back for its caller", tokens.Read(token, "staff:a") is { Name: var name, Authors: ["Fictional Photographer"] } && name == Name());
        Check("token: another caller can't use it", tokens.Read(token, "staff:b") is null);
        Check("token: a changed token reads as nothing", tokens.Read(token[..^2] + (token[^2] == 'A' ? "BA" : "AA"), "staff:a") is null && tokens.Read("not-a-token", "staff:a") is null
            && tokens.Read(token + "!", "staff:a") is null);
        clock.Now += GooglePlacePhotoTokens.Lifetime + TimeSpan.FromSeconds(1);
        Check("token: expires after 15 minutes", tokens.Read(token, "staff:a") is null);
        clock.Now -= GooglePlacePhotoTokens.Lifetime + TimeSpan.FromSeconds(1);

        // ---- The photo service: token, limits, deadline ----
        var stub = new StubPhotos(new PlacePhotoMedia(PlaceLookupStatus.Found, jpeg, "image/jpeg"));
        var service = new GooglePlacePhotoService(stub, tokens, new GooglePlacePhotoLimits(2, 3));
        Check("service: found", (await service.FetchAsync(token, 320, "staff:a", default)) is { Status: PlaceLookupStatus.Found, Media.ContentType: "image/jpeg", Reference.Authors: ["Fictional Photographer"] }
            && stub.Names.Single() == Name() && stub.Sides.Single() == 320);
        Check("service: an unknown token is an expired photo, without a provider call", (await service.FetchAsync("x" + token, 320, "staff:a", default)).Status == PlaceLookupStatus.NotFound && stub.Names.Count == 1);
        Check("service: per-caller limit", (await service.FetchAsync(token, 320, "staff:a", default)).Status == PlaceLookupStatus.Found
            && (await service.FetchAsync(token, 320, "staff:a", default)).Status == PlaceLookupStatus.RateLimited);
        var other = tokens.Issue(photo, "staff:b")!;
        Check("service: global limit", (await service.FetchAsync(other, 320, "staff:b", default)).Status == PlaceLookupStatus.Found
            && (await service.FetchAsync(other, 320, "staff:b", default)).Status == PlaceLookupStatus.RateLimited);
        var slow = new GooglePlacePhotoService(new StubPhotos(null), tokens, new GooglePlacePhotoLimits(deadline: TimeSpan.FromMilliseconds(100)));
        Check("service: past the deadline is a typed timeout", (await slow.FetchAsync(token, 320, "staff:a", default)).Status == PlaceLookupStatus.Timeout);
        Check("service: the default deadline is 8 s", new GooglePlacePhotoLimits().Deadline == TimeSpan.FromSeconds(8));
        var disabled = new GooglePlacePhotoService(new UnavailablePlacePhotoProvider(), tokens, new GooglePlacePhotoLimits());
        Check("service: disabled provider", (await disabled.FetchAsync(token, 320, "staff:a", default)).Status == PlaceLookupStatus.Disabled);

        // ---- The preview lists photos as tokens ----
        var preview = await new GooglePlacePreviewService(new StubPlace(new PlaceLookup(PlaceLookupStatus.Found, found.Place)), new GooglePlaceLimits(), clock, tokens)
            .PreviewAsync("https://maps.app.goo.gl/FictionalPhotoToken", "staff:a", default);
        var json = JsonSerializer.Serialize(preview);
        Check("preview: ten photos as tokens with sizes and photographers", preview.Place!.Photos is { Count: 10 } shown && shown[1] is { Width: 1001, Height: 750, Authors: [{ Name: "Fictional Photographer 1" }] }
            && shown.All(p => tokens.Read(p.Token, "staff:a") is not null));
        Check("preview: no photo name or media address anywhere in it", !json.Contains(PhotoRef) && !json.Contains("/photos/") && !json.Contains("googleusercontent"));
        Check("preview: without a token service no photos are listed", (await new GooglePlacePreviewService(new StubPlace(new PlaceLookup(PlaceLookupStatus.Found, found.Place)), new GooglePlaceLimits(), clock)
            .PreviewAsync("https://maps.app.goo.gl/FictionalPhotoToken", "staff:a", default)).Place!.Photos is { Count: 0 });

        Console.WriteLine($"PASS: {count} Google place photo checks (mocked provider media; no outbound request).");
    }

    static GoogleMapsPlaceClient Client(Fake fake, List<string> logs) =>
        new(new HttpClient(fake), new GoogleMapsOptions(true, Key, TimeSpan.FromSeconds(2)), new ListLogger(logs)) { Delay = (_, _) => Task.CompletedTask };

    static HttpResponseMessage Json(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    static HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class StubPhotos(PlacePhotoMedia? answer) : IPlacePhotoProvider
    {
        public List<string> Names { get; } = [];
        public List<int> Sides { get; } = [];
        public PlaceLookupStatus? Unavailable => null;
        public async Task<PlacePhotoMedia> MediaAsync(string photoName, int maxSide, CancellationToken cancellationToken)
        {
            Names.Add(photoName); Sides.Add(maxSide);
            if (answer is null) await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);
            return answer!;
        }
    }

    sealed class StubPlace(PlaceLookup answer) : IPlaceDetailsProvider
    {
        public PlaceLookupStatus? Unavailable => null;
        public Task<PlaceLookup> LookupAsync(Uri mapsLink, CancellationToken cancellationToken) => Task.FromResult(answer);
        public Task<PlaceLookup> DetailsAsync(string placeId, CancellationToken cancellationToken) => Task.FromResult(answer);
    }

    sealed class ListLogger(List<string> sink) : ILogger<GoogleMapsPlaceClient>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => sink.Add(formatter(state, exception));
    }
}
