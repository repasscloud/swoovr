using Swoovr.Contracts;

namespace Swoovr.Client;

/// <summary>Notification centre and settings wording shared by the web and the app (#49), so every client says the same thing.</summary>
public static class NotificationText
{
    public const string Title = "Notifications";
    public const string PrivacyNote = "Lock screens and emails never show names, message text or which mode something is about unless you turn private previews off. Emails never do. Swoovr never shows anyone when you're online, active or have read their message.";
    /// <summary>Issue 499 (D410): where the host offers online status, the promise says what it does instead. Never a last-seen time or a read receipt.</summary>
    public const string PrivacyNoteWithOnline = "Lock screens and emails never show names, message text or which mode something is about unless you turn private previews off. Emails never do. Swoovr never shows anyone when you were last active or that you've read their message. Others can see that you're online only if you both turn on online status.";
    public static string Privacy(bool onlineStatus) => onlineStatus ? PrivacyNoteWithOnline : PrivacyNote;
    public const string PreviewsHelp = "On: your lock screen says only that something is new. Off: it shows the person's name, the mode and the start of a message.";
    public const string QuietHelp = "No pushes or emails between these times (in your time zone). Everything still waits for you here.";
    public const string MutedHelp = "Nothing about a muted mode is pushed or emailed. It still shows here.";
    /// <summary>Issue 841 (D554): the per-mode card and the time zone choice.</summary>
    public const string ModesHelp = "Choose push and email for each mode. A chat in more than one mode notifies you if any of them allows it. Everything still shows here.";
    public const string FollowDeviceLabel = "Use this device's time zone";
    public const string FixedZoneHelp = "Turn this off to keep quiet hours in one time zone, for example while you travel.";
    public static string ZoneNow(string zone) => $"Quiet hours now use {zone}.";

    /// <summary>D554 (PR 924 review): the per-mode channels to save. The server replaces every row and treats an omitted mode as
    /// push and email on, so the update carries every channel loaded from the settings (including modes not offered right now,
    /// and all of them when the mode list failed to load) plus the modes shown, so saving never resets a stored opt-out.</summary>
    public static IReadOnlyList<ModeChannelsView> ChannelsToSave(IReadOnlyDictionary<string, ModeChannelsView> loaded, IEnumerable<string> shown) =>
        [.. loaded.Keys.Union(shown, StringComparer.Ordinal).Select(m => loaded.TryGetValue(m, out var c) ? c : new ModeChannelsView(m, true, true))];

    /// <summary>D554 (PR 924 review): the device zone to report. The browser's own answer (Intl) wins, including a genuine "UTC" or
    /// "Etc/UTC". Only when the browser gives none does .NET's local zone count, and then never "UTC", because WebAssembly falls
    /// back to UTC when it can't resolve the zone. Null: report nothing (the server keeps the fixed zone).</summary>
    public static string? DeviceZone(string? browserZone, string? localZone, bool localHasIanaId)
    {
        static bool Plausible(string? id) => id is { Length: > 0 and <= 64 } && !string.IsNullOrWhiteSpace(id);
        if (Plausible(browserZone)) return browserZone!.Trim();
        return localHasIanaId && Plausible(localZone) && localZone != "UTC" ? localZone : null;
    }
    public const string EmailHelp = "Emails go for requests, new connections and travel reminders, never for messages, and say only that something is waiting.";
    /// <summary>Issue 831 (D545): the switch's one line. No mode, and never a hint that anyone is waiting.</summary>
    public const string AwayHelp = "If you haven't used Swoovr for 30, 60, 90 or 180 days and your profile is still shown, we remind you that you can pause it. We never pause or hide it for you.";
    public const string PhotosHelp = "When off, people can't send you photos in chat.";
    public const string Empty = "Nothing new.";
    /// <summary>The app's install id, kept in its preferences, which stands in for a push token until APNs and FCM exist (Q83).</summary>
    public const string InstallIdKey = "swoovr.install.id";

    /// <summary>Issue 472 (D397): the unread badge text: nothing at 0 (or before the count is known), "99+" above 99.</summary>
    public static string? Badge(int? count) => count switch { null or <= 0 => null, > 99 => "99+", _ => count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    public static string Unread(int count) => count switch { 0 => "No unread notifications", 1 => "1 unread", _ => $"{count} unread" };

    public static string KindLabel(string kind) => kind switch
    {
        "policyChange" => "Safety policy updates",
        "announcement" => "From Swoovr",
        "message" => "Messages",
        "conversationEnded" => "Conversation ended",
        "request" => "Requests",
        "connection" => "New connections",
        "travel" => "Travel reminders",
        // D542 (issue 835): the private review reminder.
        "profileReminder" => "Your profile",
        // D543 (issue 839): the private post-meet-up question.
        "meetupFeedback" => "Meet-ups",
        // D545 (issue 831): the private reminder while the member is away.
        "inactivityReminder" => "Your profile",
        "photoVerified" => "Photo Verified",
        // D502: the note that a member's own report arrived (D487) belongs with safety, not their account.
        "reportReceived" => "Safety",
        _ => "Your account",
    };

    /// <summary>The settings as an update that keeps everything as it is.</summary>
    public static NotificationSettingsUpdate Update(NotificationSettingsView s) => new(s.Messages, s.Requests, s.Connections, s.Travel, s.Push, s.Email,
        s.PrivatePreviews, s.QuietFrom, s.QuietUntil, s.TimeZone, [.. s.MutedModes], s.ChatPhotos, s.UnansweredLimit, s.ProfileReminders, s.MeetupFeedback, s.InactivityReminders,
        s.ModeChannels is { } channels ? [.. channels] : null, s.ZoneFollowsDevice);

    /// <summary>A short summary for the settings link, for example "Quiet 22:00–07:00 · 1 mode muted".</summary>
    public static string Summary(NotificationSettingsView s)
    {
        var parts = new List<string>();
        if (!s.Push && !s.Email) parts.Add("Pushes and emails off");
        if (s.QuietFrom is { } from && s.QuietUntil is { } until) parts.Add($"Quiet {from}–{until}");
        if (s.MutedModes.Count > 0) parts.Add(s.MutedModes.Count == 1 ? "1 mode muted" : $"{s.MutedModes.Count} modes muted");
        // D554: a mode with only one channel off.
        var partial = s.ModeChannels?.Count(c => c.Push != c.Email) ?? 0;
        if (partial > 0) parts.Add(partial == 1 ? "1 mode with push or email off" : $"{partial} modes with push or email off");
        if (!s.PrivatePreviews) parts.Add("Full previews");
        return parts.Count == 0 ? "Private previews · everything on" : string.Join(" · ", parts);
    }
}
