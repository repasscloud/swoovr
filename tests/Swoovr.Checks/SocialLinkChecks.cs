using Swoovr.Domain;

/// <summary>
/// Issue 818 (D539) without a database: every one of the 48 platform × mode cells of the CONFIRMED matrix, the default
/// visibility per mode, strict canonicalisation and refusal per platform (malicious and deceptive URLs, other schemes,
/// credentials, ports, shorteners, redirects, injection), website rules, the viewer decision for every visibility, ID
/// Verified gating at read time, and the Contracts copy of the platform and reason lists.
/// </summary>
static class SocialLinkChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Social link check failed: " + what); checks++; }

        // CONFIRMED matrix (issue 818): Yes/No for Dating, Friends, Activities, Business.
        var matrix = new Dictionary<string, bool[]>
        {
            ["instagram"] = [true, true, true, true], ["facebook"] = [true, true, true, true], ["tiktok"] = [true, true, true, true],
            ["snapchat"] = [true, true, true, false], ["linkedin"] = [false, true, false, true], ["github"] = [false, false, false, true],
            ["personal-website"] = [false, true, true, true], ["company-website"] = [false, false, false, true], ["youtube"] = [true, true, true, true],
            ["threads"] = [true, true, true, true], ["bluesky"] = [true, true, true, true], ["x"] = [true, true, true, true],
        };
        Expect(SocialLinkPolicy.Platforms.Count == 12 && SocialLinkPolicy.Platforms.Select(p => p.Id).ToHashSet().SetEquals(matrix.Keys), "exactly the twelve platforms");
        var modes = new[] { "dating", "friends", "activities", "business" };
        var cells = 0;
        foreach (var (platform, row) in matrix)
            for (var i = 0; i < 4; i++) { Expect(SocialLinkPolicy.Allowed(platform, modes[i]) == row[i], $"{platform} in {modes[i]} is {(row[i] ? "Yes" : "No")}"); cells++; }
        Expect(cells == 48, "all 48 cells checked");
        Expect(!SocialLinkPolicy.Allowed("myspace", "friends") && !SocialLinkPolicy.Allowed("instagram", "travel") && !SocialLinkPolicy.Allowed(null, "friends"), "no other platform or mode");
        Expect(SocialLinkPolicy.Platforms.Where(p => p.Website).Select(p => p.Id).OrderBy(x => x).SequenceEqual(["company-website", "personal-website"]), "two website kinds");
        Expect(SocialLinkPolicy.DefaultVisibility("dating") == SocialLinkVisibility.Connections && SocialLinkPolicy.DefaultVisibility("friends") == SocialLinkVisibility.Connections
            && SocialLinkPolicy.DefaultVisibility("activities") == SocialLinkVisibility.Connections && SocialLinkPolicy.DefaultVisibility("business") == SocialLinkVisibility.Everyone, "default visibility per mode");
        Expect(Swoovr.Contracts.SocialLinkWire.Platforms.Select(p => (p.Id, p.Label)).SequenceEqual(SocialLinkPolicy.Platforms.Select(p => (p.Id, p.Label))), "Contracts platform list equals the Domain");
        Expect(Swoovr.Contracts.SocialLinkWire.Reasons.SequenceEqual(SocialLinkPolicy.Reasons.Select(r => (r.Code, r.Label))), "Contracts reason list equals the Domain");

        // Canonicalisation: handles and profile URLs to one https form per platform.
        var roundTrips = new HashSet<string>();
        void Ok(string platform, string input, string url, string? handle = "-")
        {
            var (u, h, r) = SocialLinkPolicy.Canonicalise(platform, input);
            Expect(r == SocialLinkRefusal.None && u == url && (handle == "-" || h == handle), $"{platform} '{input}' → {url} (got {u ?? r.ToString()})");
            // Codex P2 on PR 885: what the editor reopens with saves unchanged. The canonical URL (what
            // the editor reopens with) canonicalises back to itself, for every platform's canonical form (a LinkedIn slug alone can't).
            Expect(SocialLinkPolicy.Canonicalise(platform, u) is { Url: var again, Refusal: SocialLinkRefusal.None } && again == url, $"{platform} {url} round-trips");
            roundTrips.Add(platform);
        }
        void No(string platform, string input, SocialLinkRefusal? expected = null)
        {
            var (u, _, r) = SocialLinkPolicy.Canonicalise(platform, input);
            Expect(u is null && r != SocialLinkRefusal.None && (expected is null || r == expected), $"{platform} '{input}' refused{(expected is null ? "" : " as " + expected)} (got {u ?? r.ToString()})");
        }
        Ok("instagram", "@Fictional.Adult", "https://www.instagram.com/fictional.adult/", "fictional.adult");
        Ok("instagram", "https://instagram.com/fictional_adult", "https://www.instagram.com/fictional_adult/");
        Ok("instagram", "instagram.com/fictional_adult/?igsh=abc123", "https://www.instagram.com/fictional_adult/");
        No("instagram", "https://www.instagram.com/p/abc123/", SocialLinkRefusal.Invalid);
        No("instagram", "https://www.instagram.com/fictional_adult/?ref=promo", SocialLinkRefusal.QueryNotAllowed);
        Ok("facebook", "https://m.facebook.com/fictional.adult", "https://www.facebook.com/fictional.adult");
        No("facebook", "https://www.facebook.com/sharer.php?u=https://evil.example", null);
        No("facebook", "https://www.facebook.com/groups", SocialLinkRefusal.Invalid);
        Ok("tiktok", "@fictional.adult", "https://www.tiktok.com/@fictional.adult");
        Ok("tiktok", "https://www.tiktok.com/@Fictional.Adult", "https://www.tiktok.com/@fictional.adult");
        No("tiktok", "https://vm.tiktok.com/ZMabc/", SocialLinkRefusal.Shortener);
        Ok("snapchat", "fictionaladult", "https://www.snapchat.com/add/fictionaladult");
        Ok("snapchat", "https://www.snapchat.com/@fictionaladult", "https://www.snapchat.com/add/fictionaladult");
        Ok("linkedin", "https://www.linkedin.com/in/fictional-adult/", "https://www.linkedin.com/in/fictional-adult");
        Ok("linkedin", "linkedin.com/company/fictional-co", "https://www.linkedin.com/company/fictional-co");
        No("linkedin", "fictional-adult", SocialLinkRefusal.Invalid); // a slug alone could be a person or a company
        No("linkedin", "https://lnkd.in/abc", SocialLinkRefusal.Shortener);
        Ok("github", "@fictional-adult", "https://github.com/fictional-adult");
        No("github", "https://github.com/settings", SocialLinkRefusal.Invalid);
        No("github", "https://github.com/fictional-adult/repo", SocialLinkRefusal.Invalid);
        No("github", "fictional--adult", SocialLinkRefusal.Invalid);
        Ok("youtube", "@FictionalChannel", "https://www.youtube.com/@FictionalChannel");
        Ok("youtube", "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv", "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv");
        No("youtube", "https://youtu.be/dQw4w9WgXcQ", SocialLinkRefusal.Shortener);
        No("youtube", "https://www.youtube.com/watch?v=dQw4w9WgXcQ", null);
        Ok("threads", "@fictional.adult", "https://www.threads.com/@fictional.adult");
        Ok("threads", "https://www.threads.net/@fictional.adult", "https://www.threads.com/@fictional.adult");
        Ok("bluesky", "fictional.bsky.social", "https://bsky.app/profile/fictional.bsky.social");
        Ok("bluesky", "https://bsky.app/profile/fictional.example.org", "https://bsky.app/profile/fictional.example.org");
        Ok("bluesky", "https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx", "https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx", "did:plc:abcdefghijklmnopqrstuvwx");
        Ok("bluesky", "did:plc:abcdefghijklmnopqrstuvwx", "https://bsky.app/profile/did:plc:abcdefghijklmnopqrstuvwx");
        No("bluesky", "fictional", SocialLinkRefusal.Invalid);
        Ok("x", "@fictional_adult", "https://x.com/fictional_adult");
        Ok("x", "https://twitter.com/fictional_adult", "https://x.com/fictional_adult");
        No("x", "https://x.com/intent/tweet", SocialLinkRefusal.Invalid);
        No("x", "https://x.com/home", SocialLinkRefusal.Invalid);
        No("x", "@this_handle_is_too_long", SocialLinkRefusal.Invalid);

        // Malicious and deceptive input: never a URL on another host, scheme or with credentials.
        No("instagram", "http://www.instagram.com/fictional_adult", SocialLinkRefusal.NotHttps);
        No("instagram", "javascript:alert(1)", null);
        No("personal-website", "javascript:alert(1)", SocialLinkRefusal.NotHttps);
        No("instagram", "data:text/html,hi", null);
        No("instagram", "ftp://instagram.com/fictional_adult", SocialLinkRefusal.NotHttps);
        No("instagram", "https://instagram.com.evil.example/fictional_adult", SocialLinkRefusal.WrongHost);
        No("instagram", "https://evil-instagram.com/fictional_adult", SocialLinkRefusal.WrongHost);
        No("instagram", "https://xn--nstagram-j6a.com/fictional_adult", SocialLinkRefusal.WrongHost);
        No("instagram", "https://user:pass@www.instagram.com/fictional_adult", SocialLinkRefusal.Credentials);
        No("instagram", "https://www.instagram.com@evil.example/fictional_adult", SocialLinkRefusal.Credentials);
        No("instagram", "https://evil.example\\@www.instagram.com/fictional_adult", SocialLinkRefusal.Invalid);
        No("instagram", "https://www.instagram.com:8443/fictional_adult", SocialLinkRefusal.Invalid);
        No("instagram", "https://www.instagram.com/fictional adult", SocialLinkRefusal.Invalid);
        No("instagram", "https://www.instagram.com/fictional\r\nSet-Cookie:x", null);
        No("instagram", "https://www.instagram.com/%2e%2e/accounts", null);
        No("instagram", "\"><script>alert(1)</script>", null);
        No("instagram", "https://bit.ly/abc", SocialLinkRefusal.Shortener);
        No("instagram", "https://l.instagram.com/?u=https%3A%2F%2Fevil.example", SocialLinkRefusal.Shortener);
        No("instagram", "https://127.0.0.1/fictional_adult", SocialLinkRefusal.WrongHost);
        No("instagram", "", SocialLinkRefusal.Invalid);
        No("instagram", new string('a', 401), SocialLinkRefusal.TooLong);
        No("myspace", "@someone", SocialLinkRefusal.UnknownPlatform);

        // Websites: any public https name, checked by a person; never local, IP, shortener or a platform's own domain.
        Ok("personal-website", "fictional-adult.example.com", "https://fictional-adult.example.com/");
        Ok("company-website", "https://Fictional-Company.com.au/about", "https://fictional-company.com.au/about");
        Ok("personal-website", "https://fictional.dev/#contact", "https://fictional.dev/");
        No("personal-website", "http://fictional.dev", SocialLinkRefusal.NotHttps);
        No("personal-website", "https://localhost/", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://intranet.corp/", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://printer.local/", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://10.0.0.1/", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://[::1]/", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://169.254.169.254/latest/meta-data", SocialLinkRefusal.WrongHost);
        No("personal-website", "https://fictional.dev/shop?ref=affiliate123", SocialLinkRefusal.QueryNotAllowed);
        No("personal-website", "https://tinyurl.com/abc", SocialLinkRefusal.Shortener);
        No("personal-website", "https://linktr.ee/fictional", SocialLinkRefusal.Shortener);
        No("company-website", "https://www.instagram.com/fictional_adult", SocialLinkRefusal.PlatformHost);
        No("company-website", "https://instagram.co/fictional", SocialLinkRefusal.PlatformHost);
        No("company-website", "https://fictional.bsky.social/", SocialLinkRefusal.PlatformHost);
        No("company-website", "https://user@fictional.dev/", SocialLinkRefusal.Credentials);
        Expect(SocialLinkPolicy.Canonicalise("personal-website", "https://xn--fictnal-1za.dev/").Url == "https://xn--fictnal-1za.dev/", "an IDN stays in its punycode form for review");
        Expect(SocialLinkPolicy.Canonicalise("personal-website", "https://fictionál.dev/").Url == "https://xn--fictionl-fza.dev/", "a Unicode name is shown to staff as punycode");

        // The viewer decision for one published link in one mode.
        SocialLink Link(string platform, params (string Mode, SocialLinkVisibility V)[] shown) => new()
        {
            Id = Guid.NewGuid(), Platform = platform, Url = "https://x.com/fictional", Revision = 2, ApprovedRevision = 2, Status = SocialLinkStatus.Approved,
            Modes = shown.Select(s => new SocialLinkMode { ModeId = s.Mode, Visibility = s.V }).ToList(),
        };
        bool Sees(SocialLink l, string mode, bool self = false, bool connected = false, bool viewerVerified = false, bool ownerVerified = true, bool restricted = false) =>
            SocialLinkPolicy.Shows(l, mode, restricted, ownerVerified, self, connected, viewerVerified);
        var everyone = Link("x", ("friends", SocialLinkVisibility.Everyone));
        Expect(Sees(everyone, "friends") && !Sees(everyone, "business") && !Sees(everyone, "dating"), "only in a chosen mode (no cross-mode disclosure)");
        var connections = Link("x", ("friends", SocialLinkVisibility.Connections));
        Expect(!Sees(connections, "friends") && Sees(connections, "friends", connected: true), "connections in that mode only");
        var verifiedOnly = Link("x", ("friends", SocialLinkVisibility.IdVerified));
        Expect(!Sees(verifiedOnly, "friends", connected: true) && Sees(verifiedOnly, "friends", viewerVerified: true), "ID Verified viewers only");
        var onlyMe = Link("x", ("friends", SocialLinkVisibility.OnlyMe));
        Expect(!Sees(onlyMe, "friends", connected: true, viewerVerified: true) && Sees(onlyMe, "friends", self: true), "only me: nobody else");
        Expect(!Sees(everyone, "friends", restricted: true), "a disabled platform shows nowhere");
        var stale = Link("x", ("friends", SocialLinkVisibility.Everyone)); stale.Revision = 3;
        Expect(!Sees(stale, "friends") && !SocialLinkPolicy.Published(stale), "an approval of an earlier revision publishes nothing");
        var pending = Link("x", ("friends", SocialLinkVisibility.Everyone)); pending.Status = SocialLinkStatus.Pending;
        var rejected = Link("x", ("friends", SocialLinkVisibility.Everyone)); rejected.Status = SocialLinkStatus.Rejected;
        var removed = Link("x", ("friends", SocialLinkVisibility.Everyone)); removed.Status = SocialLinkStatus.Removed;
        Expect(!Sees(pending, "friends", self: true) && !Sees(rejected, "friends") && !Sees(removed, "friends"), "pending, rejected and removed links show to nobody");
        var site = Link("personal-website", ("friends", SocialLinkVisibility.Everyone));
        Expect(Sees(site, "friends") && !Sees(site, "friends", ownerVerified: false) && !Sees(site, "friends", self: true, ownerVerified: false), "a website hides when its owner isn't ID Verified now");
        var badMode = Link("snapchat", ("business", SocialLinkVisibility.Everyone));
        Expect(!Sees(badMode, "business"), "the matrix applies at read time too (a stored No cell never shows)");
        Expect(SocialLinkPolicy.DueForReview(new SocialLink { Status = SocialLinkStatus.Approved, Revision = 1, ApprovedRevision = 1, ReviewedAt = DateTimeOffset.UtcNow.AddDays(-91) }, 90, DateTimeOffset.UtcNow)
            && !SocialLinkPolicy.DueForReview(new SocialLink { Status = SocialLinkStatus.Approved, Revision = 1, ApprovedRevision = 1, ReviewedAt = DateTimeOffset.UtcNow.AddDays(-91) }, 0, DateTimeOffset.UtcNow),
            "periodic re-review after the interval; 0 turns it off");
        Expect(Swoovr.Contracts.SocialLinkWire.DefaultReviewDays == 365, "Q222.2 A: every 12 months by default");
        foreach (var config in new[] { "compose.yaml", "compose.local.yaml", "deploy/vultr-uat/compose.yaml" })
            Expect(File.ReadAllText(Path.Combine(Root(), config)).Contains("Profiles__SocialLinks__ReviewDays: \"365\"", StringComparison.Ordinal), config + " ships 365");
        Expect(File.ReadAllText(Path.Combine(Root(), "deploy/vultr-uat/env/api.env.example")).Contains("Profiles__SocialLinks__ReviewDays=365", StringComparison.Ordinal), "the UAT example ships 365");
        Expect(SocialLinkPolicy.MayDecide(admin: false, escalated: false) && !SocialLinkPolicy.MayDecide(admin: false, escalated: true) && SocialLinkPolicy.MayDecide(admin: true, escalated: true), "escalated links need an admin");
        Expect(SocialLinkPolicy.Reasons.All(r => r.Member.Length > 0 && !r.Member.Contains("note", StringComparison.OrdinalIgnoreCase)), "every reason has member-safe wording");
        // Codex P1 on PR 885: the Admin decision and appeal forms post the revision the reviewer saw, never a freshly loaded one,
        // so a destination changed after the page opened is refused (409 social-link-stale) instead of approved unseen.
        var page = File.ReadAllText(Path.Combine(Root(), "src/Swoovr.Admin/Components/Pages/SocialLinks.razor"));
        Expect(System.Text.RegularExpressions.Regex.Matches(page, @"<input type=""hidden"" name=""revision"" value=""@l.Revision""").Count == 2, "both decision forms carry the shown revision");
        Expect(!page.Contains("link.Revision", StringComparison.Ordinal) && page.Contains("ShownRevision()", StringComparison.Ordinal), "decisions use the posted revision, not the reloaded one");
        // Codex P2 on PR 885: whatever is accepted fits the database. A 253-character Bluesky domain handle (the longest DNS name)
        // is accepted and stored whole; one longer is refused as too long, never passed on to fail at the database.
        string Domain(int last) => new string('a', 63) + "." + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', last) + ".social";
        Expect(Domain(54).Length == 253 && SocialLinkPolicy.Canonicalise("bluesky", Domain(54)) is { Refusal: SocialLinkRefusal.None, Handle.Length: 253, Url.Length: <= SocialLinkPolicy.UrlMax }, "a 253-character Bluesky handle fits");
        Expect(SocialLinkPolicy.Canonicalise("bluesky", Domain(55)) is { Refusal: SocialLinkRefusal.TooLong, Url: null }, "a longer Bluesky handle is refused as too long");
        Expect(SocialLinkPolicy.Canonicalise("bluesky", "https://bsky.app/profile/" + Domain(55)) is { Refusal: SocialLinkRefusal.TooLong }, "and as a profile URL");
        // For every platform, inputs of every length up to the input limit, bare and as the platform's URL: anything accepted fits.
        var fuzzed = 0;
        foreach (var platform in SocialLinkPolicy.Platforms)
            for (var n = 1; n <= SocialLinkPolicy.InputMax; n += 7)
                foreach (var body in new[] { new string('a', n), string.Join(".", Enumerable.Repeat("a", (n + 1) / 2)), new string('a', Math.Max(1, n - 4)) + ".com" })
                    foreach (var input in new[] { body, "https://" + (platform.Website ? body : (SocialLinkPolicy.Canonicalise(platform.Id, "fictional").Url?.Split('/')[2] ?? "x.com")) + "/" + body })
                    {
                        var (u, h, r) = SocialLinkPolicy.Canonicalise(platform.Id, input);
                        Expect(r != SocialLinkRefusal.None || (u!.Length <= SocialLinkPolicy.UrlMax && (h?.Length ?? 0) <= SocialLinkPolicy.HandleMax), $"{platform.Id} accepted input fits ({input.Length})");
                        fuzzed++;
                    }
        Expect(fuzzed > 1000, "length fuzzing ran");
        Expect(roundTrips.SetEquals(SocialLinkPolicy.Platforms.Select(p => p.Id)), "a canonical round trip for every platform");
        var editor = File.ReadAllText(Path.Combine(Root(), "src/Swoovr.Web.Client/Profiles/SocialLinksEditor.razor"));
        Expect(editor.Contains("value = link?.Url;", StringComparison.Ordinal) && !editor.Contains("link?.Handle", StringComparison.Ordinal), "the editor reopens a link with its canonical URL");
        // Codex P2 on PR 885: a disabled platform points to a Support request that exists, never to Account standing (sanctions only).
        Expect(!editor.Contains("/me/standing", StringComparison.Ordinal) && editor.Contains("SocialLinkText.DisabledHelpHref", StringComparison.Ordinal)
            && Swoovr.Client.SocialLinkText.DisabledHelpHref("Instagram").StartsWith("/me/support/new?subject=", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(Root(), "src/Swoovr.Web/Components/Pages/Support.razor")).Contains("@page \"/me/support/new\"", StringComparison.Ordinal),
            "a disabled platform links to a real support request");
        Console.WriteLine($"PASS: social links ({checks}).");
    }

    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Swoovr.sln"))) return dir.FullName;
        throw new Exception("Social link checks need the repository (Swoovr.sln not found above the checks).");
    }
}
