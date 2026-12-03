extern alias AdminHost;
using Swoovr.Api.Places;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using Swoovr.Infrastructure.Places;
using PlaceAdminText = AdminHost::Swoovr.Admin.PlaceAdminText;

// D530 (issue 825): provider linkage, per-field sources and the manual re-run check, without a database or a provider: the
// source rules on a save, the side-by-side comparison (only the parts a provider gives, partner values kept, kind never
// "changed"), the outcomes (unchanged, changed, moved, closed, not-found, quota, error), the answer fingerprint, a selective
// apply that keeps what the provider leaves out, Needs attention from the stored outcome, and Admin's "kept from the preview"
// rule. Fictional places only.
static class PlaceRecheckChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Place re-run check: " + label); count++; }
        var phones = new LibPhonePlacePhoneNormalizer();

        // ---- Wire values, Place IDs and sources ----
        Check(PlaceProvenance.Fields.SequenceEqual(["name", "kind", "address", "map-point", "phone", "website", "hours", "price-level"]), "canonical fields");
        Check(Enum.GetValues<PlaceCheckOutcome>().Select(PlaceProvenance.Wire).SequenceEqual(["found", "unchanged", "changed", "closed", "moved", "not-found", "quota", "error"]), "outcome wire values");
        Check(Enum.GetValues<PlaceFieldSource>().All(s => PlaceProvenance.Source(PlaceProvenance.Wire(s)) == s) && PlaceProvenance.Source("google") is null, "source wire values round-trip");
        Check(PlaceProvenance.ValidPlaceId("ChIJFictional_Place-01") && !PlaceProvenance.ValidPlaceId(null) && !PlaceProvenance.ValidPlaceId("") && !PlaceProvenance.ValidPlaceId("a/b")
            && !PlaceProvenance.ValidPlaceId("../x") && !PlaceProvenance.ValidPlaceId(new string('a', 513)), "Place IDs");
        var kept = PlaceProvenance.AfterSave(new Dictionary<string, PlaceFieldSource> { ["name"] = PlaceFieldSource.Partner, ["phone"] = PlaceFieldSource.ProviderPrefillApproved },
            ["phone", "website", "time-zone"], new HashSet<string> { "website" })!;
        Check(kept["name"] == PlaceFieldSource.Partner && kept["phone"] == PlaceFieldSource.Manual && kept["website"] == PlaceFieldSource.ProviderPrefillApproved && !kept.ContainsKey("time-zone"),
            "a save: unchanged keeps its source, a changed field is manual, a kept suggestion provider-prefill-approved, unknown fields ignored");
        Check(PlaceProvenance.AfterSave(null, [], new HashSet<string>()) is null, "nothing known stays null");
        Check(PlaceFieldSourcesJson.Write(kept) == "{\"name\":\"partner\",\"phone\":\"manual\",\"website\":\"provider-prefill-approved\"}"
            && PlaceFieldSourcesJson.Read("{\"name\":\"partner\",\"x\":\"bogus\"}") is { Count: 1 } read && read["name"] == PlaceFieldSource.Partner, "sources jsonb holds source words only");

        // ---- Comparison and outcomes ----
        SwoovrPlace Saved() => new()
        {
            Id = Guid.NewGuid(), Name = "Fictional Grounds Café", NameKey = PlaceNames.Key("Fictional Grounds Café"), Kind = SwoovrPlaceKind.Cafe, AddressLine1 = "7 Fictional St",
            Suburb = "Adelaide", SuburbKey = "adelaide", State = "SA", Postcode = "5000", CountryCode = "AU", Latitude = -34.9285, Longitude = 138.6007, Phone = "+61 8 8212 5511",
            PhoneE164 = "+61882125511", Website = "https://grounds.example.test", PriceLevel = SwoovrPlacePriceLevel.Moderate, GooglePlaceId = "ChIJFictionalGrounds",
            Status = SwoovrPlaceStatus.Listed,
        };
        var place = Saved();
        var same = PlaceRechecks.Current(place) with { KindSource = "primary-type" };
        Check(PlaceRechecks.Outcome(place, same, "OPERATIONAL", "ChIJFictionalGrounds") == PlaceCheckOutcome.Unchanged, "the same details are unchanged");
        Check(PlaceRechecks.Fields(place, same, "ChIJFictionalGrounds").All(f => !f.Differs && !f.Selectable), "nothing to take when nothing differs");
        Check(PlaceRechecks.Fields(place, same, "ChIJFictionalGrounds").Single(f => f.Key == "hours").Note == "no-value", "no hours from the provider: the saved value stays");
        Check(PlaceRechecks.Outcome(place, same with { Website = "https://GROUNDS.example.test/" }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Unchanged,
            "a website differing only in case or a trailing slash is the same");
        var renamed = same with { Name = "Fictional Grounds Coffee", Phone = null, PhoneParts = null };
        Check(PlaceRechecks.Outcome(place, renamed, "OPERATIONAL", "ChIJFictionalGrounds") == PlaceCheckOutcome.Changed, "a new name is changed");
        var rows = PlaceRechecks.Fields(place, renamed, "ChIJFictionalGrounds");
        Check(rows.Single(f => f.Key == "name") is { Differs: true, Selectable: true, Note: null }, "the name can be taken");
        Check(rows.Single(f => f.Key == "phone") is { Differs: false, Selectable: false, Note: "no-value" }, "a phone the provider leaves out is kept, never cleared");
        place.FieldSources = new() { ["name"] = PlaceFieldSource.Partner, ["website"] = PlaceFieldSource.Manual };
        rows = PlaceRechecks.Fields(place, renamed with { Website = "https://other.example.test" }, "ChIJFictionalGrounds");
        Check(rows.Single(f => f.Key == "name") is { Differs: true, Selectable: false, Note: "partner", Source: "partner" }, "a partner's value is kept");
        Check(rows.Single(f => f.Key == "website") is { Differs: true, Selectable: true, Source: "manual" }, "a manual value may be taken only when ticked");
        place.FieldSources = null;
        Check(PlaceRechecks.Outcome(place, same with { Kind = "bar" }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Unchanged
            && PlaceRechecks.Fields(place, same with { Kind = "bar" }, "ChIJFictionalGrounds").Single(f => f.Key == "kind").Selectable, "a different kind is offered but is never a change");
        Check(PlaceRechecks.Outcome(place, same with { Postcode = null, State = null }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Unchanged, "address parts the provider leaves out aren't compared");
        Check(PlaceRechecks.Outcome(place, same with { Postcode = "5001" }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Changed, "a new postcode is changed");
        Check(PlaceRechecks.Outcome(place, same with { Latitude = -34.9290 }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Changed, "a map point 55 m away is changed");
        Check(PlaceRechecks.Outcome(place, same with { Latitude = -34.9287 }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Unchanged, "a few metres is the same point");
        Check(PlaceRechecks.Outcome(place, same with { Latitude = -34.9320 }, null, "ChIJFictionalGrounds") == PlaceCheckOutcome.Moved, "more than 200 m is moved");
        Check(PlaceRechecks.Outcome(place, same, null, "ChIJFictionalNewId") == PlaceCheckOutcome.Moved, "a new Place ID is moved");
        Check(PlaceRechecks.Fields(place, same, "ChIJFictionalNewId").Single(f => f.Key == "place-id").Selectable, "a new Place ID can be taken");
        Check(PlaceRechecks.Outcome(place, renamed, "CLOSED_PERMANENTLY", "ChIJFictionalGrounds") == PlaceCheckOutcome.Closed
            && PlaceRechecks.Outcome(place, same, "CLOSED_TEMPORARILY", "ChIJFictionalGrounds") == PlaceCheckOutcome.Closed, "closed wins");
        Check(PlaceRechecks.Failure(PlaceLookupStatus.NotFound) == PlaceCheckOutcome.NotFound && PlaceRechecks.Failure(PlaceLookupStatus.Quota) == PlaceCheckOutcome.Quota
            && PlaceRechecks.Failure(PlaceLookupStatus.UpstreamError) == PlaceCheckOutcome.Error && PlaceRechecks.Failure(PlaceLookupStatus.Disabled) is null
            && PlaceRechecks.Failure(PlaceLookupStatus.RateLimited) is null, "provider failures recorded; nothing asked is nothing recorded");
        Check(Enum.GetValues<PlaceCheckOutcome>().All(o => PlaceRechecks.Message(o) is { Length: > 0 } m && !m.Contains("Fictional")), "outcome messages name no provider content");

        // ---- Fingerprint: same answer, same print; any change, a new one ----
        var print = PlaceRechecks.Fingerprint("ChIJFictionalGrounds", "OPERATIONAL", renamed);
        Check(print == PlaceRechecks.Fingerprint("ChIJFictionalGrounds", "OPERATIONAL", renamed) && print.Length == 43 && !print.Contains('+') && !print.Contains('/'), "stable, URL-safe");
        Check(print != PlaceRechecks.Fingerprint("ChIJFictionalGrounds", "OPERATIONAL", renamed with { Name = "Fictional Grounds Tea" })
            && print != PlaceRechecks.Fingerprint("ChIJFictionalGrounds", "CLOSED_TEMPORARILY", renamed) && print != PlaceRechecks.Fingerprint("ChIJOther", "OPERATIONAL", renamed), "a different answer");

        // ---- Selective apply ----
        place = Saved();
        var moved = same with { AddressLine1 = "9 Fictional Ln", Suburb = "Norwood", Postcode = null, State = null, Phone = "+61 8 8212 5599", Name = "Fictional Grounds Coffee" };
        PlaceRechecks.Apply(place, moved, "address", null, phones);
        Check(place is { AddressLine1: "9 Fictional Ln", Suburb: "Norwood", SuburbKey: "norwood", Postcode: "5000", State: "SA", Name: "Fictional Grounds Café", Phone: "+61 8 8212 5511" },
            "only the ticked field changes; parts the provider left out are kept");
        PlaceRechecks.Apply(place, moved, "phone", null, phones);
        Check(place is { Phone: "+61 8 8212 5599", PhoneE164: "+61882125599", PhoneAreaCode: "8" }, "a taken phone gets its parts");
        PlaceRechecks.Apply(place, moved with { PriceLevel = "unknown", Hours = null }, "price-level", null, phones);
        PlaceRechecks.Apply(place, moved with { Hours = null }, "hours", null, phones);
        Check(place is { PriceLevel: SwoovrPlacePriceLevel.Moderate, OpeningHours: null }, "an unknown price or missing hours never clears");
        PlaceRechecks.Apply(place, moved, "place-id", "ChIJFictionalNewId", phones);
        Check(place.GooglePlaceId == "ChIJFictionalNewId", "a new Place ID taken");
        var before = PlaceRechecks.Current(Saved());
        var edited = Saved(); edited.Website = "https://new.example.test"; edited.Latitude = -34.93;
        Check(PlaceRechecks.Changed(before, edited).SequenceEqual(["map-point", "website"]), "changed fields between snapshots");
        Check(PlaceRechecks.Present(Saved()).SequenceEqual(["name", "kind", "address", "map-point", "phone", "website", "price-level"]), "a new place's fields with values");

        // ---- PR 879 review: phone extensions and website case ----
        place = Saved();
        var withExt = PlaceRechecks.Current(place) with { Phone = "+61882125599", PhoneParts = new SwoovrPlacePhone("+61882125599", "+61", "8", "8212 5599", "42") };
        PlaceRechecks.Apply(place, withExt, "phone", null, phones);
        Check(place is { Phone: "+61882125599", PhoneE164: "+61882125599", PhoneExtension: "42" }, "a taken phone keeps the provider's structured extension");
        Check(!PlaceRechecks.Differs(place, withExt, "phone") && PlaceRechecks.Outcome(place, withExt, null, place.GooglePlaceId) == PlaceCheckOutcome.Unchanged,
            "the next check sees no phone difference");
        PlaceRechecks.Apply(place, withExt with { Name = "Fictional Grounds Tea" }, "name", null, phones);
        Check(place.PhoneExtension == "42", "taking another field keeps the extension");
        PlaceRechecks.SetPhone(place, phones, place.PhoneE164, place.PhoneExtension);
        Check(place.PhoneExtension == "42", "a staff save of the same number keeps the extension");
        place.Phone = "+61 8 8212 5511";
        PlaceRechecks.SetPhone(place, phones, place.PhoneE164, place.PhoneExtension);
        Check(place is { PhoneE164: "+61882125511", PhoneExtension: null }, "a different number drops the old extension");
        Check(PlaceRechecks.Differs(place, PlaceRechecks.Current(place) with { PhoneParts = new SwoovrPlacePhone("+61882125511", "+61", "8", "8212 5511", "7") }, "phone"),
            "a new extension alone is a difference");
        Check(PlaceRechecks.SameWebsite("https://Grounds.Example.Test/Menu", "HTTPS://grounds.example.test/Menu/") && PlaceRechecks.SameWebsite("https://grounds.example.test", "https://grounds.example.test/"),
            "website scheme and host in any case, a trailing slash ignored");
        Check(!PlaceRechecks.SameWebsite("https://grounds.example.test/Menu", "https://grounds.example.test/menu") && !PlaceRechecks.SameWebsite("https://grounds.example.test/?a=B", "https://grounds.example.test/?a=b")
            && !PlaceRechecks.SameWebsite("https://grounds.example.test:8443/", "https://grounds.example.test/") && !PlaceRechecks.SameWebsite("https://grounds.example.test", null),
            "website path, query and port are exact");
        place = Saved(); place.Website = "https://grounds.example.test/Menu";
        Check(PlaceRechecks.Differs(place, PlaceRechecks.Current(place) with { Website = "https://grounds.example.test/menu" }, "website"), "a website path changing case is a difference");
        place = Saved(); place.Postcode = "SW1A 1AA"; place.CountryCode = "GB";
        Check(!PlaceRechecks.Differs(place, PlaceRechecks.Current(place) with { Postcode = "sw1a 1aa" }, "address"), "a postcode differing only in case is the same");

        // ---- PR 879 review round 2: the address parts compared are exactly the ones a check writes ----
        {
            var addressProps = typeof(SwoovrPlace).GetProperties().Where(pr => pr.PropertyType == typeof(string) && pr.CanWrite).ToList();
            var other = PlaceRechecks.Current(Saved()) with { AddressLine1 = "9 Other Rd", AddressLine2 = "Level 2", DependentLocality = "Other Locality", Suburb = "Norwood",
                State = "VIC", RegionName = "Victoria", Postcode = "3000", Country = "nz" };
            // Every address part filled, so optional parts are compared too.
            SwoovrPlace Full() { var f = Saved(); f.AddressLine2 = "Unit 1"; f.DependentLocality = "Fictional Locality"; f.RegionName = "South Australia"; return f; }
            var unchanged = Full();
            var after = Full();
            PlaceRechecks.Apply(after, other, "address", null, phones);
            var written = addressProps.Where(pr => !Equals(pr.GetValue(unchanged), pr.GetValue(after))).Select(pr => pr.Name)
                // Derived, not compared: the suburb key, and the phone parts that follow the country (D528).
                .Where(n => n != nameof(SwoovrPlace.SuburbKey) && !n.StartsWith("Phone", StringComparison.Ordinal)).ToHashSet();
            // A string property is compared when changing only its saved value makes the address differ from the unchanged place.
            var givenNow = PlaceRechecks.Current(Full());
            var compared = addressProps.Where(pr => { var q = Full(); pr.SetValue(q, "ZZ Changed"); return PlaceRechecks.Differs(q, givenNow, "address"); }).Select(pr => pr.Name).ToHashSet();
            Check(written.SetEquals(compared) && written.SetEquals(PlaceRechecks.AddressParts.Select(a => PropertyOf(a)))
                && written.SetEquals(["AddressLine1", "AddressLine2", "DependentLocality", "Suburb", "State", "RegionName", "Postcode", "CountryCode"]),
                $"every address part a check writes is compared, and only those (written: {string.Join(",", written.Order())}; compared: {string.Join(",", compared.Order())})");
            foreach (var part in PlaceRechecks.AddressParts.Where(a => !a.Required))
            {
                var p0 = Saved();
                var only = PlaceRechecks.Current(p0);
                only = Set(only, part.Name, part.Name == "postcode" ? "5999" : "Given Value");
                var differs = PlaceRechecks.Differs(p0, only, "address");
                PlaceRechecks.Apply(p0, only, "address", null, phones);
                Check(differs && !PlaceRechecks.Differs(p0, only, "address"), $"a supplied {part.Name} alone is a difference, and taking it leaves none");
            }
            string PropertyOf(PlaceRechecks.AddressPart a) { var q = Saved(); var marker = a.Name == "country" ? "ZZ" : "Marker"; a.Set(q, marker);
                return addressProps.Single(pr => Equals(pr.GetValue(q), marker) || (a.Name == "country" && Equals(pr.GetValue(q), "ZZ"))).Name; }
            static GooglePlacePrefill Set(GooglePlacePrefill g, string part, string value) => part switch
            {
                "address-line-2" => g with { AddressLine2 = value }, "dependent-locality" => g with { DependentLocality = value }, "state" => g with { State = value },
                "region-name" => g with { RegionName = value }, "postcode" => g with { Postcode = value }, _ => throw new ArgumentException(part),
            };
        }

        // ---- Needs attention from the stored outcome ----
        PlaceAttentionFacts F(PlaceCheckOutcome? outcome) => new(Guid.NewGuid(), "fictional " + Guid.NewGuid().ToString("N"), "adelaide", "5000", "AU", -34.9, 138.6, true, true, SwoovrPlaceStatus.Listed, outcome);
        var facts = new[] { F(null), F(PlaceCheckOutcome.Unchanged), F(PlaceCheckOutcome.Found), F(PlaceCheckOutcome.Changed), F(PlaceCheckOutcome.Moved), F(PlaceCheckOutcome.Closed),
            F(PlaceCheckOutcome.NotFound), F(PlaceCheckOutcome.Quota), F(PlaceCheckOutcome.Error) };
        var attention = PlaceAttention.Find(facts);
        Check(!attention.ContainsKey(facts[0].Id) && !attention.ContainsKey(facts[1].Id) && !attention.ContainsKey(facts[2].Id) && !attention.ContainsKey(facts[7].Id)
            && !attention.ContainsKey(facts[8].Id), "unchanged, found, quota and errors need nothing (try again)");
        Check(attention[facts[3].Id].Reasons.SequenceEqual([PlaceAttentionReason.CheckChanged]) && attention[facts[4].Id].Reasons.SequenceEqual([PlaceAttentionReason.CheckMoved])
            && attention[facts[5].Id].Reasons.SequenceEqual([PlaceAttentionReason.CheckClosed]) && attention[facts[6].Id].Reasons.SequenceEqual([PlaceAttentionReason.CheckNotFound]),
            "changed, moved, closed and not found need attention");
        Check(new[] { PlaceAttentionReason.CheckChanged, PlaceAttentionReason.CheckMoved, PlaceAttentionReason.CheckClosed, PlaceAttentionReason.CheckNotFound }.Select(PlaceAttention.Wire)
            .SequenceEqual(["check-changed", "check-moved", "check-closed", "check-not-found"]), "attention wire values");
        Check(PlaceAdminText.Attention("check-closed") == "Google Maps says it has closed", "attention labels");

        // ---- Admin: which prefilled fields staff kept ----
        var prefill = new GooglePlacePrefill("Fictional Grounds Café", "cafe", "primary-type", "7 Fictional St", null, null, "Adelaide", "SA", "South Australia", "5000", "AU",
            -34.9285, 138.6007, "+61 8 8212 5511", null, "https://grounds.example.test/", null, "unknown");
        var draft = new Dictionary<string, string>
        {
            ["name"] = "Fictional Grounds Café", ["kind"] = "cafe", ["line1"] = "7 Fictional St", ["suburb"] = "Adelaide", ["state"] = "SA", ["region-name"] = "South Australia",
            ["postcode"] = "5000", ["country"] = "AU", ["latitude"] = "-34.9285", ["longitude"] = "138.6007", ["phone"] = "+61 8 8212 9999", ["website"] = "https://grounds.example.test/",
            ["price-level"] = "moderate",
        };
        Check(PlaceAdminText.KeptFromPreview(draft, prefill).SequenceEqual(["name", "kind", "address", "map-point", "website"]),
            "kept: fields still as suggested; a changed phone and a price Google didn't give are manual");
        draft["line2"] = "Level 2";
        Check(!PlaceAdminText.KeptFromPreview(draft, prefill).Contains("address"), "an address part staff added makes the address manual");
        Check(PlaceAdminText.Read(k => draft.GetValueOrDefault(k), SwoovrPlaceSources.Manual, "ChIJFictional", ["name"]).Request is { GooglePlaceId: null, ProviderFields: null },
            "a manual save carries no Place ID or provider fields");
        Check(PlaceAdminText.Read(k => draft.GetValueOrDefault(k), SwoovrPlaceSources.GoogleMapsPrefill, "ChIJFictional", ["name"]).Request is { GooglePlaceId: "ChIJFictional" } r
            && r.ProviderFields!.SequenceEqual(["name"]), "a prefilled save carries them");
        // PR 879 review: the read-out names the full region too, so staff see a region-name change.
        Check(PlaceAdminText.FieldText(prefill, "address", System.Globalization.CultureInfo.InvariantCulture) == "7 Fictional St, Adelaide SA 5000, South Australia, AU"
            && PlaceAdminText.FieldText(prefill, "price-level", System.Globalization.CultureInfo.InvariantCulture) == "Not set", "comparison text");

        // PR 879 review: the address read-out shows every part a check compares, so a difference is never invisible.
        foreach (var part in PlaceRechecks.AddressParts)
        {
            var full = prefill with { AddressLine2 = "Level 2", DependentLocality = "Fictional Locality" };
            var changed = part.Name switch
            {
                "address-line-1" => full with { AddressLine1 = "9 Other Rd" }, "address-line-2" => full with { AddressLine2 = "Level 9" },
                "dependent-locality" => full with { DependentLocality = "Other Locality" }, "suburb" => full with { Suburb = "Norwood" }, "state" => full with { State = "VIC" },
                "region-name" => full with { RegionName = "Victoria" }, "postcode" => full with { Postcode = "5999" }, "country" => full with { Country = "NZ" },
                _ => throw new InvalidOperationException("no read-out check for the address part " + part.Name),
            };
            Check(PlaceAdminText.FieldText(full, "address", System.Globalization.CultureInfo.InvariantCulture) != PlaceAdminText.FieldText(changed, "address", System.Globalization.CultureInfo.InvariantCulture),
                $"the address read-out shows a changed {part.Name}");
        }

        // PR 879 review: a prefilled save carries the preview's phone extension only when staff kept the suggested phone.
        var withPhone = new Dictionary<string, string>(draft) { ["phone"] = "+61882125599" };
        Check(PlaceAdminText.Read(k => withPhone.GetValueOrDefault(k), SwoovrPlaceSources.GoogleMapsPrefill, null, ["name", "phone"], "42").Request is { PhoneExtension: "42" },
            "a kept suggested phone carries the preview's extension");
        Check(PlaceAdminText.Read(k => withPhone.GetValueOrDefault(k), SwoovrPlaceSources.GoogleMapsPrefill, null, ["name"], "42").Request is { PhoneExtension: null }
            && PlaceAdminText.Read(k => withPhone.GetValueOrDefault(k), SwoovrPlaceSources.Manual, null, ["phone"], "42").Request is { PhoneExtension: null },
            "a changed phone or a manual save carries no preview extension");

        Console.WriteLine($"PASS: {count} place re-run check checks (D530; no database or provider).");
    }
}
