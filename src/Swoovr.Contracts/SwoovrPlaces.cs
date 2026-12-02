namespace Swoovr.Contracts;

/// <summary>D491 (issue 712): a Swoovr place as staff add or edit it. Kind: cafe, bar, restaurant, park, venue, landmark,
/// event-space; D524 adds cinema, entertainment, sport-recreation, museum-gallery, shopping.
/// D528 (issue 823): the trailing details are optional. Left out (null) they keep what is saved, so an older client's edit
/// never wipes them; to clear, send an empty Hours (no days), PriceLevel "unknown" or an empty string.</summary>
public sealed record SwoovrPlaceRequest(string? Name, string? Kind, string? AddressLine1, string? AddressLine2, string? Suburb, string? State,
    string? Postcode, string? Country, double? Latitude, double? Longitude, string? Phone, string? Website,
    SwoovrPlaceHours? Hours = null, string? TimeZone = null, string? PriceLevel = null, string? DependentLocality = null, string? RegionName = null,
    string? Source = null);

/// <summary>D529 (issue 824): where a saved form's values came from, recorded in the audit entry (never stored on the place).</summary>
public static class SwoovrPlaceSources
{
    /// <summary>Typed by staff (also the meaning of no source).</summary>
    public const string Manual = "manual";
    /// <summary>Staff retrieved a Google Maps preview into the form, then reviewed and saved it.</summary>
    public const string GoogleMapsPrefill = "google-maps-prefill";
}

/// <summary>D491: a Swoovr place in Admin › Places. Status: listed, claimed or retired. D528 adds the optional details.</summary>
public sealed record SwoovrPlaceAdminView(Guid Id, string Name, string Kind, string AddressLine1, string? AddressLine2, string Suburb, string? State,
    string? Postcode, string Country, double? Latitude, double? Longitude, string? Phone, string? Website, string Status, string Address,
    string? AddedBy, DateTimeOffset AddedAt, string? UpdatedBy, DateTimeOffset UpdatedAt, bool CanEdit,
    SwoovrPlaceHours? Hours = null, string? TimeZone = null, string PriceLevel = "unknown", string? DependentLocality = null, string? RegionName = null,
    SwoovrPlacePhone? PhoneParts = null, IReadOnlyList<string>? Attention = null, IReadOnlyList<Guid>? DuplicateOf = null);

/// <summary>D491: a Swoovr place offered in the meet-up place type-ahead. Claimed: a business runs it (violet mark), else teal.</summary>
public sealed record SwoovrPlaceMatch(Guid Id, string Name, string Kind, string Address, bool Claimed);

/// <summary>
/// D528: one opening in the venue's local time, "HH:mm". NextDay: it closes the following day (overnight); midnight is
/// "00:00" with NextDay.
/// </summary>
public sealed record SwoovrPlaceInterval(string Opens, string Closes, bool NextDay = false);

/// <summary>D528: a weekday's hours. Day: sunday … saturday. State: open (with intervals), closed or open-24h.</summary>
public sealed record SwoovrPlaceDayHours(string Day, string State, IReadOnlyList<SwoovrPlaceInterval>? Intervals = null);

/// <summary>D528: usual weekly hours. A weekday that isn't listed is unknown, never closed.</summary>
public sealed record SwoovrPlaceHours(IReadOnlyList<SwoovrPlaceDayHours> Days);

/// <summary>D528 (D524 parts): a valid phone number split up. E164 has no extension.</summary>
public sealed record SwoovrPlacePhone(string E164, string CountryCallingCode, string? AreaCode, string Subscriber, string? Extension);

/// <summary>D528: the venue's hours on its own date now (in its time zone), and an overnight opening from the day before that
/// is still running. Only sent when that can be said reliably.</summary>
public sealed record SwoovrPlaceToday(string Date, SwoovrPlaceDayHours Hours, SwoovrPlaceInterval? FromYesterday);

