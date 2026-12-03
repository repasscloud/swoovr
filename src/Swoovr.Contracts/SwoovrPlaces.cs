namespace Swoovr.Contracts;

/// <summary>D491 (issue 712): a Swoovr place as staff add or edit it. Kind: cafe, bar, restaurant, park, venue, landmark,
/// event-space; D524 adds cinema, entertainment, sport-recreation, museum-gallery, shopping.
/// D528 (issue 823): the trailing details are optional. Left out (null) they keep what is saved, so an older client's edit
/// never wipes them; to clear, send an empty Hours (no days), PriceLevel "unknown" or an empty string.</summary>
public sealed record SwoovrPlaceRequest(string? Name, string? Kind, string? AddressLine1, string? AddressLine2, string? Suburb, string? State,
    string? Postcode, string? Country, double? Latitude, double? Longitude, string? Phone, string? Website,
    SwoovrPlaceHours? Hours = null, string? TimeZone = null, string? PriceLevel = null, string? DependentLocality = null, string? RegionName = null,
    string? Source = null, string? GooglePlaceId = null, IReadOnlyList<string>? ProviderFields = null, string? PhoneExtension = null);
// D530 (PR 879 review): PhoneExtension is the preview's structured extension (digits only). The phone field has no room for
// one, so a prefilled save that kept the suggested phone (phone in ProviderFields) sends it here; any other save ignores it.
// D530 (issue 825): with Source google-maps-prefill, GooglePlaceId links the new place to the previewed Google place (unique;
// a Place ID already linked elsewhere is 409 place-linked) and ProviderFields names the canonical fields (name, kind, address,
// map-point, phone, website, hours, price-level) whose saved value is still the preview's suggestion: they are recorded as
// provider-prefill-approved, every other changed field as manual. Both are ignored for a manual save.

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
    SwoovrPlacePhone? PhoneParts = null, IReadOnlyList<string>? Attention = null, IReadOnlyList<Guid>? DuplicateOf = null,
    string? GooglePlaceId = null, DateTimeOffset? LastCheckedAt = null, string? LastCheckOutcome = null, IReadOnlyDictionary<string, string>? FieldSources = null,
    uint Revision = 0, SwoovrPlaceOwner? Owner = null, int PendingClaims = 0);
// D530 (issue 825): GooglePlaceId when linked; LastCheckOutcome found, unchanged, changed, closed, moved, not-found, quota or
// error; FieldSources maps a canonical field to manual, partner or provider-prefill-approved; Revision is the row version a
// re-run apply or a link must quote. D531 (issue 826): Owner and PendingClaims.

/// <summary>D531 (issue 826): the organisation that owns a place through an approved claim, and since when. Staff only (never members).</summary>
public sealed record SwoovrPlaceOwner(Guid OrganisationId, string Organisation, DateTimeOffset Since);

/// <summary>
/// D531: a place's ownership on its Admin page. Claims: newest first, every status (pending, approved, rejected, revoked).
/// CanChange: the caller may assign, transfer or revoke (Admin). PartnerAccounts (venue partner accounts linked to the
/// owner) and OwnerPlaces (how many places the owner holds) are for Admin only, null for Support.
/// </summary>
public sealed record SwoovrPlaceOwnership(Guid PlaceId, SwoovrPlaceOwner? Owner, IReadOnlyList<SwoovrPlaceClaimView> Claims, bool CanChange,
    int? PartnerAccounts = null, int? OwnerPlaces = null);

/// <summary>
/// D531: one claim. Status: pending, approved, rejected or revoked; EndReason: revoked or transferred. Who decided or ended
/// it and the verification reference are for Admin only (null for Support).
/// </summary>
public sealed record SwoovrPlaceClaimView(Guid Id, Guid OrganisationId, string Organisation, string Status, DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt,
    string? DecidedBy, string? Reference, DateTimeOffset? EndedAt, string? EndedBy, string? EndReason);

