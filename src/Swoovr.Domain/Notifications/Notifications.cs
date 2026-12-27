namespace Swoovr.Domain;

/// <summary>
/// What a notification is about (#49). Account notices (D135) can't be turned off; the rest follow the member's settings.
/// Message requests in Swoovr are connection requests: people can only message once connected (D143).
/// </summary>
/// <remarks>Issue 588 (D446): Announcement is a notification Swoovr sends to every member; it opens its own read-only page.
/// D487 (issue 719): ReportReceived tells the reporter, at once and in the centre only, that their report arrived.
/// D542 (issue 835): ProfileReminder privately suggests reviewing a profile nobody has changed for a while (ProfileFreshness).
/// D543 (issue 839): MeetupFeedback privately asks how an accepted meet-up went (MeetupFeedbackPolicy); its subject is the meet-up.
/// D545 (issue 831): InactivityReminder privately says the member's profile is still shown while they're away (InactivityPolicy).
/// D562 (issue 944): FoundingPlusEnding tells a founder when their free Plus ends (FoundingPlus); an account notice, so it has no switch of its own.</remarks>
public enum NotificationKind { Message, Request, Connection, Travel, Account, ConversationEnded, MeetingSafety, ReportOutcome, PolicyChange, PhotoDecision, Support, Announcement, PhotoVerified, ReportReceived, SocialLinkDecision, ProfileReminder, MeetupFeedback, InactivityReminder, FoundingPlusEnding }

/// <summary>
/// D487 (issue 719): "we've received your report". One centre item per report (the dedupe key is the report's id), for the
/// reporter only, with no actor or mode: it never names or points to the reported member. It opens Account standing.
/// </summary>
public static class ReportReceivedNotice
{
    public static string Dedupe(Guid report) => "report-received:" + report.ToString("N");
    public const string Link = "/me/standing";
    public static string Title(string? reference) => reference is null
        ? "We've received your report and will look into it. Open Account standing to follow it."
        : $"We've received your report ({reference}) and will look into it. Open Account standing to follow it.";
}

/// <summary>
/// A reply from Swoovr support to the member's own request (helpdesk ticket). Ids only: the ticket number is packed into the
/// subject, the dedupe key is the helpdesk article, so one public staff reply gives at most one notice. No message text.
/// </summary>
public static class SupportNotice
{
    public static Guid Subject(long ticket) { Span<byte> bytes = stackalloc byte[16]; System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes, ticket); bytes[8] = 0x5A; return new Guid(bytes, bigEndian: true); }
    public static long? Ticket(Guid? subject)
    {
        if (subject is not { } value) return null;
        Span<byte> bytes = stackalloc byte[16]; value.TryWriteBytes(bytes, bigEndian: true, out _);
        var id = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(bytes);
        return bytes[8] == 0x5A && id > 0 && bytes[9..].IndexOfAnyExcept((byte)0) < 0 ? id : null;
    }
    public static string Dedupe(long article) => "support-article:" + article;
}

/// <summary>
/// One item in the member's notification centre. It holds ids only (who, which mode, which conversation, request, trip or
/// notice), never message text or names: the centre's wording is made when it is read, so a later block, deletion or
/// rename is respected. Unread message notifications for one conversation collapse into one item with a count.
/// </summary>
public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public NotificationKind Kind { get; set; }
    public Guid? ActorAccountId { get; set; }
    public string? ModeId { get; set; }
    /// <summary>The conversation, request, trip or member notice it points to.</summary>
    public Guid? SubjectId { get; set; }
    public int Count { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>Makes a reminder happen once (for example `trip-start:{trip id}`).</summary>
    public string? DedupeKey { get; set; }
}

/// <summary>
/// What happened to one notification on one channel: sent (or simulated), held by quiet hours, switched off, nowhere to
/// send it, or failed. Ids and codes only.
/// </summary>
public sealed class NotificationDelivery
{
    public long Id { get; set; }
    public Guid NotificationId { get; set; }
    public string Channel { get; set; } = "";
    public string Status { get; set; } = "";
    public Guid? DeviceId { get; set; }
    public DateTimeOffset At { get; set; }
    public int? Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public Guid? AttemptId { get; set; }
}

