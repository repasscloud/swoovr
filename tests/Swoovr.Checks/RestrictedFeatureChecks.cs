using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Swoovr.Api.Accounts;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// D495 (#197): a <c>403 restricted</c> names the paused feature (<c>limit</c>) and the end date (<c>until</c>) at every
/// endpoint that refuses for a restriction, the client reads them, and the web says which feature is paused and until
/// when, in the account notice's words, with the link to Notices. The restriction notice shows in the banner slot too.
/// </summary>
static class RestrictedFeatureChecks
{
    public static async Task Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Restricted feature check failed: " + what); checks++; }
        var until = new DateTimeOffset(2026, 12, 11, 9, 30, 0, TimeSpan.Zero);

        // The API's problem, on the wire, as the endpoints send it.
        async Task<JsonElement> Wire(IResult result)
        {
            var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
            context.Response.Body = new MemoryStream();
            await result.ExecuteAsync(context);
            Expect(context.Response.StatusCode == 403, "a restricted problem is a 403");
            context.Response.Body.Position = 0;
            return JsonDocument.Parse(context.Response.Body).RootElement.Clone();
        }
        var dated = new Enforcement(false, false, false, false, true, Restricted: true, RestrictedUntil: until);
        var messages = await Wire(AccountEndpoints.RestrictedProblem(dated, "messages", "You can't send messages right now."));
        Expect(messages.GetProperty("code").GetString() == ProblemCodes.Restricted && messages.GetProperty("title").GetString() == "You can't send messages right now.",
            "the code and title stay as they were");
        Expect(messages.GetProperty("limit").GetString() == "messages", "limit names the paused feature");
        Expect(messages.GetProperty("until").ValueKind == JsonValueKind.String && messages.GetProperty("until").GetDateTimeOffset() == until, "until is the ISO end date");
        var open = await Wire(AccountEndpoints.RestrictedProblem(dated with { RestrictedUntil = null }, "photos", "You can't add photos right now."));
        Expect(open.GetProperty("limit").GetString() == "photos" && open.GetProperty("until").ValueKind == JsonValueKind.Null, "an open-ended restriction sends until: null");
        // The end date is the one GET /api/me gives (Enforcement.RestrictedUntil), from the member's restrictions.
        var sanction = new Sanction { Kind = SanctionKind.Restriction, StartsAt = until.AddDays(-7), EndsAt = until, NoNewRequests = true };
        var live = Enforcement.For([sanction], until.AddDays(-1));
        var requests = await Wire(AccountEndpoints.RestrictedProblem(live, "requests", "You can't send new requests right now."));
        Expect(requests.GetProperty("limit").GetString() == "requests" && requests.GetProperty("until").GetDateTimeOffset() == live.RestrictedUntil && live.Limits.SequenceEqual(["requests"]),
            "until matches the account's restrictedUntil");

