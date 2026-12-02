using System.Text.RegularExpressions;
using Swoovr.Contracts;

namespace Swoovr.Admin;

/// <summary>
/// D532 (issue 828): Admin wording and links for place photos: the Google photo grid (Add a place and the place page), the
/// cover's states and the refusals from the cover routes.
/// </summary>
public static partial class PlacePhotoText
{
    public const string GooglePhotoImportOff =
        "These photos are a preview only: this server isn't set up to keep Google Maps photos. To add a cover, upload a photo you're authorised to use.";

    /// <summary>Admin's own no-store image route for a previewed Google photo (the token is opaque and expires).</summary>
    public static string GooglePhotoUrl(string token, string size) => $"/places/google-photos/{Uri.EscapeDataString(token)}?size={size}";

    /// <summary>A preview token as the API issues it (base64url, bounded), checked before Admin forwards it.</summary>
    public static bool ValidToken(string? token) => token is { Length: > 40 and <= 4096 } && Token().IsMatch(token);

    public static string PhotoCredit(IReadOnlyList<GooglePlacePhotoAuthor> authors) =>
        authors.Count == 0 ? "Google Maps" : "Photo: " + string.Join(", ", authors.Select(a => a.Name));

    /// <summary>The cover's state for staff.</summary>
    public static string State(string state) => state switch
    {
        "approved" => "Approved: members see it",
        "checking" => "Being checked",
        "in-review" => "Waiting for photo review",
        "removed" => "Removed",
        _ => "Not approved",
    };

    public static string Source(string source) => source == "google" ? "From Google Maps" : "Uploaded by staff";

    /// <summary>Refusals from the cover and Google photo routes, then the usual photo and staff refusals.</summary>
    public static string Refusal(int status, string? code) => (status, code) switch
    {
        (_, "google-photo-import-off") => GooglePhotoImportOff,
        (_, "google-photo-expired") => "That photo's preview has expired. Retrieve the place from Google Maps again, then choose the photo.",
        (_, "google-photo-rate-limited") => "Too many Google Maps photos just now. Wait a minute and try again.",
        (_, "google-photo-quota") => "Google Maps' usage limit has been reached. Try again later, or upload a photo you're authorised to use.",
        (_, "google-photo-timeout") => "Google Maps didn't send the photo in time. Try again in a moment.",
        (_, "google-photo-unavailable") => "Google Maps photos aren't available on this server.",
        (_, "google-photo-upstream") => "Google Maps didn't send the photo properly. Try again later, or upload a photo you're authorised to use.",
        (400, "invalid-request") => "Keep the description and the credit short, on one line.",
        _ => BotText.PhotoRefusal(status, code),
    };

    /// <summary>The neutral tile Admin shows when a preview photo can't be loaded (expired, limited, or Google failed).</summary>
    public const string UnavailableSvg = """<svg xmlns="http://www.w3.org/2000/svg" width="320" height="240" viewBox="0 0 320 240"><rect width="320" height="240" fill="gray" fill-opacity=".14"/><text x="160" y="126" text-anchor="middle" font-family="Helvetica Neue, Helvetica, Arial, sans-serif" font-size="16" fill="gray">Photo unavailable</text></svg>""";

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex Token();
}