/// <summary>
/// A member's notification settings (#49). Without a row the defaults apply: everything on, private previews, no quiet
/// hours, photos in chat accepted. Quiet hours are local times in the member's time zone and may cross midnight.
/// Issue 841 (D554): that zone follows the device (the zone a signed-in device last reported) unless the member fixes one;
/// <see cref="TimeZone"/> is the fixed zone and the fallback while no device has reported.
/// </summary>
public sealed class NotificationSettings
{
    public Guid AccountId { get; set; }
    public bool Messages { get; set; } = true;
    public bool Requests { get; set; } = true;
    public bool Connections { get; set; } = true;
    public bool Travel { get; set; } = true;
    public bool Push { get; set; } = true;
    public bool Email { get; set; } = true;
    /// <summary>Lock screens show no names, message text or mode while this is on (the default).</summary>
    public bool PrivatePreviews { get; set; } = true;
    public TimeOnly? QuietFrom { get; set; }
    public TimeOnly? QuietUntil { get; set; }
    public string TimeZone { get; set; } = NotificationPolicy.DefaultTimeZone;
    /// <summary>Issue 841 (D554): quiet hours follow the device's time zone (the default) rather than <see cref="TimeZone"/>.</summary>
    public bool ZoneFollowsDevice { get; set; } = true;
    /// <summary>Issue 841 (D554): the IANA zone a signed-in device last reported, and when. The latest report wins.</summary>
    public string? DeviceTimeZone { get; set; }
    public DateTimeOffset? DeviceTimeZoneAt { get; set; }
    /// <summary>Policy §14: the member accepts photo attachments in chat (Q84 default on).</summary>
    public bool ChatPhotos { get; set; } = true;
    /// <summary>
    /// #300 (D380): the most consecutive unanswered messages another member may send this member in a conversation: 3, 5
    /// or 10, or null for Off (the default for every account). See MessagingPolicy.UnansweredLimits.
    /// </summary>
    public int? UnansweredLimit { get; set; }
    /// <summary>Issue 835 (D542): "Profile review reminders". On by default; off, no reminder is written at all.</summary>
    public bool ProfileReminders { get; set; } = true;
    /// <summary>Issue 839 (D543): "After a meet-up". On by default; off, the private "How did it go?" notification isn't written
    /// (the question still waits on My meet-ups).</summary>
    public bool MeetupFeedback { get; set; } = true;
    /// <summary>Issue 831 (D545): "Reminders while I'm away". On by default; off, no inactivity reminder is written at all.</summary>
    public bool InactivityReminders { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A mode with a channel switched off (#49; issue 841, D554). Push and Email say whether that mode may push or email; a row
/// exists only while at least one is off, and a row with both off is a muted mode (rows from before D554 read that way).
/// Nothing switched off here is pushed or emailed; it still shows in the centre.
/// </summary>
public sealed class NotificationModeMute
{
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
    public bool Push { get; set; }
    public bool Email { get; set; }
}

/// <summary>
/// An owned push registration. Token is an HMAC lookup, TokenCipher holds versioned authenticated encryption;
/// plaintext legacy Development rows are upgraded before the new host starts serving.
/// </summary>
public sealed class PushDevice
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Platform { get; set; } = "";
    public string Token { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public Guid? InstallationId { get; set; }
    public byte[]? TokenCipher { get; set; }
    public int? TokenKeyVersion { get; set; }
    public DateTimeOffset? InvalidatedAt { get; set; }
}

/// <summary>What the API knows when something might notify a member.</summary>
/// <param name="RecipientActive">The recipient's account is active (not pending deletion, deleted or locked).</param>
/// <param name="RecipientBarred">The recipient is suspended or terminated (D325): only account notices reach them.</param>
/// <param name="HasActor">Another member caused it.</param>
/// <param name="ActorAllowed">That member is active, not barred, and neither has blocked the other.</param>
/// <param name="KindOn">The member's switch for this kind (account notices are always on).</param>
/// <param name="ModePushOff">Push is off for the notification's mode (a message: for every mode connecting the pair, D554).</param>
/// <param name="ModeEmailOff">Email is off for the notification's mode, likewise per channel (D554).</param>
public sealed record NotificationFacts(NotificationKind Kind, bool RecipientActive, bool RecipientBarred, bool HasActor, bool ActorAllowed, bool KindOn,
    bool ModePushOff, bool QuietNow, bool PushOn, bool EmailOn, bool RecipientOnline = false, bool ModeEmailOff = false);

/// <summary>Where a notification goes: the centre, a push, an email, and why a channel was skipped.</summary>
public sealed record NotificationDecision(bool Centre, string Push, string Email)
{
    public static readonly NotificationDecision None = new(false, NotificationPolicy.Suppressed, NotificationPolicy.Suppressed);
}

/// <summary>
/// Notification rules (#49; policy §10; D135). A blocked, suspended, terminated or deleted person never causes
/// a notification, and a barred recipient gets account notices only. The member's switches and muted modes stop pushes
/// and emails; quiet hours hold them; the in-app centre always lists what happened. Messages are never emailed. Emails
/// never carry names, message text or the mode (subject or body); lock screens don't either while private previews are
/// on (the default).
/// </summary>
public static class NotificationPolicy
{
    public const string DefaultTimeZone = "Australia/Adelaide";
    public const string Send = "send", Off = "off", Quiet = "quiet", Suppressed = "suppressed", NotForKind = "not-for-kind";
    public const int PageSize = 50, DevicesMax = 10, TokenMax = 512;
    /// <summary>How far ahead a trip-start reminder goes out (the day before, in the destination's time zone).</summary>
    public static readonly TimeSpan TravelLead = TimeSpan.FromDays(1);

    public static NotificationDecision Decide(NotificationFacts f)
    {
        if (!f.RecipientActive) return NotificationDecision.None;
        // Issue 841 (D554): essential security communications bypass quiet hours and ordinary opt-outs. None is an in-app kind
        // today (the allowlist is empty): sign-in and verification codes, password resets, contact-change codes and D135's
        // account-notice email go by their own email and SMS paths, never through these settings.
        if (EssentialSecurity(f.Kind)) return new(true, Send, Send);
        // Support stays open to barred members (like notices and appeals), so its replies do too.
        if (f.RecipientBarred && f.Kind is not(NotificationKind.Account or NotificationKind.ReportOutcome or NotificationKind.ReportReceived or NotificationKind.PhotoDecision or NotificationKind.Support or NotificationKind.FoundingPlusEnding)) return NotificationDecision.None;
        if (f.HasActor && !f.ActorAllowed) return NotificationDecision.None;
        // D516 (issue 817, owner): while the member is online (a live connection to Swoovr), a chat message makes no notification
        // and no push; the chat list's unread count shows it. Offline, messages still group per chat and sender (D207).
        if (f.Kind == NotificationKind.Message && f.RecipientOnline) return NotificationDecision.None;
        // D454 (#530): a Photo Verified decision is a centre item only, like a photo decision.
        if(f.Kind is NotificationKind.ReportOutcome or NotificationKind.ReportReceived or NotificationKind.PolicyChange or NotificationKind.PhotoDecision or NotificationKind.PhotoVerified)return new(true,NotForKind,NotForKind);
        var always = f.Kind is NotificationKind.Account or NotificationKind.Support or NotificationKind.FoundingPlusEnding;
        // D554: global switches first, then the kind, then the mode's own switch for that channel; quiet hours hold what's left.
        string Channel(bool on, bool modeOff, bool forKind) => !forKind ? NotForKind : !on || !always && (!f.KindOn || modeOff) ? Off : f.QuietNow ? Quiet : Send;
        // Account notices are emailed by D135's own notice email; messages are never emailed.
        return new(true, Channel(f.PushOn, f.ModePushOff, true), Channel(f.EmailOn, f.ModeEmailOff, f.Kind is NotificationKind.Request or NotificationKind.Connection or NotificationKind.Travel or NotificationKind.ProfileReminder or NotificationKind.InactivityReminder or NotificationKind.FoundingPlusEnding));
    }

    /// <summary>
    /// Issue 841 (D554): the in-app kinds that are essential security communications. Empty: account notices, reminders,
    /// announcements and support replies are not. Essential security reaches members outside this pipeline (Keycloak's
    /// verification and password emails, SMS and email codes, D135's account-notice email), so push is never the only path.
    /// </summary>
    public static readonly IReadOnlySet<NotificationKind> EssentialSecurityKinds = new HashSet<NotificationKind>();

    public static bool EssentialSecurity(NotificationKind kind) => EssentialSecurityKinds.Contains(kind);

    /// <summary>
    /// D554: whether a channel is off for a notification about these modes. One mode: its own switch. A conversation shared
    /// across modes: off only when that channel is off in every mode connecting the pair, so it is sent once if any allows it.
    /// No mode: never off here (account-wide notices aren't given a mode).
    /// </summary>
    public static bool ChannelOff(IReadOnlyCollection<string> modes, Func<string, bool> off) => modes.Count > 0 && modes.All(off);

    /// <summary>D554: the zone quiet hours use: the device's while following it and one has reported a valid zone, else the fixed one.</summary>
    public static TimeZoneInfo EffectiveZone(NotificationSettings s) =>
        (s.ZoneFollowsDevice ? Zone(s.DeviceTimeZone) : null) ?? Zone(s.TimeZone) ?? Zone(DefaultTimeZone)!;

    public static bool KindOn(NotificationSettings s, NotificationKind kind) => kind switch
    {
        NotificationKind.Message or NotificationKind.ConversationEnded => s.Messages,
        NotificationKind.Request => s.Requests,
        NotificationKind.Connection => s.Connections,
        NotificationKind.Travel => s.Travel,
        NotificationKind.ProfileReminder => s.ProfileReminders,
        NotificationKind.MeetupFeedback => s.MeetupFeedback,
        NotificationKind.InactivityReminder => s.InactivityReminders,
        _ => true,
    };

    /// <summary>Whether a local time falls in quiet hours [from, until), which may cross midnight. Equal ends mean none.</summary>
    public static bool InQuietHours(TimeOnly? from, TimeOnly? until, TimeOnly local) =>
        from is { } f && until is { } u && f != u && (f < u ? local >= f && local < u : local >= f || local < u);

    public static bool InQuietHours(NotificationSettings s, DateTimeOffset now)
    {
        if (s.QuietFrom is null || s.QuietUntil is null) return false;
        var zone = EffectiveZone(s);
        return InQuietHours(s.QuietFrom, s.QuietUntil, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
    }

    public static TimeZoneInfo? Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return null;
        // D554: zones are kept as IANA ids. A Windows id such as "AUS Central Standard Time" (accepted as a fixed zone before
        // D554) resolves to its IANA zone, so existing settings keep their quiet hours and can still be saved (PR 924 review).
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            if (zone.HasIanaId) return zone;
            return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? TimeZoneInfo.FindSystemTimeZoneById(iana) is { HasIanaId: true } converted ? converted : null : null;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>D554: the IANA id to store for a zone id (a Windows id becomes its IANA zone), or null when it isn't a zone.</summary>
    public static string? IanaId(string? id) => Zone(id)?.Id;

    /// <summary>A push device's platform: ios or android (web push isn't offered).</summary>
    public static bool ValidPlatform(string? platform) => platform is "ios" or "android";

    public static bool ValidToken(string? token) => token is { Length: > 0 and <= TokenMax } && token.All(c => c is > ' ' and < (char)127);

    /// <summary>
    /// What a lock screen shows. With private previews (the default) only a generic line; otherwise the person's name,
    /// the mode's label and, for a message, its first 80 characters.
    /// </summary>
    public static (string Title, string Body) Push(NotificationKind kind, bool privatePreviews, string? name, string? modeLabel, string? text, string? place)
    {
        if (kind == NotificationKind.PolicyChange) return ("Swoovr", "Safety guidance has changed. Open Swoovr to read the notice.");
        if (kind == NotificationKind.MeetingSafety) return ("Swoovr", "You have a meeting safety update. Open Swoovr to check in.");
        if (kind == NotificationKind.ConversationEnded) return ("Swoovr", ConversationEnding.Notification);
        if (kind == NotificationKind.Support) return ("Swoovr", "Swoovr support replied to your request.");
        // D542: the same private line whatever the preview setting; never a mode, a name or what changed.
        if (kind == NotificationKind.ProfileReminder) return ("Swoovr", ProfileFreshness.ReminderLine);
        // D543: the same private line whatever the preview setting; never a name, mode, place or time.
        if (kind == NotificationKind.MeetupFeedback) return ("Swoovr", MeetupFeedbackPolicy.PromptLine);
        // D545: the same private line whatever the preview setting; never a mode, a name or a count.
        if (kind == NotificationKind.InactivityReminder) return ("Swoovr", InactivityPolicy.ReminderLine);
        // D562: the same line whatever the preview setting; the date is in the centre.
        if (kind == NotificationKind.FoundingPlusEnding) return ("Swoovr", FoundingPlus.PushLine);
        if (privatePreviews || kind == NotificationKind.Account)
            return ("Swoovr", kind switch
            {
                NotificationKind.Message => "You have a new message.",
                NotificationKind.Request => "You have a new request.",
                NotificationKind.Connection => "You have a new connection.",
                NotificationKind.Travel => "You have a travel reminder.",
                _ => "There's a notice about your account.",
            });
        var who = string.IsNullOrWhiteSpace(name) ? "Someone" : name;
        return kind switch
        {
            NotificationKind.Message => (who, text is null ? "Sent you a message." : Short(text, 80)),
            NotificationKind.Request => ("Swoovr", modeLabel is null ? $"{who} sent you a request." : $"{who} sent you a {modeLabel} request."),
            NotificationKind.Connection => ("Swoovr", modeLabel is null ? $"{who} accepted your request." : $"{who} accepted your {modeLabel} request."),
            _ => ("Swoovr", place is null ? "Your trip starts soon." : $"Your trip to {place} starts soon."),
        };
    }

    /// <summary>The email: the same subject every time, and a body that says only what kind of thing is waiting.</summary>
    public static (string Subject, string Body) Email(NotificationKind kind) => ("Something new on Swoovr", $"""
        You have {kind switch
        {
            NotificationKind.Request => "a new request",
            NotificationKind.Connection => "a new connection",
            NotificationKind.ProfileReminder => "a reminder to review your profile",
            NotificationKind.InactivityReminder => InactivityPolicy.EmailWhat,
            NotificationKind.FoundingPlusEnding => FoundingPlus.EmailWhat,
            _ => "a travel reminder",
        }} on Swoovr. Sign in to Swoovr to see it.

        You can change which notifications you get, or turn off emails, in Me → Notifications.

        — Swoovr (RePass Cloud Pty Ltd)
        """);

    private static string Short(string text, int max)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }
}
