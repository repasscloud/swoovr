namespace Swoovr.Contracts;

/// <summary>D491 (issue 712): a Swoovr place as staff add or edit it. Kind: cafe, bar, restaurant, park, venue, landmark,
/// event-space; D524 adds cinema, entertainment, sport-recreation, museum-gallery, shopping.</summary>
public sealed record SwoovrPlaceRequest(string? Name, string? Kind, string? AddressLine1, string? AddressLine2, string? Suburb, string? State,
    string? Postcode, string? Country, double? Latitude, double? Longitude, string? Phone, string? Website);

/// <summary>D491: a Swoovr place in Admin › Places. Status: listed, claimed or retired.</summary>
public sealed record SwoovrPlaceAdminView(Guid Id, string Name, string Kind, string AddressLine1, string? AddressLine2, string Suburb, string? State,
    string? Postcode, string Country, double? Latitude, double? Longitude, string? Phone, string? Website, string Status, string Address,
    string? AddedBy, DateTimeOffset AddedAt, string? UpdatedBy, DateTimeOffset UpdatedAt, bool CanEdit);

/// <summary>D491: a Swoovr place offered in the meet-up place type-ahead. Claimed: a business runs it (violet mark), else teal.</summary>
public sealed record SwoovrPlaceMatch(Guid Id, string Name, string Kind, string Address, bool Claimed);

/// <summary>D523 (issue 821): a Google Maps link to preview. Posted so the link stays out of URLs and access logs.</summary>
public sealed record GooglePlacePreviewRequest(string? Url);

/// <summary>
/// D523: a transient Google Maps preview for staff (Support or Admin). Status: found, disabled, missing-key, invalid-url,
/// ambiguous, not-found, quota, rate-limited or upstream-error; Place only when found. MissingFields: the requested
/// fields Google didn't return (Place Details names, e.g. websiteUri). Warnings: closed-permanently, closed-temporarily,
/// no-opening-hours, website-not-https. Nothing in it is saved: staff copy what they check into the place form.
/// </summary>
public sealed record GooglePlacePreview(string Status, string Message, GooglePlaceDetails? Place, IReadOnlyList<string> MissingFields,
    IReadOnlyList<string> Warnings, DateTimeOffset RetrievedAt);

/// <summary>D523: the place as Google returned it, typed (never the raw response). Attribution must be shown with it.</summary>
public sealed record GooglePlaceDetails(string PlaceId, string? Name, string? PrimaryType, IReadOnlyList<string> Types, string? FormattedAddress,
    IReadOnlyList<GooglePlaceAddressPart> AddressParts, GooglePlacePostalAddress? PostalAddress, double? Latitude, double? Longitude,
    string? InternationalPhone, string? NationalPhone, string? Website, IReadOnlyList<GooglePlaceOpeningPeriod> OpeningPeriods,
    IReadOnlyList<string> WeekdayHours, string? BusinessStatus, string? PriceLevel, string? GoogleMapsUri, int? UtcOffsetMinutes, string Attribution);

public sealed record GooglePlaceAddressPart(string? LongText, string? ShortText, IReadOnlyList<string> Types);

public sealed record GooglePlacePostalAddress(string? RegionCode, string? PostalCode, string? AdministrativeArea, string? Locality, string? Sublocality,
    IReadOnlyList<string> AddressLines);

/// <summary>Day 0 is Sunday. No close: open around the clock.</summary>
public sealed record GooglePlaceOpeningPeriod(int OpenDay, int OpenHour, int OpenMinute, int? CloseDay, int? CloseHour, int? CloseMinute);
