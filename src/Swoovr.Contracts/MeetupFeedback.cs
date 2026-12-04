namespace Swoovr.Contracts;

/// <summary>
/// Issue 839 (D543): an accepted meet-up whose private "How did it go?" question is open for the member. ConversationId and
/// MessageId (the meet-up card) let "I want to report something" open the ordinary report pre-linked to the meet-up;
/// MeetingSafetySessionId is the member's own I'm meeting someone session started from it, if any.
/// </summary>
public sealed record MeetupFeedbackPrompt(Guid MeetupId, Guid ConversationId, Guid MessageId, Guid? MeetingSafetySessionId, string CategoryLabel,
    string WithName, DateTimeOffset StartsAt);

/// <summary>Issue 839 (D543): Choice is "safe", "off", "report" (after the report was sent) or "dismiss"; Note is optional,
/// up to 500 characters, and kept only with "off" or "report".</summary>
public sealed record MeetupFeedbackAnswer(string Choice, string? Note = null);

/// <summary>Issue 839 (D543): Admin → Meet-up feedback. A row carries no note; reading one is a sensitive view.</summary>
public sealed record MeetupFeedbackSummary(Guid Id, DateTimeOffset CreatedAt, Guid AccountId, string? AccountName, Guid AboutAccountId, string? AboutName,
    string? ModeId, bool HasNote, DateTimeOffset? ReviewedAt, string? ReviewedByName, string? ReviewOutcome);

/// <summary>Issue 839 (D543): one "something felt off" answer with its note and the meet-up's plan (when it still exists).</summary>
public sealed record MeetupFeedbackDetail(MeetupFeedbackSummary Feedback, string? Note, string? CategoryLabel, string? Venue, DateTimeOffset? StartsAt,
    int? DurationMinutes, Guid ConversationId);

/// <summary>Issue 839 (D543): counts only (last 30 days), never who or what.</summary>
public sealed record MeetupFeedbackCounts(int Safe, int Off, int Report, int Dismissed, int Waiting);

/// <summary>Issue 839 (D543): Outcome is "no-action" or "followed-up".</summary>
public sealed record MeetupFeedbackReview(string Outcome);
