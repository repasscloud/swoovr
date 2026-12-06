using System.Globalization;
using Swoovr.Contracts;

namespace Swoovr.Client;

/// <summary>
/// Issue 839 (D543): the words of the private "How did it go?" question after a meet-up. Never a mode name, a score or a
/// rating; it says who sees what, and that the other person is never told.
/// </summary>
public static class MeetupFeedbackText
{
    public const string Heading = "How did it go?";
    public const string Intro = "Tell us privately how your meet-up went. It's optional.";
    public const string WhoSees = "Only Swoovr's Trust & Safety team can read your answer. The other person is never told, nothing they can see changes, and it isn't a rating or a review.";
    public const string Safe = "I felt safe";
    public const string Off = "Something felt off";
    public const string Report = "I want to report something";
    public const string NoteLabel = "Anything you'd like us to know? (optional)";
    public const string OffHelp = "Our Trust & Safety team may read this to look out for safety. It isn't a report, and nothing happens to anyone because of it alone. To ask us to act, choose I want to report something.";
    public const string ReportHelp = "You'll use the usual report form, with this meet-up attached. The person you report isn't told who reported them.";
    public const string Send = "Send privately";
    public const string ContinueReport = "Continue to report";
    public const string Serious = "Report a serious safety incident";
    public const string Dismiss = "Don't ask about this meet-up";
    public const string Thanks = "Thanks. Only Swoovr's Trust & Safety team can see your answer.";
    public const string Dismissed = "We won't ask about that meet-up again.";

    public static string Row(MeetupFeedbackPrompt p) => $"{p.CategoryLabel} with {p.WithName}";

    public static string When(MeetupFeedbackPrompt p) =>
        p.StartsAt.ToLocalTime().ToString("ddd d MMM · h:mm tt", CultureInfo.InvariantCulture).Replace("AM", "am").Replace("PM", "pm");

    public static string Problem(string? code) => code switch
    {
        ProblemCodes.MeetupNotOpen => "This question has closed. You can still report through Privacy & safety.",
        ProblemCodes.InvalidMeetupFeedback => "Choose an answer, and keep the note to 500 characters.",
        _ => "That didn't go through. Try again.",
    };

    /// <summary>The serious-incident report page, pre-linked to the chat and the member's own session (if any).</summary>
    public static string SeriousPath(MeetupFeedbackPrompt p) =>
        $"/me/safety/report?type=conversation&id={p.ConversationId}" + (p.MeetingSafetySessionId is { } s ? $"&meeting={s}" : "");
}