        // Every restriction refusal in the API goes through the one helper, and names the feature its own check pauses.
        var families = new Dictionary<string, HashSet<string>>();
        var flag = new Regex(@"Enforcement\.(NoMessages|NoPhotoUploads|NoNewRequests|HiddenFromDiscovery)\)\s*(?://.*\n\s*)?return RestrictedProblem\(current\.Enforcement, ""(\w+)""");
        var limitFor = new Dictionary<string, string> { ["NoMessages"] = "messages", ["NoPhotoUploads"] = "photos", ["NoNewRequests"] = "requests", ["HiddenFromDiscovery"] = "discovery" };
        foreach (var file in Directory.EnumerateFiles("src/Swoovr.Api", "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (name != "AccountEndpoints.cs")
                Expect(!text.Contains("ProblemCodes.Restricted"), name + ": a restricted 403 uses RestrictedProblem, so it carries limit and until");
            var calls = Regex.Matches(text, @"RestrictedProblem\(").Count - (name == "AccountEndpoints.cs" ? 1 : 0);
            var matched = flag.Matches(text);
            Expect(matched.Count == calls, name + ": each RestrictedProblem follows the restriction check it answers");
            foreach (Match m in matched)
            {
                Expect(limitFor[m.Groups[1].Value] == m.Groups[2].Value, $"{name}: {m.Groups[1].Value} answers limit {m.Groups[2].Value}");
                (families.TryGetValue(name, out var set) ? set : families[name] = []).Add(m.Groups[2].Value);
            }
        }
        // D533 (issue 838): a request's introduction is message-like text, so a messages restriction refuses it too.
        Expect(families.GetValueOrDefault("RequestEndpoints.cs")?.SetEquals(["requests", "messages"]) == true, "requests: POST /api/requests (and its introduction: messages)");
        Expect(families.GetValueOrDefault("MessagingEndpoints.cs")?.SetEquals(["messages", "photos"]) == true, "messages and chat photos: conversations, messages, photos");
        Expect(new[] { "MessagingEndpoints.Location.cs", "MessagingEndpoints.Meetups.cs", "MessagingEndpoints.AlbumRequests.cs" }.All(f => families.GetValueOrDefault(f)?.SetEquals(["messages"]) == true),
            "messages: locations, meet-ups, album requests");
        Expect(families.GetValueOrDefault("MessagingEndpoints.AlbumShares.cs")?.SetEquals(["messages", "photos"]) == true, "album shares: messages and photos");
        Expect(families.GetValueOrDefault("MediaEndpoints.cs")?.SetEquals(["photos"]) == true, "profile photos: POST /api/me/photos");
        Expect(families.GetValueOrDefault("PhotoVerificationEndpoints.cs")?.SetEquals(["photos"]) == true, "photo verification upload");

        // The client reads limit and until from the problem, and falls back to nulls when they're absent.
        async Task<ApiResult<MessageView>> Send(string body, string type = "application/problem+json")
        {
            var http = new HttpClient(new Fake(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(body, Encoding.UTF8, type) })) { BaseAddress = new("https://web.example.invalid/bff/") };
            return await new MemberClient(http).SendMessageAsync(Guid.NewGuid(), "Fictional hello");
        }
        var read = await Send(messages.GetRawText());
        Expect(read.Code == ProblemCodes.Restricted && read.Restriction == new RestrictedFeatureProblem("messages", until), "the client reads limit and until");
        var bare = await Send("""{"status":403,"title":"You can't send messages right now.","code":"restricted"}""");
        Expect(bare.Code == ProblemCodes.Restricted && bare.Restriction == new RestrictedFeatureProblem(null, null), "an older API: restricted with no limit or until");
        var other = await Send("""{"status":403,"code":"not-available","limit":"messages"}""");
        Expect(other.Code == ProblemCodes.NotAvailable && other.Restriction is null, "only a restricted problem carries a restriction");
        var odd = await Send("""{"status":403,"code":"restricted","limit":7,"until":"soon"}""");
        Expect(odd.Restriction == new RestrictedFeatureProblem(null, null), "malformed fields read as absent");

        // The member's words: the paused feature and the end date, as in the account notice.
        Expect(MemberText.RestrictedFeature("messages", until) == "Sending messages is paused until 11 December 2026.", "messages, dated");
        Expect(MemberText.RestrictedFeature("requests", until) == "Sending new requests is paused until 11 December 2026.", "requests, dated");
        Expect(MemberText.RestrictedFeature("photos", until) == "Adding photos is paused until 11 December 2026.", "photos, dated");
        Expect(MemberText.RestrictedFeature("discovery", until) == "Showing you in Explore is paused until 11 December 2026.", "discovery, dated");
        Expect(MemberText.RestrictedFeature("messages", null) == "Sending messages is paused while your account is restricted.", "open-ended");
        Expect(MemberText.RestrictedFeature(null, until) == "This is paused until 11 December 2026." && MemberText.RestrictedFeature("unknown", null) == "This is paused while your account is restricted.",
            "a missing or unknown feature still reads as a sentence");
        Expect(MemberText.RestrictionNotice(["messages"], until).Contains("sending messages is paused") && MemberText.RestrictionNotice(["messages"], until).Contains("until 11 December 2026"),
            "the same words as the account notice");
        Expect(MemberText.RequestProblem(ProblemCodes.Restricted, new("requests", until)) == "Sending new requests is paused until 11 December 2026."
            && MemberText.RequestProblem(ProblemCodes.Restricted) == "Sending new requests is paused while your account is restricted."
            && MemberText.RequestProblem(null) == "That request couldn't be sent.", "a refused request says it's paused, not that it couldn't be sent");
        Expect(MemberText.NoticesPath == "/me/notices" && MemberText.NoticesLink == "Read the notice", "the Notices link, as on the account page");

