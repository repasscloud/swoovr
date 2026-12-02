extern alias AdminHost;
using Swoovr.Api.Places;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Places;
using PlaceAdminText = AdminHost::Swoovr.Admin.PlaceAdminText;

// D529 (issue 824): Admin › Places. Needs attention from saved data only, the duplicate rule, a Google Maps preview turned into
// form values (D524 normaliser, D528 hours and price), filling the form without overwriting what staff typed, and the safe
// back link. Fictional, synthetic fixtures only; the 2KW-shaped hours are the owner's fixture from issue 823.
static class PlaceAdminChecks
{
    static GooglePlaceOpeningPeriod P(int day, int oh, int om, int closeDay, int ch, int cm) => new(day, oh, om, closeDay, ch, cm);

    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Place admin: " + label); count++; }

        // ---- Needs attention ----
        PlaceAttentionFacts F(string name, string? suburb, string? postcode = "5000", string country = "AU", double? lat = -34.92, double? lon = 138.60, bool hours = true,
            bool zone = true, SwoovrPlaceStatus status = SwoovrPlaceStatus.Listed) =>
            new(Guid.NewGuid(), PlaceNames.Key(name), suburb is null ? null : PlaceNames.Key(suburb), postcode, country, lat, lon, hours, zone, status);
        var complete = F("Fictional Complete", "Adelaide");
        var noPostcode = F("Fictional No Postcode", "Adelaide", postcode: null);
        var dubai = F("Fictional Dubai", "Dubai", postcode: null, country: "AE");
        var noPoint = F("Fictional No Point", "Adelaide", lat: null, lon: null);
        var noHours = F("Fictional No Hours", "Adelaide", hours: false, zone: false);
        var twinA = F("Fictional Twin Café", "Norwood", lat: -34.9210, lon: 138.6300);
        var twinB = F("fictional twin cafe", "NORWOOD", lat: null, lon: null);
        var nearby = F("Fictional Twin Café", "Kent Town", lat: -34.9215, lon: 138.6305);
        var far = F("Fictional Twin Café", "Glenelg", lat: -34.98, lon: 138.51);
        var retired = F("Fictional Retired", "Adelaide", postcode: null, status: SwoovrPlaceStatus.Retired);
        var retiredTwin = F("Fictional Complete", "Adelaide", status: SwoovrPlaceStatus.Retired);
        var found = PlaceAttention.Find([complete, noPostcode, dubai, noPoint, noHours, twinA, twinB, nearby, far, retired, retiredTwin]);
        Check(!found.ContainsKey(complete.Id), "a complete place needs nothing (a retired twin doesn't count)");
        Check(found[noPostcode.Id].Reasons.SequenceEqual([PlaceAttentionReason.IncompleteAddress]), "no postcode is an incomplete address");
        Check(!found.ContainsKey(dubai.Id), "no postcode in a country without postcodes is fine");
        Check(found[noPoint.Id].Reasons.SequenceEqual([PlaceAttentionReason.NoMapPoint]), "no map point");
        Check(found[noHours.Id].Reasons.SequenceEqual([PlaceAttentionReason.NoHours, PlaceAttentionReason.NoTimeZone]), "no hours and no time zone");
        Check(found[twinA.Id].DuplicateOf.Order().SequenceEqual(new[] { twinB.Id, nearby.Id }.Order()), "same name: same suburb (case, accents) or within 200 m");
        Check(found[twinB.Id].Reasons.Contains(PlaceAttentionReason.PossibleDuplicate) && found[twinB.Id].DuplicateOf.SequenceEqual([twinA.Id]), "twins point at each other");
        Check(!found.ContainsKey(far.Id), "the same name far away in another suburb is not a duplicate");
        Check(!found.ContainsKey(retired.Id), "retired places are never listed as needing attention");
        Check(PlaceAttention.Wire(PlaceAttentionReason.PossibleDuplicate) == "possible-duplicate" && PlaceAttention.Wire(PlaceAttentionReason.IncompleteAddress) == "incomplete-address", "wire values");
        Check(Math.Abs(PlaceAttention.Metres(-34.9285, 138.6007, -34.9285, 138.6007)) < 0.001 && PlaceAttention.Metres(-34.9210, 138.6300, -34.9215, 138.6305) < 200, "distance");
        Check(!PlaceAttention.SamePlace("", null, null, null, "", null, null, null), "an empty name never matches");
        // PR 872 review: a chain with 60 same-name branches; only the 55th is in the same suburb as a new one. Every same-name
        // place is compared (no cut-off before the suburb and distance rule).
        var chain = Enumerable.Range(1, 60).Select(i => F("Fictional Chain", i == 55 ? "Prospect" : $"Fictional Town {i}", lat: -30 - i * 0.1, lon: 140 + i * 0.1)).ToList();
        var newcomer = F("Fictional Chain", "Prospect", lat: -20, lon: 120);
        var chainFound = PlaceAttention.Find([.. chain, newcomer]);
        Check(chainFound[newcomer.Id].DuplicateOf.SequenceEqual([chain[54].Id]) && chainFound.Count(kv => kv.Value.Reasons.Contains(PlaceAttentionReason.PossibleDuplicate)) == 2,
            "Needs attention finds the 55th of 60 same-name places");