/// <summary>
/// D528 (issue 823): the place information card a member opens from a meet-up. Listed and claimed places only; unknown
/// details are null (PriceLevel "unknown"). No provider data, ratings, reviews or owner contact details.
/// </summary>
public sealed record SwoovrPlaceDetails(Guid Id, string Name, string Kind, bool Claimed, string Address, string Country, string? Phone,
    SwoovrPlacePhone? PhoneParts, string? Website, SwoovrPlaceHours? Hours, string? TimeZone, string PriceLevel, SwoovrPlaceToday? Today,
    SwoovrPlaceCover? Cover = null);
/// <summary>D523 (issue 821): a Google Maps link to preview. Posted so the link stays out of URLs and access logs.</summary>
public sealed record GooglePlacePreviewRequest(string? Url);

/// <summary>
/// D523: a transient Google Maps preview for staff (Support or Admin). Status: found, disabled, missing-key, invalid-url,
/// ambiguous, not-found, quota, rate-limited or upstream-error; Place only when found. MissingFields: the requested
/// fields Google didn't return (Place Details names, e.g. websiteUri). Warnings: closed-permanently, closed-temporarily,
/// no-opening-hours, website-not-https. Nothing in it is saved: staff copy what they check into the place form.
/// </summary>
public sealed record GooglePlacePreview(string Status, string Message, GooglePlaceDetails? Place, IReadOnlyList<string> MissingFields,
    IReadOnlyList<string> Warnings, DateTimeOffset RetrievedAt, GooglePlacePrefill? Prefill = null, IReadOnlyList<SwoovrPlaceDuplicate>? Duplicates = null);

/// <summary>
/// D529 (issue 824): a found preview turned into Swoovr's own form values by D524's normaliser (country-aware address, phone
/// parts, kind) and D528's details (weekly hours, price level). A suggestion for staff to review and edit; nothing is saved.
/// KindSource: primary-type, secondary-type or fallback. TimeZone is never suggested (Google gives an offset, not a zone).
/// </summary>
public sealed record GooglePlacePrefill(string? Name, string Kind, string KindSource, string? AddressLine1, string? AddressLine2, string? DependentLocality,
    string? Suburb, string? State, string? RegionName, string? Postcode, string? Country, double? Latitude, double? Longitude, string? Phone,
    SwoovrPlacePhone? PhoneParts, string? Website, SwoovrPlaceHours? Hours, string PriceLevel);

/// <summary>D529: a saved place a preview may repeat (same name in the same suburb or close by). Status: listed, claimed or retired.</summary>
public sealed record SwoovrPlaceDuplicate(Guid Id, string Name, string Address, string Status);

/// <summary>D529: whether Google Maps previews can run on this server (without calling Google). Status: ready, disabled or missing-key.
/// D532 (issue 828): PhotoImport says whether a previewed Google photo may be kept as a cover here (Places:Photos:GoogleRehostAllowed).</summary>
public sealed record GooglePlaceAvailability(bool Available, string Status, string Message, bool PhotoImport = false);

/// <summary>D523: the place as Google returned it, typed (never the raw response). Attribution must be shown with it.</summary>
public sealed record GooglePlaceDetails(string PlaceId, string? Name, string? PrimaryType, IReadOnlyList<string> Types, string? FormattedAddress,
    IReadOnlyList<GooglePlaceAddressPart> AddressParts, GooglePlacePostalAddress? PostalAddress, double? Latitude, double? Longitude,
    string? InternationalPhone, string? NationalPhone, string? Website, IReadOnlyList<GooglePlaceOpeningPeriod> OpeningPeriods,
    IReadOnlyList<string> WeekdayHours, string? BusinessStatus, string? PriceLevel, string? GoogleMapsUri, int? UtcOffsetMinutes, string Attribution,
    IReadOnlyList<GooglePlacePhoto>? Photos = null);

public sealed record GooglePlaceAddressPart(string? LongText, string? ShortText, IReadOnlyList<string> Types);

public sealed record GooglePlacePostalAddress(string? RegionCode, string? PostalCode, string? AdministrativeArea, string? Locality, string? Sublocality,
    IReadOnlyList<string> AddressLines);

/// <summary>Day 0 is Sunday. No close: open around the clock.</summary>
public sealed record GooglePlaceOpeningPeriod(int OpenDay, int OpenHour, int OpenMinute, int? CloseDay, int? CloseHour, int? CloseMinute);