        // The web uses it wherever a restricted 403 can come back, with the link, and shows the banner for "restricted" only.
        string Web(string path) => File.ReadAllText("src/Swoovr.Web.Client/" + path);
        foreach (var (panel, status) in new[] { ("Profiles/PersonPanel.razor", "messageStatus"), ("Profiles/PersonPanel.razor", "connectStatus"), ("Messaging/ConversationPanel.razor", "status"),
                     ("Profiles/PhotosPanel.razor", "status"), ("Profiles/AlbumPanel.razor", "status"), ("Travel/TravelPanel.razor", "visitorStatus"), ("Account/PhotoVerificationPanel.razor", "messageCode") })
            Expect(Web(panel).Contains($"<RestrictedNoticeLink Status=\"@{status}\" />"), $"{panel}: the Notices link beside {status}");
        var conversation = Web("Messaging/ConversationPanel.razor");
        Expect(Regex.Matches(conversation, @"if \(Paused\(result, ""(messages|photos)""\)\) return;").Count == 8, "the chat's message, photo, library, album, share, location, meet-up and bot-card (D507) sends");
        Expect(!conversation.Contains("\"You can't send messages right now.\"") && !Web("Profiles/PersonPanel.razor").Contains("\"You can't send messages right now.\""), "no generic restricted wording left");
        foreach (var panel in new[] { "Profiles/PersonPanel.razor", "Profiles/PhotosPanel.razor", "Profiles/AlbumPanel.razor", "Account/PhotoVerificationPanel.razor" })
            Expect(Web(panel).Contains("MemberText.RestrictedFeature(") || Web(panel).Contains("MemberText.RequestProblem(result.Code, result.Restriction)"), panel + ": the tailored wording");
        var banner = Web("Account/RestrictionBanner.razor");
        Expect(banner.Contains("me is { AccountState: \"restricted\" }") && banner.Contains("MemberText.RestrictionNotice(me.RestrictionLimits, me.RestrictedUntil)")
            && banner.Contains("class=\"site-banner\"") && !banner.Contains("button"), "the banner: restricted only, the notice's words, the banner slot, not dismissible");
        // PR 752 review: the banner follows the account state while the page is open (lifted, ended or newly imposed).
        Expect(banner.Contains("new PeriodicTimer(UnreadNotifications.Interval)") && Web("Notifications/UnreadNotifications.cs").Contains("Interval = TimeSpan.FromSeconds(30)"), "refreshed on the badges' 30-second rhythm");
        Expect(banner.Contains("[JSInvokable]") && banner.Contains("public Task Visible()") && banner.Contains("SwoovrAccountState.watch"), "refreshed when the tab is visible again");
        Expect(banner.Contains("RestrictedUntil: { } until") && banner.Contains("EndTimerCap") && banner.Contains("EndTimerCap = TimeSpan.FromHours(24)"),
            "one read just after the known end date, capped at a day");
        Expect(banner.Contains("IAsyncDisposable") && banner.Contains("stop.Cancel()") && banner.Contains("ending?.Dispose()") && banner.Contains("SwoovrAccountState.unwatch") && banner.Contains("self?.Dispose()"),
            "timers, the poll and the tab listener stop with the banner");
        var liveCounts = File.ReadAllText("src/Swoovr.Web/wwwroot/live-counts.js");
        Expect(liveCounts.Contains("window.SwoovrAccountState") && liveCounts.Contains("if (id !== accountId) return;"), "a gone banner never unwatches its replacement");
        var layout = File.ReadAllText("src/Swoovr.Web/Components/Layout/MainLayout.razor");
        Expect(layout.IndexOf("RestrictionBanner", StringComparison.Ordinal) is > 0 and var at && at < layout.IndexOf("data-site-banner", StringComparison.Ordinal),
            "DEFAULT: the restriction notice comes first, with the site banner below it");
        Console.WriteLine($"PASS: restricted feature wording (D495, {checks} checks).");
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(send(request));
    }
}
