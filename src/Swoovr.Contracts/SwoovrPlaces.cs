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