        // ---- Google preview -> form values ----
        // 2KW-shaped: Sun–Thu 12:00–midnight, Fri–Sat 12:00–02:00 the next day (day 0 = Sunday).
        var twoKwPeriods = Enumerable.Range(0, 7).Select(d => d is 5 or 6 ? P(d, 12, 0, (d + 1) % 7, 2, 0) : P(d, 12, 0, (d + 1) % 7, 0, 0)).ToList();
        var hours = GooglePlacePrefills.Hours(twoKwPeriods)!;
        Check(hours.Days.Count == 7 && hours.Days.All(d => d.State == "open" && d.Intervals!.Single().NextDay), "2KW: every day overnight");
        Check(hours.Days.Single(d => d.Day == "friday").Intervals!.Single() is { Opens: "12:00", Closes: "02:00" }, "Friday closes at 02:00");
        Check(hours.Days.Single(d => d.Day == "sunday").Intervals!.Single() is { Opens: "12:00", Closes: "00:00" }, "midnight");
        Check(SwoovrPlaceDetailsMapping.Hours(hours).Problem is null, "the result passes D528's rules");
        Check(GooglePlacePrefills.Hours([new GooglePlaceOpeningPeriod(0, 0, 0, null, null, null)])!.Days.All(d => d.State == "open-24h"), "open around the clock");
        var weekdays = GooglePlacePrefills.Hours([P(1, 9, 0, 1, 17, 0), P(1, 18, 0, 1, 22, 0), P(2, 0, 0, 3, 0, 0)])!;
        Check(weekdays.Days.Single(d => d.Day == "monday").Intervals!.Count == 2 && weekdays.Days.Single(d => d.Day == "tuesday").State == "open-24h"
            && weekdays.Days.Single(d => d.Day == "sunday").State == "closed", "split day, a 24-hour day, and days Google leaves out are closed");
        Check(GooglePlacePrefills.Hours([P(5, 18, 0, 0, 2, 0)]) is null, "a period over more than a day gives no hours");
        Check(GooglePlacePrefills.Hours([]) is null, "no periods, no hours");
        Check(GooglePlacePrefills.PriceLevel("PRICE_LEVEL_MODERATE") == "moderate" && GooglePlacePrefills.PriceLevel("PRICE_LEVEL_VERY_EXPENSIVE") == "very-expensive"
            && GooglePlacePrefills.PriceLevel(null) == "unknown" && GooglePlacePrefills.PriceLevel("PRICE_LEVEL_UNSPECIFIED") == "unknown", "price levels");

