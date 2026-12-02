using Swoovr.Domain;
using Swoovr.Infrastructure.Places;

// D524 (issue 822): provider place details -> canonical address, phone parts and kind. Every fixture is synthetic, shaped
// like a Google Places (New) response; 2KW is the owner's regression fixture (issue 822).
static class PlaceNormalizationChecks
{
    static PlaceAddressComponent C(string longText, string? shortText, params string[] types) => new(longText, shortText ?? longText, types);

    static PlaceAddressComponent[] TwoKw() =>
    [
        C("2", null, "street_number"),
        C("King William Street", "King William St", "route"),
        C("Adelaide", null, "locality", "political"),
        C("City of Adelaide", null, "administrative_area_level_2", "political"),
        C("South Australia", "SA", "administrative_area_level_1", "political"),
        C("Australia", "AU", "country", "political"),
        C("5000", null, "postal_code"),
    ];

    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Place normalisation: " + label); count++; }
        var phones = new LibPhonePlacePhoneNormalizer();
        var normalizer = new PlaceDetailsNormalizer(phones);

        // 2KW regression fixture.
        var twoKw = normalizer.Normalize(new PlaceSourceDetails("2KW", TwoKw(), FormattedAddress: "2 King William St, Adelaide SA 5000, Australia",
            Latitude: -34.9217497, Longitude: 138.5998004, InternationalPhone: "+61 8 8212 5511", NationalPhone: "(08) 8212 5511",
            PrimaryType: "bar", Types: ["bar", "restaurant", "food", "point_of_interest", "establishment"]));
        Check(twoKw.Name == "2KW" && twoKw.Kind is { Kind: SwoovrPlaceKind.Bar, Source: PlaceKindSource.PrimaryType }, "2KW: name and Bar");
        Check(twoKw.Address is { Line1: "2 King William Street", Line2: null, Locality: "Adelaide", Region: "SA", RegionName: "South Australia",
            Postcode: "5000", CountryCode: "AU", Latitude: -34.9217497, Longitude: 138.5998004 }, "2KW: canonical address");
        Check(twoKw.Address!.Display == "2 King William Street, Adelaide SA 5000, Australia", "2KW: display address in the D491 card format");
        Check(twoKw.ProviderFormattedAddress == "2 King William St, Adelaide SA 5000, Australia", "2KW: provider's formatted address kept apart");
        Check(twoKw.Phone is { E164: "+61882125511", CountryCallingCode: "+61", AreaCode: "8", Subscriber: "8212 5511", Extension: null, RegionCode: "AU", Type: "fixed-line" },
            "2KW: +61 / 8 / 8212 5511");
        Check(SwoovrPlacePolicy.Problem(twoKw.Name, SwoovrPlacePolicy.Wire(twoKw.Kind.Kind), twoKw.Address.Line1, twoKw.Address.Line2, twoKw.Address.Locality,
            twoKw.Address.Region, twoKw.Address.Postcode, twoKw.Address.CountryCode, twoKw.Address.Latitude, twoKw.Address.Longitude, twoKw.Phone!.International, null) is null,
            "2KW: the result passes the existing place rules");

        // Order never matters: every permutation of the components gives the same address.
        var shuffled = TwoKw();
        var random = new Random(822);
        for (var i = 0; i < 25; i++)
        {
            random.Shuffle(shuffled);
            if (PlaceAddressNormalizer.Normalize(shuffled, null, -34.9217497, 138.5998004) != twoKw.Address) Check(false, "shuffled components");
        }
        Check(true, "shuffled components give the same address");
        Check(PlaceCategoryMapper.Map(null, ["establishment", "restaurant", "bar", "food"]) == PlaceCategoryMapper.Map(null, ["bar", "food", "establishment", "restaurant"]),
            "shuffled types give the same kind");

