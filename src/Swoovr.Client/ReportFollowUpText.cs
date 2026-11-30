namespace Swoovr.Client;

/// <summary>Always offer support after every report; no sexual-content classifier is required.</summary>
public static class ReportFollowUpText
{
    /// <summary>Shown where a report was sent but its reference isn't at hand (the page after a report that blocked).</summary>
    public const string Confirmation = "Thanks. We've received your report and will look into it. You'll find it in Account standing, and any update in your notifications.";
    public const string SafetyHelp = "If this has affected you, Safety & Support has independent support resources. Choose your country to see available resources.";
    public const string SafetyPath = "/safety";
    public const string ComplaintHelp = "To complain about how your report was handled or about Swoovr's compliance with the Online Dating Code, contact Swoovr support. Include your report reference if you have one.";
    public const string Notification = "There is an update to a report you submitted. Open Notices and reports to review it.";
    public static string ComplaintUrl(string reference) => StandingText.SupportLink(reference);
    public static string ComplaintEmail => StandingText.SupportEmail;
    public static string Availability => StandingText.SupportHelp;
    /// <summary>Issue 670: the availability note as its two sentences, shown on separate lines.</summary>
    public static IReadOnlyList<string> AvailabilityLines { get; } = [StandingText.SupportPriority, StandingText.SupportNoTimes];

    /// <summary>
    /// D487 (issue 719): the confirmation in the report dialog, one sentence per line, with the report's reference when the
    /// API returned it. The same "received" note goes to the notification centre, so it isn't lost once the dialog closes.
    /// </summary>
    public static IReadOnlyList<string> Received(string? reference) =>
    [
        reference is null ? "Thanks. We've received your report." : $"Thanks. We've received your report ({reference}).",
        "We'll look into it, and we've put a note in your notifications so you can find it again.",
        "You can follow it in Account standing; any update will appear in your notifications.",
    ];

    /// <summary>
    /// D487 (issue 719): the immediate-danger line for the member's country, from its checked Safety &amp; Support pack (a
    /// ready, current pack's emergency number). Without one there's no number: Swoovr is international and never guesses.
    /// </summary>
    public static string Emergency(string? number) => number is null
        ? "If you're in immediate danger, contact your local emergency services now."
        : $"If you're in immediate danger, call {number} now.";

    /// <summary>The emergency number to show from a pack: only a ready, current pack's checked emergency contact.</summary>
    public static string? EmergencyNumber(Swoovr.Contracts.SafetyPack? pack) =>
        pack is { Readiness: "ready", Stale: false }
            ? pack.Resources.Where(r => r.Category == "emergency" && r.PhoneDisplay is not null && r.LastVerifiedOn is not null).OrderBy(r => r.Order).FirstOrDefault()?.PhoneDisplay
            : null;

    public const string ContactsBefore = "Emergency and support contacts for your country are in ";
    public const string SeriousBefore = "For assault, violence, threats, stalking, coercion or child exploitation, ";
    public const string SeriousLink = "report a serious safety incident";
    public const string Context = "We attach the details our team needs, such as the message, photo or profile, automatically.";

    /// <summary>D499 (#86): the optional report images control, the same in the report dialog and on the serious-incident page.</summary>
    public const string ImagesLabel = "Add images (up to 3)";
    public const string ImagesPrivacy = "Only Swoovr's safety team sees these images, never the person you're reporting.";
    public const string ImagesOptional = "Images are optional. Your report works without them.";

    /// <summary>D499: what the reporter reads about one image: checking, ready, or couldn't be used (never why).</summary>
    public static string ImageState(string state) => state switch
    {
        "uploading" => "Uploading…",
        "checking" => "Checking…",
        "ready" => "Ready",
        _ => "Couldn't be used",
    };

    /// <summary>D499: why an image wasn't added at all (the report itself can still be sent).</summary>
    public static string ImageRefusal(string? code) => code switch
    {
        Swoovr.Contracts.ProblemCodes.PhotoTooBig => "That image is over 10 MB.",
        Swoovr.Contracts.ProblemCodes.PhotoUnsupported => "Use a JPEG, PNG or WebP image.",
        Swoovr.Contracts.ProblemCodes.ReportAttachmentLimit => "You've added a lot of images today. You can still send your report without more.",
        Swoovr.Contracts.ProblemCodes.PhotoCheckUnavailable or Swoovr.Contracts.ProblemCodes.MediaUnavailable => "Images can't be checked right now. You can still send your report.",
        _ => "That image couldn't be added. Choose a different one.",
    };

    /// <summary>The serious-incident page for this subject where it takes one (profile, conversation, request, message), else Safety.</summary>
    public static string SeriousPath(string subjectType, string subjectId) => subjectType is "profile" or "conversation" or "request" or "message"
        ? $"/me/safety/report?type={subjectType}&id={Uri.EscapeDataString(subjectId)}"
        : "/me/safety#serious";
}