        var normalizer = new PlaceDetailsNormalizer(new LibPhonePlacePhoneNormalizer());
        GooglePlaceAddressPart A(string longText, string? shortText, params string[] types) => new(longText, shortText ?? longText, types);
        var place = new GooglePlaceDetails("ChIJFictionalAdmin", "Fictional Lantern Bar", "bar", ["bar", "point_of_interest", "establishment"],
            "2 Fictional Street, Adelaide SA 5000, Australia",
            [A("2", null, "street_number"), A("Fictional Street", "Fictional St", "route"), A("Adelaide", null, "locality", "political"),
                A("City of Adelaide", null, "administrative_area_level_2", "political"), A("South Australia", "SA", "administrative_area_level_1", "political"),
                A("Australia", "AU", "country", "political"), A("5000", null, "postal_code")],
            null, -34.9217, 138.5998, "+61 8 8212 5511", "(08) 8212 5511", "https://lantern.example.test/", twoKwPeriods, [], "OPERATIONAL",
            "PRICE_LEVEL_MODERATE", "https://maps.google.com/?cid=1", 570, "Google Maps");
        var prefill = GooglePlacePrefills.From(place, normalizer);
        Check(prefill is { Name: "Fictional Lantern Bar", Kind: "bar", KindSource: "primary-type", AddressLine1: "2 Fictional Street", Suburb: "Adelaide", State: "SA",
            RegionName: "South Australia", Postcode: "5000", Country: "AU", PriceLevel: "moderate" }, "address, kind and price from the normaliser");
        Check(prefill.Phone == "+61 8 8212 5511" && prefill.PhoneParts is { E164: "+61882125511", AreaCode: "8" }, "phone parts");
        Check(prefill.Hours?.Days.Count == 7 && prefill.Website == "https://lantern.example.test/", "hours and website");
        Check(GooglePlacePrefills.From(place with { Website = "http://lantern.example.test/", PrimaryType = null, Types = [] }, normalizer) is { Website: null, Kind: "venue", KindSource: "fallback" },
            "an http website isn't filled in; no type falls back to Venue");
        Check(SwoovrPlacePolicy.Problem(prefill.Name, prefill.Kind, prefill.AddressLine1, prefill.AddressLine2, prefill.Suburb, prefill.State, prefill.Postcode, prefill.Country,
            prefill.Latitude, prefill.Longitude, prefill.Phone, prefill.Website) is null, "a full prefill passes the save rules");

        // Duplicates of a preview: the same name in the same suburb or within 200 m, retired ones included (staff may restore them).
        SwoovrPlace Saved(string name, string suburb, double? lat, double? lon, SwoovrPlaceStatus status = SwoovrPlaceStatus.Listed) =>
            new() { Id = Guid.NewGuid(), Name = name, NameKey = PlaceNames.Key(name), Suburb = suburb, SuburbKey = PlaceNames.Key(suburb), Latitude = lat, Longitude = lon, Status = status, CountryCode = "AU" };
        var same = Saved("FICTIONAL LANTERN BAR", "adelaide", null, null, SwoovrPlaceStatus.Retired);
        var close = Saved("Fictional Lantern Bar", "North Adelaide", -34.9220, 138.5999);
        var elsewhere = Saved("Fictional Lantern Bar", "Glenelg", -34.98, 138.51);
        Check(GooglePlacePrefills.Duplicates([same, close, elsewhere], prefill).Select(p => p.Id).SequenceEqual([same.Id, close.Id]), "preview duplicates");

        // ---- Filling the form (never overwrite without asking) ----
        var draft = new Dictionary<string, string> { ["name"] = "", ["kind"] = "", ["line1"] = "2 Fictional St", ["suburb"] = "", ["phone"] = "+61 8 8212 5511", ["price-level"] = "unknown" };
        var (filled, conflicts) = PlaceAdminText.Apply(draft, prefill);
        Check(draft["name"] == "Fictional Lantern Bar" && draft["kind"] == "bar" && draft["suburb"] == "Adelaide" && draft["price-level"] == "moderate", "empty fields are filled");
        Check(draft["hours-friday-state"] == "open" && draft["hours-friday-times"] == "12:00-02:00" && draft["hours-sunday-times"] == "12:00-00:00", "hours fill the weekly editor");
        Check(draft["line1"] == "2 Fictional St" && conflicts.Single() is { Key: "line1", Yours: "2 Fictional St", Google: "2 Fictional Street" }, "a typed value is kept and asked about");
        Check(!filled.Contains("phone") && !filled.Contains("line1"), "an identical value is neither filled nor asked about");
        (_, conflicts) = PlaceAdminText.Apply(draft, prefill, "line1");
        Check(draft["line1"] == "2 Fictional Street" && conflicts.Count == 0, "use Google's value for one field");
        var typedHours = new Dictionary<string, string> { ["hours-monday-state"] = "closed", ["name"] = "My Lantern", ["kind"] = "cafe" };
        (_, conflicts) = PlaceAdminText.Apply(typedHours, prefill);
        Check(conflicts.Select(c => c.Key).Order().SequenceEqual(new[] { "hours", "kind", "name" }.Order()) && typedHours["hours-monday-state"] == "closed", "typed hours and kind are asked about");
        Check(conflicts.Single(c => c.Key == "kind") is { Yours: "Café", Google: "Bar" }, "conflicts read as labels");
        PlaceAdminText.Apply(typedHours, prefill, "*");
        Check(typedHours["name"] == "Fictional Lantern Bar" && typedHours["hours-monday-state"] == "open" && typedHours["kind"] == "bar", "use all of Google's values");