/// <summary>
/// D531: Admin assigns or transfers ownership. Give OrganisationId (an existing organisation) or NewOrganisation (its name,
/// created now), the verification Reference (required), and ExpectedOwnerId: the owner the page showed (null when
/// unclaimed), so a change made meanwhile is refused with 409 instead of overwritten.
/// </summary>
public sealed record SwoovrPlaceOwnerRequest(Guid? OrganisationId, string? NewOrganisation, string? Reference, Guid? ExpectedOwnerId);

/// <summary>D531: Admin ends ownership. ExpectedOwnerId is the owner the page showed.</summary>
public sealed record SwoovrPlaceOwnerRevokeRequest(Guid? ExpectedOwnerId);

/// <summary>D531: Admin approves a pending claim (Reference required) or rejects it.</summary>
public sealed record SwoovrPlaceClaimDecision(string? Reference);

/// <summary>D531: an organisation that can own places, for the ownership form. Places: how many it owns now.</summary>
public sealed record VenueOrganisationView(Guid Id, string Name, int Places);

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
    IReadOnlyList<string> Warnings, DateTimeOffset RetrievedAt, GooglePlacePrefill? Prefill = null, IReadOnlyList<SwoovrPlaceDuplicate>? Duplicates = null,
    SwoovrPlaceDuplicate? LinkedTo = null);
// D530 (issue 825): LinkedTo is the Swoovr place already linked to this Google Place ID, if any (adding it again is refused).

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

/// <summary>
/// D530 (issue 825): a manual re-run check of a linked place, for staff to compare (transient; only the outcome and time are
/// kept). Status: unchanged, changed, closed, moved, not-found, quota, error (all recorded on the place), or not-linked,
/// disabled, missing-key, rate-limited (nothing asked, nothing recorded). Current and Proposed are the canonical fields as
/// form values; Proposed only when the provider answered. Fingerprint identifies this answer: an apply quotes it with
/// Revision, and is refused when either has moved on. ProposedPlaceId: the provider now gives the place a different ID.
/// </summary>
public sealed record SwoovrPlaceCheck(string Status, string Message, uint Revision, DateTimeOffset? CheckedAt, GooglePlacePrefill? Current,
    GooglePlacePrefill? Proposed, IReadOnlyList<SwoovrPlaceCheckField> Fields, IReadOnlyList<string> Warnings, string? Fingerprint,
    string? ProposedPlaceId, string? GoogleMapsUri, string Attribution);

/// <summary>
/// D530: one canonical field in a check. Source: manual, partner, provider-prefill-approved or null (not known). Differs: the
/// provider's value is different. Selectable: staff may tick it to take the provider's value. Note: same, no-value (the
/// provider gave none, so the saved value stays), partner (partner-supplied values are kept) or null.
/// </summary>
public sealed record SwoovrPlaceCheckField(string Key, string? Source, bool Differs, bool Selectable, string? Note);

/// <summary>D530: take the provider's value for the fields named (each opted in), for the check quoted by Revision and Fingerprint.</summary>
public sealed record SwoovrPlaceCheckApply(uint Revision, string? Fingerprint, IReadOnlyList<string>? Fields);

/// <summary>D530: an applied check: the place as saved, the fields taken and the place's new check outcome.</summary>
public sealed record SwoovrPlaceCheckApplied(SwoovrPlaceAdminView Place, IReadOnlyList<string> Applied, string Outcome);

/// <summary>
/// D530: a duplicate review before linking an existing place to a Google Maps place. Status as a preview (found, disabled,
/// invalid-url, …). The comparisons use the place's own, independently sourced name, suburb, postcode and map point.
/// LinkedTo: another Swoovr place already linked to this Place ID (linking is then refused). Nothing is saved.
/// </summary>
public sealed record SwoovrPlaceLinkReview(string Status, string Message, uint Revision, string? PlaceId, string? Name, string? FormattedAddress,
    bool? SameName, bool? SameSuburb, bool? SamePostcode, double? DistanceMetres, SwoovrPlaceDuplicate? LinkedTo, bool AlreadyLinked,
    IReadOnlyList<string> Warnings, string? GoogleMapsUri, string Attribution);

/// <summary>D530: link the place to the reviewed Place ID (Revision as reviewed). The provider is asked again; nothing else changes.</summary>
public sealed record SwoovrPlaceLinkRequest(string? PlaceId, uint Revision);
