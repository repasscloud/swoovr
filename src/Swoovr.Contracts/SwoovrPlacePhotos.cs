namespace Swoovr.Contracts;

/// <summary>
/// D532 (issue 828): one photo in a Google Maps preview. Token is an opaque, short-lived (15 minutes), encrypted reference bound
/// to the staff member who asked: the Google photo name inside it is never shown, logged or stored. Width and Height are the
/// original's. Authors must be shown with the photo (Google's attribution rules).
/// </summary>
public sealed record GooglePlacePhoto(string Token, int Width, int Height, IReadOnlyList<GooglePlacePhotoAuthor> Authors);

/// <summary>D532: a photographer's name and, when Google gives one, an https profile link.</summary>
public sealed record GooglePlacePhotoAuthor(string Name, string? Uri);

/// <summary>D532: imports a previewed Google photo as the place's cover (only where Places:Photos:GoogleRehostAllowed is true).</summary>
public sealed record GooglePlacePhotoImport(string? Token, string? AltText);

/// <summary>
/// D532: a place photo for staff. State: approved (the cover members see), checking, in-review or not-approved (D201 media
/// states). Source: upload or google. Link: a short-lived member link ("api/media/…") while approved, else null.
/// </summary>
public sealed record SwoovrPlacePhotoView(Guid Id, string State, string Source, string? Attribution, string? AltText, string? Link, int Width, int Height,
    DateTimeOffset AddedAt, string? AddedBy);

/// <summary>
/// D532: a place's cover for Admin › Places › the place page: the approved cover (null when none), a newer photo still being
/// checked or refused, whether uploads work on this server (media store configured) and whether a Google photo may be kept
/// (Places:Photos:GoogleRehostAllowed, DEFAULT false).
/// </summary>
public sealed record SwoovrPlaceCoverView(Guid PlaceId, SwoovrPlacePhotoView? Cover, SwoovrPlacePhotoView? Pending, bool UploadsAvailable, bool GoogleImportAllowed);

/// <summary>D532: the approved cover on the member place card: a short-lived member link, its size, alt text and credit.</summary>
public sealed record SwoovrPlaceCover(string Link, int Width, int Height, string? AltText, string? Attribution);