        // The council is never the suburb; missing parts are never invented.
        var council = PlaceAddressNormalizer.Normalize([C("City of Adelaide", null, "administrative_area_level_2"), C("Australia", "AU", "country"), C("5000", null, "postal_code")], null)!;
        Check(council is { Locality: null, Line1: null, Region: null, Postcode: "5000" } && council.Display == "5000, Australia", "council not used as suburb; nothing invented");
        Check(PlaceAddressNormalizer.Normalize([C("2", null, "street_number"), C("Australia", "AU", "country")], null) is { Line1: null }, "a lone house number is not a street");
        Check(PlaceAddressNormalizer.Normalize([C("Adelaide", null, "locality")], null) is null, "no country: no address");
        Check(PlaceAddressNormalizer.Normalize([C("Australia", "Australia", "country")], null) is null, "country must be ISO alpha-2");
        Check(PlaceAddressNormalizer.Normalize(null, new PlacePostalAddress("nz", "1010", null, "Auckland", null, ["1 Queen Street"])) is
            { CountryCode: "NZ", Line1: "1 Queen Street", Locality: "Auckland", Postcode: "1010", Display: "1 Queen Street, Auckland 1010, New Zealand" },
            "postal address fills gaps");
        Check(PlaceAddressNormalizer.Normalize([.. TwoKw(), C("Australia", "AU", "country")], new PlacePostalAddress("NZ", null, null, null, null, null))!.CountryCode == "AU",
            "the country component wins over the postal region code");
        Check(PlaceAddressNormalizer.Normalize([.. TwoKw(), C("x", null, "unknown_future_type"), new(null, null, null), new("", "", ["locality"])], null) == PlaceAddressNormalizer.Normalize(TwoKw(), null),
            "unknown, empty and malformed components ignored");
        Check(PlaceAddressNormalizer.Normalize(TwoKw(), null, 91, 0) is { Latitude: null, Longitude: null }, "invalid map point dropped");

        // Address line 2: unit and floor, as given.
        var unit = PlaceAddressNormalizer.Normalize([.. TwoKw(), C("Level 2", null, "floor"), C("Suite 5", null, "subpremise")], null)!;
        Check(unit is { Line1: "2 King William Street", Line2: "Suite 5, Level 2" } && unit.Display == "2 King William Street, Suite 5, Level 2, Adelaide SA 5000, Australia", "address line 2");

        // AU suburb fallback when Google gives no locality.
        Check(PlaceAddressNormalizer.Normalize([C("12", null, "street_number"), C("Jetty Road", null, "route"), C("Glenelg", null, "sublocality_level_1", "sublocality"),
            C("City of Holdfast Bay", null, "administrative_area_level_2"), C("South Australia", "SA", "administrative_area_level_1"), C("Australia", "AU", "country")], null)
            is { Locality: "Glenelg", Region: "SA", Postcode: null }, "AU: sublocality fallback, never the council");

        // United Kingdom: post town; a village inside it is the dependent locality.
        var uk = PlaceAddressNormalizer.Normalize([C("10", null, "street_number"), C("Fictional Lane", null, "route"), C("Grasmere", null, "locality"),
            C("Ambleside", null, "postal_town"), C("Cumbria", null, "administrative_area_level_2"), C("England", null, "administrative_area_level_1"),
            C("United Kingdom", "GB", "country"), C("LA22 9SH", null, "postal_code")], null)!;
        Check(uk is { Line1: "10 Fictional Lane", Locality: "Ambleside", DependentLocality: "Grasmere", Postcode: "LA22 9SH" }
            && uk.Display == "10 Fictional Lane, Grasmere, Ambleside LA22 9SH, United Kingdom", "UK: post town and postcode");

        // United States: state short, ZIP+4.
        var us = PlaceAddressNormalizer.Normalize([C("350", null, "street_number"), C("5th Avenue", "5th Ave", "route"), C("New York", null, "locality"),
            C("New York County", null, "administrative_area_level_2"), C("New York", "NY", "administrative_area_level_1"), C("United States", "US", "country"),
            C("10118", null, "postal_code"), C("0110", null, "postal_code_suffix")], null)!;
        Check(us is { Line1: "350 5th Avenue", Region: "NY", Postcode: "10118-0110" } && us.Display == "350 5th Avenue, New York, NY 10118-0110, United States", "US: state and ZIP");

        // Spain: number after the street; postcode before the town.
        var es = PlaceAddressNormalizer.Normalize([C("42", null, "street_number"), C("Calle de Alcalá", null, "route"), C("Madrid", null, "locality"),
            C("Madrid", "M", "administrative_area_level_2"), C("Comunidad de Madrid", "MD", "administrative_area_level_1"), C("Spain", "ES", "country"), C("28014", null, "postal_code")], null)!;
        Check(es is { Line1: "Calle de Alcalá, 42", Region: "Comunidad de Madrid" } && es.Display == "Calle de Alcalá, 42, 28014 Madrid, Spain", "ES: street then number");
        Check(PlaceAddressNormalizer.Normalize([C("12", null, "street_number"), C("Musterstraße", null, "route"), C("Berlin", null, "locality"), C("Germany", "DE", "country"), C("10115", null, "postal_code")], null)!
            .Display == "Musterstraße 12, 10115 Berlin, Germany", "DE: street then number");
        Check(PlaceAddressNormalizer.Normalize([C("12", null, "street_number"), C("Rue de Rivoli", null, "route"), C("Paris", null, "locality"), C("France", "FR", "country"), C("75001", null, "postal_code")], null)!
            .Display == "12 Rue de Rivoli, 75001 Paris, France", "FR: number then street, postcode then town");