        // ---- Reading the form, provenance and back navigation ----
        var (request, problem) = PlaceAdminText.Read(k => draft.GetValueOrDefault(k), SwoovrPlaceSources.GoogleMapsPrefill);
        Check(problem is null && request is { Source: SwoovrPlaceSources.GoogleMapsPrefill, PriceLevel: "moderate", Name: "Fictional Lantern Bar" } && request.Hours!.Days.Count == 7, "the form reads with its source");
        Check(PlaceAdminText.Read(k => k == "latitude" ? "-34,9" : null, null) is { Request: null, Problem: not null }, "a comma map point is refused");
        Check(PlaceAdminText.Read(k => null, "anything") is { Request.Source: SwoovrPlaceSources.Manual }, "an unknown source is manual");
        Check(PlaceAdminText.Back("/places?tab=attention&q=lantern&page=2") == "/places?tab=attention&q=lantern&page=2", "back to the list as it was");
        Check(new[] { "https://evil.example.test/places", "//evil.example.test", "/placesx", "/accounts", "/places?q=//x", null }.All(b => PlaceAdminText.Back(b) == "/places"), "back never leaves Places");
        Check(PlaceAdminText.Attention("no-time-zone") == "No time zone" && PlaceAdminText.MissingField("websiteUri") == "Website", "labels");

        // PR 872 review: Retrieve details waits longer than the API's overall deadline, and a timeout or transport failure in
        // the Admin call is a typed outcome (the page keeps the draft), never an unhandled form error.
        Check(PlaceAdminText.PreviewTimeout > TimeSpan.FromSeconds(GooglePlaceLimits.MaxDeadlineSeconds) && PlaceAdminText.PreviewTimeout > new GooglePlaceLimits().Deadline,
            "the Admin preview call outlasts the API's preview deadline");
        foreach (var failure in new Exception[] { new TaskCanceledException("timeout", new TimeoutException()), new HttpRequestException("refused"), new IOException("reset") })
        {
            var (result, failed) = PlaceAdminText.PreviewAsync(_ => Task.FromException<ApiResult<GooglePlacePreview>>(failure), CancellationToken.None).GetAwaiter().GetResult();
            Check(result is null && failed is { Status: "timeout", Place: null } && failed.Message.Contains("in time"), "Admin preview failure is typed: " + failure.GetType().Name);
        }
        var ok = PlaceAdminText.PreviewAsync(_ => Task.FromResult(new ApiResult<GooglePlacePreview>(200, new GooglePlacePreview("not-found", "x", null, [], [], DateTimeOffset.UnixEpoch), null)), CancellationToken.None)
            .GetAwaiter().GetResult();
        Check(ok is { Failed: null, Result.Value.Status: "not-found" }, "an answer passes through");
        using (var aborted = new CancellationTokenSource())
        {
            aborted.Cancel();
            var rethrown = false;
            try { PlaceAdminText.PreviewAsync(t => Task.FromCanceled<ApiResult<GooglePlacePreview>>(t), aborted.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { rethrown = true; }
            Check(rethrown, "a closed page's own cancellation isn't dressed up as a Google timeout");
        }

        Console.WriteLine($"PASS: place admin (D529, issue 824), {count} checks.");
    }
}
