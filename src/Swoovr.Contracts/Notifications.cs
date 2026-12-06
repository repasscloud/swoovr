namespace Swoovr.Contracts;

/// <summary>
/// One item in the notification centre (#49), worded for the signed-in member: Title names the person and mode where it
/// helps (the member is signed in; lock screens and emails never do by default). Link is the member page it opens.
/// </summary>
public sealed record NotificationView(Guid Id, string Kind, string Title, string Link, int Count, DateTimeOffset At, bool Read);

/// <param name="PendingRequests">Issue 540: connection requests waiting for this member's answer, as Connections lists them (0 for a barred member).</param>
/// <param name="UnreadChats">Issue 541: unread messages across the chats this member's Chats page lists (0 for a barred member).</param>
public sealed record NotificationCentre(IReadOnlyList<NotificationView> Items, int Unread, int PendingRequests = 0, int UnreadChats = 0);

/// <summary>
/// The member's notification settings (#49): kinds on or off, push and email, private previews (on by default), quiet
/// hours as local "HH:mm" times in TimeZone (both or neither), modes muted, and whether photos in chat are accepted.
/// UnansweredLimit (#300, D380): the most consecutive unanswered messages someone may send this member, 3, 5 or 10, or 0
/// for Off (the default).
/// </summary>
public sealed record NotificationSettingsView(bool Messages, bool Requests, bool Connections, bool Travel, bool Push, bool Email, bool PrivatePreviews,
    string? QuietFrom, string? QuietUntil, string TimeZone, IReadOnlyList<string> MutedModes, bool ChatPhotos, int Devices, int UnansweredLimit = 0,
    bool ProfileReminders = true, bool MeetupFeedback = true, bool InactivityReminders = true, bool InactivityRemindersOffered = false,
    IReadOnlyList<ModeChannelsView>? ModeChannels = null, bool ZoneFollowsDevice = true, string? DeviceTimeZone = null, string? EffectiveTimeZone = null);
// Issue 841 (D554): ModeChannels lists every mode with its own push and email switch; MutedModes (kept for older clients) is the
// modes with both off. Quiet hours use EffectiveTimeZone: DeviceTimeZone (the zone a signed-in device last reported) while
// ZoneFollowsDevice is on and a device has reported, otherwise TimeZone (the fixed zone, also the fallback).
// Issue 831 (D545): InactivityReminders is "Reminders while I'm away" (on by default); off, none is written. InactivityRemindersOffered
// is whether this host sends them at all (the switch shows only then). In an update, omitted (null) keeps the current choice.
// Issue 839 (D543): MeetupFeedback is "After a meet-up" (on by default); omitted (null) in an update keeps the current choice.
// Issue 835 (D542): ProfileReminders is "Profile review reminders" (on by default); off, none is written at all. In an update, omitted (null)
// keeps the current choice, as ChatPhotos does.

/// <summary>
/// A full replacement of the notification settings; omitted switches keep their defaults. The two chat settings are the
/// exception: omitted (null) ChatPhotos or UnansweredLimit keeps the member's current choice (0 turns the limit Off; 3, 5
/// or 10 set it). Since #415 (D390) the web edits them on Privacy & safety, so the Notifications page omits them and can
/// never put back an older value.
/// </summary>
public sealed record NotificationSettingsUpdate(bool? Messages, bool? Requests, bool? Connections, bool? Travel, bool? Push, bool? Email, bool? PrivatePreviews,
    string? QuietFrom, string? QuietUntil, string? TimeZone, List<string>? MutedModes, bool? ChatPhotos, int? UnansweredLimit = null,
    bool? ProfileReminders = null, bool? MeetupFeedback = null, bool? InactivityReminders = null,
    List<ModeChannelsView>? ModeChannels = null, bool? ZoneFollowsDevice = null);
// Issue 841 (D554): ModeChannels, when sent, replaces every mode's push and email switches (a mode left out has both on) and
// MutedModes is ignored. Without it, an older client's MutedModes still works: a listed mode has both off, and a mode it leaves
// out that had both off has both on again (one with only one channel off keeps it). ZoneFollowsDevice omitted keeps the choice.

/// <summary>Issue 841 (D554): one mode's channels: Push and Email on (true) or off.</summary>
public sealed record ModeChannelsView(string Mode, bool Push, bool Email);

/// <summary>Issue 841 (D554): the IANA time zone a signed-in device is in now ("Australia/Adelaide"), reported by the app or browser.</summary>
public sealed record DeviceTimeZoneReport(string? TimeZone);

/// <summary>
/// Only the chat settings (#415, D390), saved from Privacy & safety: accept photos in chat and the unanswered-message
/// limit (0 Off, 3, 5 or 10). Omitted (null) keeps the current choice; nothing else in the notification settings changes.
/// </summary>
public sealed record ChatSettingsUpdate(bool? ChatPhotos, int? UnansweredLimit);

/// <summary>A device for push notifications: platform "ios" or "android" and the provider's token; optional installation id supports rotation without breaking older date clients.</summary>
public sealed record PushDeviceRegistration(string? Platform, string? Token, Guid? InstallationId = null);
public sealed record PushDeviceView(Guid Id, string Platform, DateTimeOffset CreatedAt, bool Simulated);