        // Japan, Latin and Japanese script.
        var jpLatin = PlaceAddressNormalizer.Normalize([C("2", null, "premise"), C("1", null, "sublocality_level_3"), C("1-chōme", null, "sublocality_level_2"),
            C("Marunouchi", null, "sublocality_level_1"), C("Chiyoda City", null, "locality"), C("Tokyo", null, "administrative_area_level_1"),
            C("Japan", "JP", "country"), C("100-0005", null, "postal_code")], null)!;
        Check(jpLatin is { Line1: "1-chōme-1-2", Locality: "Chiyoda City", DependentLocality: "Marunouchi", Region: "Tokyo", Postcode: "100-0005" }
            && jpLatin.Display == "1-chōme-1-2, Marunouchi, Chiyoda City, Tokyo 100-0005, Japan", "JP: Latin script blocks");
        var jpNative = PlaceAddressNormalizer.Normalize([C("２", null, "premise"), C("１", null, "sublocality_level_3"), C("１丁目", null, "sublocality_level_2"),
            C("丸の内", null, "sublocality_level_1"), C("千代田区", null, "locality"), C("東京都", null, "administrative_area_level_1"),
            C("日本", "JP", "country"), C("100-0005", null, "postal_code")], null)!;
        Check(jpNative is { Line1: "１丁目１-２", Locality: "千代田区" } && jpNative.Display == "100-0005 東京都千代田区丸の内１丁目１-２, Japan", "JP: native script, large to small");

        // Codex review (PR 864): road-name addresses in block countries keep the street and its number; blocks only for block style.
        var kr = PlaceAddressNormalizer.Normalize([C("110", null, "street_number"), C("Sejong-daero", null, "route"), C("Jung District", null, "sublocality_level_1"),
            C("Seoul", null, "administrative_area_level_1"), C("South Korea", "KR", "country"), C("04524", null, "postal_code")], null)!;
        Check(kr is { Line1: "110 Sejong-daero", Line2: null, Locality: "Jung District", Region: "Seoul", Postcode: "04524" }
            && kr.Display == "110 Sejong-daero, Jung District, Seoul 04524, South Korea", "KR: route and number kept (Latin)");
        var krNative = PlaceAddressNormalizer.Normalize([C("110", null, "street_number"), C("세종대로", null, "route"), C("중구", null, "sublocality_level_1"),
            C("서울특별시", null, "administrative_area_level_1"), C("대한민국", "KR", "country"), C("04524", null, "postal_code")], null)!;
        Check(krNative is { Line1: "세종대로 110" } && krNative.Display == "04524 서울특별시 중구 세종대로 110, South Korea", "KR: route and number kept (native)");
        var krBuilding = PlaceAddressNormalizer.Normalize([C("110", null, "street_number"), C("Sejong-daero", null, "route"), C("Fictional Tower", null, "premise"),
            C("Seoul", null, "locality"), C("South Korea", "KR", "country")], null)!;
        Check(krBuilding is { Line1: "110 Sejong-daero", Line2: "Fictional Tower" }, "KR: a building never replaces the street");
        var jpMixed = PlaceAddressNormalizer.Normalize([C("Chūō-dōri", null, "route"), C("2", null, "premise"), C("1", null, "sublocality_level_3"),
            C("4-chōme", null, "sublocality_level_2"), C("Ginza", null, "sublocality_level_1"), C("Chūō City", null, "locality"), C("Japan", "JP", "country")], null)!;
        Check(jpMixed is { Line1: "Chūō-dōri 4-chōme-1-2", DependentLocality: "Ginza" }, "JP: a route without a number is kept with the blocks");
        Check(PlaceAddressNormalizer.Normalize([C("Chūō-dōri", null, "route"), C("Chūō City", null, "locality"), C("Japan", "JP", "country")], null) is { Line1: "Chūō-dōri" },
            "JP: a lone route is the street");
        Check(PlaceAddressNormalizer.Normalize([C("8", null, "street_number"), C("Chūō-dōri", null, "route"), C("1-chōme", null, "sublocality_level_2"),
            C("Chūō City", null, "locality"), C("Japan", "JP", "country")], new PlacePostalAddress("JP", null, null, null, null, ["1-chōme-8"])) is { Line1: "8 Chūō-dōri" },
            "JP: a street with its number wins over blocks and postal lines");

