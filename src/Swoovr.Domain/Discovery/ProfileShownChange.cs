using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>
/// Issue 568 (D436): when what a viewer can see of a profile last changed, from its profile versions (#91). Versions also
/// hold settings nobody sees (the raw mode name and About, Share my About, on/visible, main-photo flags), so each moment
/// is reduced to the profile as shown and compared with the moment before (PR 582 review): every shown mode's name, About
/// and "Looking for" chips, the gallery exactly as PhotoText.Gallery builds it (the lead mode's main photo first, then
/// each shown mode's photos in order, each photo once), and the core text picture only while that is what's shown.
/// Issue 835 (D542): a moment counts only when the member made it (<see cref="ProfileVersion.Origin"/> Member, or null for a
/// version from before D542). Staff moderation, an Admin's edit and the system's own changes still update what is shown,
/// so the next member edit is compared with the profile as it then stood, but they never move the time themselves. Each
/// mode's published details and voice introduction count as part of what is shown.
/// </summary>
public static class ProfileShownChange
{
    public static DateTimeOffset? Last(IEnumerable<ProfileVersion> versions, IReadOnlyList<string> shownModes, string lead, bool pictureTextShown)
    {
        var state = new Dictionary<string, Snapshot>();
        string? previous = null;
        DateTimeOffset? changed = null;
        foreach (var moment in versions.Where(v => shownModes.Contains(v.ModeId) || pictureTextShown && v.ModeId == ProfileVersions.Core)
                     .GroupBy(v => v.CapturedAt).OrderBy(g => g.Key))
        {
            foreach (var version in moment) if (Read(version.ContentJson) is { } snapshot) state[version.ModeId] = snapshot;
            var shown = Shown(state, shownModes, lead, pictureTextShown);
            if (shown != previous && moment.Any(ByMember)) changed = moment.Key;
            previous = shown;
        }
        return changed;
    }

    /// <summary>Issue 835 (D542): the member made this version (or it predates D542, when nobody recorded who did).</summary>
    public static bool ByMember(ProfileVersion version) => version.Origin is null or ProfileChangeOrigin.Member;

    /// <summary>
    /// Issue 835 (D542): whether a new version of one mode (or the core profile) changed something members can see there, the
    /// test for stamping <see cref="MemberProfile.PublicContentUpdatedAt"/>. A mode counts only while it is on and visible
    /// after the change: an edit to a hidden mode, or turning a mode off, shows nobody anything new. What counts is the mode's
    /// shown name, About, "Looking for" chips, published details, voice introduction, main photo and photos in order; the
    /// core version counts only for its text picture, and only while <paramref name="pictureTextShown"/> (some visible mode
    /// shows no photos, so the text picture stands in there; PR 912 review); the name and About show through each mode's own
    /// version. Settings nobody sees (the raw mode name or About behind what shows, Share my About, main-photo flags) never
    /// count; a photo's caption does (PR 912 review).
    /// </summary>
    public static bool Meaningful(string modeId, string? before, string after, bool pictureTextShown)
    {
        if (modeId == ProfileVersions.Core) return pictureTextShown && PictureText(before) != PictureText(after);
        if (!Public(after)) return false;
        var (was, now) = (before is null ? null : Read(before), Read(after));
        if (now is null) return false;
        // PR 912 review: the gallery as shown (main photo first, each photo once), so a reorder the gallery hides isn't an update.
        return was is null || was.Text != now.Text || !Gallery(was).SequenceEqual(Gallery(now));
    }

    private static List<string> Gallery(Snapshot snapshot)
    {
        var seen = new HashSet<string>();
        var gallery = new List<string>();
        if (snapshot.Main is { } main && seen.Add(main)) gallery.Add(main);
        foreach (var photo in snapshot.Photos) if (seen.Add(photo)) gallery.Add(photo);
        return gallery;
    }

    private static string? PictureText(string? json)
    {
        if (json is null) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("pictureText", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Public(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True
                && root.TryGetProperty("visible", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private sealed record Snapshot(string Text, string? Main, IReadOnlyList<string> Photos, string? PictureText);

    private static string Shown(Dictionary<string, Snapshot> state, IReadOnlyList<string> shownModes, string lead, bool pictureTextShown)
    {
        var parts = shownModes.Select(m => state.GetValueOrDefault(m)?.Text ?? "").ToList();
        var seen = new HashSet<string>();
        var gallery = new List<string>();
        if (state.GetValueOrDefault(lead)?.Main is { } main && seen.Add(main)) gallery.Add(main);
        foreach (var mode in shownModes)
            foreach (var photo in state.GetValueOrDefault(mode)?.Photos ?? [])
                if (seen.Add(photo)) gallery.Add(photo);
        parts.Add(string.Join(',', gallery));
        if (pictureTextShown) parts.Add(state.GetValueOrDefault(ProfileVersions.Core)?.PictureText ?? "");
        return string.Join('\u001f', parts);
    }

    private static Snapshot? Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            // D542: published details and the voice introduction are shown too (absent in older snapshots, so those compare as before).
            var text = string.Join('\u001e', Raw(root, "shownName", "null"), Raw(root, "shownAbout", "null"), Raw(root, "intentions", "[]"),
                Raw(root, "details", "[]"), Raw(root, "voice", "null"));
            var main = root.TryGetProperty("mainPhoto", out var m) && m.ValueKind == JsonValueKind.Object ? Photo(m) : null;
            var photos = root.TryGetProperty("photos", out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray().Select(Photo).ToList() : [];
            var picture = root.TryGetProperty("pictureText", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return new(text, main, photos, picture);
        }
        catch (JsonException) { return null; }
    }

    private static string Raw(JsonElement root, string name, string missing) => root.TryGetProperty(name, out var value) ? value.GetRawText() : missing;

    /// <summary>A photo as seen: which image and its public caption (D463; PR 912 review), never its main-photo flag.</summary>
    private static string Photo(JsonElement photo) => Raw(photo, "id", "null") + ":" + Raw(photo, "sha256", "null") + ":" + Raw(photo, "caption", "null");
}
