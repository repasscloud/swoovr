namespace Swoovr.Domain;

/// <summary>Issue 839 (D543): the member's private answer to "How did it go?" after a meet-up.</summary>
public enum MeetupFeedbackChoice { Safe, Off, Report, Dismissed }

/// <summary>
/// Issue 839 (D543): one member's private safety feedback about one accepted meet-up. At most one per member per meet-up
/// (unique), written once and never changed by the member. It is not a report: nothing is sanctioned, scored, ranked or shown
/// to the other person, who is never told. "Something felt off" waits for Trust &amp; Safety in Admin → Meet-up feedback;
/// "I want to report something" is recorded only after the member sent a report through the ordinary report flow.
/// <see cref="MeetupId"/> is cleared when the meet-up row goes with its message; the conversation, mode and the other member
/// stay as ids so staff can still follow up.
/// </summary>
public sealed class MeetupFeedback
{
    public Guid Id { get; set; }
    public Guid? MeetupId { get; set; }
    /// <summary>The member who answered (the author). Deleted with their account.</summary>
    public Guid AccountId { get; set; }
    /// <summary>The other member of the meet-up. An id only (no foreign key): it outlives that account's deletion.</summary>
    public Guid AboutAccountId { get; set; }
    public Guid ConversationId { get; set; }
    public string ModeId { get; set; } = "";
    public MeetupFeedbackChoice Choice { get; set; }
    /// <summary>Optional, up to <see cref="MeetupFeedbackPolicy.NoteMax"/> characters; only with Off or Report.</summary>
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Trust &amp; Safety's look at an Off answer: when, who, and "no-action" or "followed-up".</summary>
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public string? ReviewOutcome { get; set; }
}

/// <summary>Issue 839 (D543, DEFAULT): when the private prompt opens and closes, and what an answer may hold.</summary>
public static class MeetupFeedbackPolicy
{
    public const string Switch = "Meetups:Feedback:Enabled";
    public const int NoteMax = 500;
    /// <summary>A meet-up with no length is taken as two hours long.</summary>
    public static readonly TimeSpan AssumedLength = TimeSpan.FromHours(2);
    /// <summary>The prompt opens three hours after the planned end.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromHours(3);
    /// <summary>It stays open for 14 days after that, then it's gone (reporting stays open through the usual flows).</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(14);
    /// <summary>Answers are deleted 12 months after they were given, unless a legal hold covers either member.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);
    public static readonly string[] ReviewOutcomes = ["no-action", "followed-up"];

    /// <summary>The fixed private line in the centre and on the lock screen: no name, mode, place or time.</summary>
    public const string PromptLine = "How did your meet-up go? You can tell Swoovr privately.";

    public static DateTimeOffset DueAt(Meetup m) =>
        m.StartsAt + (m.DurationMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : AssumedLength) + Delay;

    /// <summary>The meet-up was agreed (<see cref="Meetup.AcceptedAt"/>, which a call-off never clears) and its time came: still
    /// accepted, or called off only after it started (a block, disconnect, ended chat or deleted account after the meet-up;
    /// members can't call off one that has started). An invitation never accepted never counts, however it closed.</summary>
    public static bool Happened(Meetup m) => m.AcceptedAt is not null
        && (m.Status == MeetupStatus.Accepted || m.Status == MeetupStatus.Cancelled && m.AnsweredAt is { } at && at >= m.StartsAt);

    public static bool Open(Meetup m, DateTimeOffset now) => Happened(m) && now >= DueAt(m) && now < DueAt(m) + Window;

    /// <summary>A linked I'm meeting someone session still running (or one that ended in a help request or a missed
    /// check-in) holds the prompt back: the member is asked only once the session has closed normally. While this feature is
    /// on, a linked session asks no question of its own (<see cref="MeetingSafetyPolicy.AfterPrompt"/>); if the member already
    /// answered or dismissed the session's question (the feature was off then), they aren't asked again here.</summary>
    /// <param name="incident">PR 914 review: the session ever had a help request or a missed check-in (its
    /// <see cref="IncidentEvents"/>). Expiry overwrites the status, so the history decides, not the status alone.</param>
    public static bool SessionAllows(MeetingSafetySession? session, bool incident = false) => session is null
        || !incident && session.ClosedAt is not null && session.Status is not (MeetingSafetyStatus.HelpRequested or MeetingSafetyStatus.MissedCheckIn)
            && session.AfterPromptDismissedAt is null && session.PrivateFeedback is null;

    /// <summary>PR 914 review round 3: a member may start several sessions from the same meet-up, so every linked session must
    /// allow the question (<see cref="SessionAllows"/>): one still running, ended in an incident, or whose own question was
    /// answered or dismissed holds it back, whichever session is newest. No linked session allows it.</summary>
    public static bool SessionsAllow(IEnumerable<MeetingSafetySession> sessions, Func<Guid, bool> incident) =>
        sessions.All(s => SessionAllows(s, incident(s.Id)));

    /// <summary>The session events that mark an incident for good: the member asked for help, or a check-in was missed.</summary>
    public static readonly string[] IncidentEvents = ["help", "missed-check-in"];

    public static MeetupFeedbackChoice? Parse(string? choice) => choice switch
    {
        "safe" => MeetupFeedbackChoice.Safe,
        "off" => MeetupFeedbackChoice.Off,
        "report" => MeetupFeedbackChoice.Report,
        "dismiss" => MeetupFeedbackChoice.Dismissed,
        _ => null,
    };

    public static string Wire(MeetupFeedbackChoice choice) => choice switch
    {
        MeetupFeedbackChoice.Safe => "safe",
        MeetupFeedbackChoice.Off => "off",
        MeetupFeedbackChoice.Report => "report",
        _ => "dismissed",
    };

    /// <summary>A note is optional and kept only with "something felt off" or a report; trimmed, at most 500 characters.</summary>
    public static bool ValidNote(MeetupFeedbackChoice choice, string? note) =>
        string.IsNullOrWhiteSpace(note)
        || choice is MeetupFeedbackChoice.Off or MeetupFeedbackChoice.Report && !note.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))
            && MeetupPolicy.Clean(note) is not { Length: > NoteMax };

    public static string? KeptNote(MeetupFeedbackChoice choice, string? note) =>
        choice is MeetupFeedbackChoice.Off or MeetupFeedbackChoice.Report ? MeetupPolicy.Clean(note) : null;

    public static string Dedupe(Guid meetup) => $"meetup-feedback:{meetup}";
}