        // Codex review round 2 (PR 864): no input part is silently dropped.
        Check(PlaceAddressNormalizer.Normalize(null, new PlacePostalAddress("AU", "5000", "SA", "Adelaide", null, ["10 Example Street", "Suite 4"])) is
            { Line1: "10 Example Street", Line2: "Suite 4", Locality: "Adelaide", Postcode: "5000" }, "AU postal-only: extra postal lines kept as line 2");
        Check(PlaceAddressNormalizer.Normalize(null, new PlacePostalAddress("AU", null, null, "Adelaide", null, ["10 Example Street", "Suite 4", "Level 2"])) is
            { Line2: "Suite 4, Level 2" }, "every extra postal line kept, in order");
        Check(PlaceAddressNormalizer.Normalize(TwoKw(), new PlacePostalAddress("AU", null, null, null, null, ["2 King William Street", "Suite 4"])) is
            { Line1: "2 King William Street", Line2: "Suite 4" }, "components plus a postal unit line: the unit is kept");
        Check(PlaceAddressNormalizer.Normalize([.. TwoKw(), C("Suite 4", null, "subpremise")], new PlacePostalAddress("AU", null, null, null, null, ["2 King William Street", "Suite 4"])) is
            { Line2: "Suite 4" }, "a unit given both ways is written once");
        Check(PlaceAddressNormalizer.Normalize([C("Fictional House", null, "premise"), C("Ambleside", null, "postal_town"), C("United Kingdom", "GB", "country")],
            new PlacePostalAddress("GB", null, null, null, null, ["Fictional House", "Fictional Lane"])) is { Line1: "Fictional House", Line2: "Fictional Lane" },
            "no route: postal lines kept, the building not repeated");
        Check(PlaceAddressNormalizer.Normalize([C("Fictional House", null, "premise"), C("Ambleside", null, "postal_town"), C("United Kingdom", "GB", "country")],
            new PlacePostalAddress("GB", null, null, null, null, ["Fictional Lane"])) is { Line1: "Fictional Lane", Line2: "Fictional House" },
            "no route: a building not in the postal line goes to line 2");
        Check(PlaceAddressNormalizer.Normalize(TwoKw(), null) is { Line2: null } && PlaceAddressNormalizer.Normalize([.. TwoKw(), C("2", null, "subpremise")], null) is { Line2: "2" },
            "a unit equal to part of the street is still kept");
        Check(PlaceAddressNormalizer.Normalize([C("110", null, "street_number"), C("세종대로", null, "route"), C("태평로1가", null, "sublocality_level_2"),
            C("서울특별시", null, "administrative_area_level_1"), C("대한민국", "KR", "country")], null) is { Line1: "세종대로 110", Line2: "태평로1가" },
            "KR road-name address: the reference dong kept on line 2");
        Check(PlaceAddressNormalizer.Normalize([C("1-chōme", null, "sublocality_level_2"), C("Japan", "JP", "country")], new PlacePostalAddress("JP", null, null, null, null, ["1-chōme-8", "Fictional Building 3F"])) is
            { Line1: "1-chōme-8", Line2: "Fictional Building 3F" }, "JP postal lines: the second line kept");

        // A country without postcodes.
        var ae = PlaceAddressNormalizer.Normalize([C("1", null, "street_number"), C("Sheikh Mohammed bin Rashid Boulevard", null, "route"), C("Dubai", null, "locality"),
            C("Dubai", null, "administrative_area_level_1"), C("United Arab Emirates", "AE", "country")], null)!;
        Check(ae is { Postcode: null } && ae.Display == "1 Sheikh Mohammed bin Rashid Boulevard, Dubai, United Arab Emirates", "AE: no postcode invented");

        // Phones: international, national with the place's country, mobiles, non-geographic, extensions, leading zeros.
        Check(phones.Normalize("(08) 8212 5511", "AU") is { E164: "+61882125511", AreaCode: "8", Subscriber: "8212 5511" }, "AU national form with the place's country");
        Check(phones.Normalize("(08) 8212 5511", null) is null, "a national form without a country is not guessed");
        Check(phones.Normalize("0412 345 678", "AU") is { E164: "+61412345678", AreaCode: null, Subscriber: "412 345 678", Type: "mobile" }, "AU mobile: no area code");
        Check(phones.Normalize("1800 123 456", "AU") is { E164: "+611800123456", AreaCode: null, Type: "toll-free" }, "AU toll-free: non-geographic");
        Check(phones.Normalize("+44 20 7946 0958", "AU") is { CountryCallingCode: "+44", AreaCode: "20", Subscriber: "7946 0958", RegionCode: "GB" }, "UK London: the number's own country wins");
        Check(phones.Normalize("+44 7400 123456", null) is { AreaCode: null, Subscriber: "7400 123456", Type: "mobile" }, "UK mobile");
        Check(phones.Normalize("+1 201-555-0123 ext. 42", null) is { E164: "+12015550123", AreaCode: "201", Subscriber: "555-0123", Extension: "42" }, "US with an extension");
        Check(phones.Normalize("+39 06 1234 5678", null) is { E164: "+390612345678", AreaCode: "06", Subscriber: "1234 5678" }, "Italy keeps its leading zero");
        Check(phones.Normalize("+81 3-1234-5678", null) is { CountryCallingCode: "+81", AreaCode: "3", Subscriber: "1234-5678" }, "Japan Tokyo");
        Check(phones.Normalize("+34 912 34 56 78", null) is { E164: "+34912345678", CountryCallingCode: "+34" }, "Spain");
        Check(phones.Normalize("call us", "AU") is null && phones.Normalize("+61 1", null) is null && phones.Normalize("", "AU") is null, "invalid numbers refused");
        Check(normalizer.Normalize(new PlaceSourceDetails("x", TwoKw(), InternationalPhone: "nonsense", NationalPhone: "(08) 8212 5511")).Phone?.E164 == "+61882125511",
            "national number used when the international one is unreadable");

        // Kinds: primary type first, a specific secondary type next, Venue last; generic types never decide.
        Check(PlaceCategoryMapper.Map("restaurant", ["bar"]) is { Kind: SwoovrPlaceKind.Restaurant, Source: PlaceKindSource.PrimaryType }, "primary type wins");
        Check(PlaceCategoryMapper.Map("point_of_interest", ["establishment", "food", "bar"]) is { Kind: SwoovrPlaceKind.Bar, Source: PlaceKindSource.SecondaryType, MatchedType: "bar" },
            "generic primary type never overrides");
        Check(PlaceCategoryMapper.Map(null, ["establishment", "food", "point_of_interest"]) is { Kind: SwoovrPlaceKind.Venue, Source: PlaceKindSource.Fallback }, "Venue fallback");
        Check(PlaceCategoryMapper.Map("unknown_future_type", null).Kind == SwoovrPlaceKind.Venue, "unknown type falls back");
        Check(PlaceCategoryMapper.Map(null, ["shopping_mall", "movie_theater"]).Kind == SwoovrPlaceKind.Cinema, "the more specific secondary kind");
        Check(PlaceCategoryMapper.Map(null, ["restaurant", "cafe"]).Kind == SwoovrPlaceKind.Cafe, "café over restaurant");
        Check(PlaceCategoryMapper.Map("thai_restaurant", null).Kind == SwoovrPlaceKind.Restaurant && PlaceCategoryMapper.Map("coffee_shop", null).Kind == SwoovrPlaceKind.Cafe,
            "cuisine and coffee types");
        Check(PlaceCategoryMapper.Map("museum", null).Kind == SwoovrPlaceKind.MuseumGallery && PlaceCategoryMapper.Map("art_gallery", null).Kind == SwoovrPlaceKind.MuseumGallery,
            "museum and gallery");
        Check(PlaceCategoryMapper.Map("gym", null).Kind == SwoovrPlaceKind.SportRecreation && PlaceCategoryMapper.Map("bowling_alley", null).Kind == SwoovrPlaceKind.Entertainment
            && PlaceCategoryMapper.Map("shopping_mall", null).Kind == SwoovrPlaceKind.Shopping && PlaceCategoryMapper.Map("park", null).Kind == SwoovrPlaceKind.Park
            && PlaceCategoryMapper.Map("parking", ["car_park"]).Kind == SwoovrPlaceKind.Venue, "sport, entertainment, shopping, park (not parking)");
        Check(PlaceCategoryMapper.Map("TOURIST_ATTRACTION ", null) is { Kind: SwoovrPlaceKind.Landmark, MatchedType: "tourist_attraction" }, "types are matched case-insensitively");

        // Existing kinds keep their names and positions (D491 data); the five new ones are appended.
        Check((int)SwoovrPlaceKind.Cafe == 0 && (int)SwoovrPlaceKind.EventSpace == 6 && (int)SwoovrPlaceKind.Shopping == 11, "kind positions stable");
        Check(Enum.GetValues<SwoovrPlaceKind>().All(k => k.ToString().Length <= 16), "kind names fit the column");
        Console.WriteLine($"PASS: place normalisation (D524, issue 822), {count} checks.");
    }
}
