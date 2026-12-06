namespace Swoovr.Domain;

public enum BotHandoffStatus { Pending, Assigned, Resolved, Cancelled }

/// <summary>D527 (#860): where a member's message goes while their request is open (<see cref="BotHandoffPolicy.Route"/>).</summary>
public enum BotHandoffRoute { Bot, Team, Media, Close }

/// <summary>
/// D510 (#768): a question a member asked a bot to pass to the Swoovr team, with their consent. It holds only what the member
/// was told would be shared:
/// - the question (the one message that the bot couldn't answer);
/// - which bot, mode and step;
/// - nothing else from the chat.
///
/// One open handoff per chat. Staff (Support and Admin) claim it, reply in the chat as "Swoovr team" and resolve it. The
/// member can cancel it while it is open; a block, a closed chat or a deleted account cancels it. The question is erased
/// 90 days after it closes (Q214 A until answered); the row keeps ids and times only.
/// </summary>
public sealed class BotHandoff
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid BotAccountId { get; set; }
    public Guid MemberAccountId { get; set; }
    public string? ModeId { get; set; }
    public Guid? FlowVersionId { get; set; }
    public string? NodeId { get; set; }
    /// <summary>Why the bot offered it: "fallback" (it couldn't answer) or "asked" (the member chose Ask the Swoovr team).</summary>
    public string Reason { get; set; } = BotHandoffPolicy.ReasonFallback;
    /// <summary>The shared question; null once erased by retention.</summary>
    public string? Question { get; set; }
    public Guid? QuestionMessageId { get; set; }
    public BotHandoffStatus Status { get; set; }
    public Guid? AssigneeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset? RepliedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>For a cancelled handoff: "member", "staff", "closed" (block or closed chat) or "deleted".</summary>
    public string? CancelReason { get; set; }
    public DateTimeOffset? QuestionErasedAt { get; set; }
    public long Revision { get; set; }
    /// <summary>
    /// D527 (PR 868 review): the member accepted sharing their follow-ups, not just the question: the consent they accepted
    /// carried the line saying so (<c>BotCopy.HandoffConversationConsent</c>). False for requests made before that line was shown
    /// (switch off, or before the change), which keep the question-only behaviour for their whole life.
    /// </summary>
    public bool SharesFollowUps { get; set; }
    /// <summary>
    /// D556 (#893, Q224.1 A): the consent accepted also said photos go to the team (<c>BotCopy.HandoffConversationConsentPhotos</c>),
    /// so photos sent while it is open are passed on (with <c>Bots:Handoff:Photos:Enabled</c> still on). False for every other
    /// request, which never passes photos on.
    /// </summary>
    public bool SharesPhotos { get; set; }
}

/// <summary>
/// D527 (#860): one message in a handoff's thread, after the question: a member's follow-up sent in the bot chat while the
/// request is open (only while <c>Bots:Handoff:Conversation:Enabled</c> is on), or a staff reply (always). Staff read the
/// question and this thread in order as one conversation. It holds a copy of the text, so staff never read the chat itself,
/// and goes with its handoff: erased 90 days after the handoff closes (with the question), in the member's data export,
/// captured by legal holds and deleted with the account (cascade). Who on the team wrote a reply is in the audit only.
/// </summary>
public sealed class BotHandoffMessage
{
    public Guid Id { get; set; }
    public Guid HandoffId { get; set; }
    /// <summary>The chat message it copies (the member's message, or the staff reply's "staffReply" message). No foreign key:
    /// the copy follows the handoff's rules, not the chat's.</summary>
    public Guid? MessageId { get; set; }
    /// <summary>True for a staff reply (shown to the member as "Swoovr team"); false for the member's follow-up.</summary>
    public bool FromTeam { get; set; }
    public string Text { get; set; } = "";
    public DateTimeOffset SentAt { get; set; }
    /// <summary>D555 (#893): a staff reply's quick links (<see cref="StaffQuickLinks"/> keys), erased with the thread.</summary>
    public string? Links { get; set; }
    /// <summary>D556 (#893): a member's photo sent to the team (<see cref="HandoffPhotoPolicy"/>); its text is empty. Removed with the thread.</summary>
    public Guid? MediaId { get; set; }
}

public enum BotHandoffRefusal { None, NotFound, Closed, NotAssignee, Stale, ChatClosed, NotClaimed }

/// <summary>D510: handoff rules, kept pure so the routes and the responder agree.</summary>
public static class BotHandoffPolicy
{
    public const string ReasonFallback = "fallback", ReasonAsked = "asked";
    public const string CancelMember = "member", CancelStaff = "staff", CancelClosed = "closed", CancelDeleted = "deleted";
    public const int ReplyMax = MessagingPolicy.TextMax;
    /// <summary>How a staff reply is attributed everywhere a member sees it (chat, notifications, push): never the bot, never a person's name.</summary>
    public const string TeamName = "Swoovr team";
    public static readonly TimeSpan QuestionRetention = TimeSpan.FromDays(90);

    public static bool Open(BotHandoffStatus status) => status is BotHandoffStatus.Pending or BotHandoffStatus.Assigned;

    /// <summary>A staff action on a handoff: it must be open, at the revision the caller saw, and (for a reply or resolve) theirs or the caller an Admin.</summary>
    public static BotHandoffRefusal CanAct(BotHandoff? handoff, long expectedRevision, Guid staff, bool admin, bool needsAssignee)
    {
        if (handoff is null) return BotHandoffRefusal.NotFound;
        if (!Open(handoff.Status)) return BotHandoffRefusal.Closed;
        if (handoff.Revision != expectedRevision) return BotHandoffRefusal.Stale;
        if (needsAssignee && handoff.AssigneeId != staff && !admin) return BotHandoffRefusal.NotAssignee;
        return BotHandoffRefusal.None;
    }

    /// <summary>
    /// D527 (#860): Release hands a claimed request back to the queue, unassigned, for someone else to pick up. Only a claimed
    /// one, by its assignee or an Admin, at the revision the caller saw.
    /// </summary>
    public static BotHandoffRefusal CanRelease(BotHandoff? handoff, long expectedRevision, Guid staff, bool admin)
    {
        var refusal = CanAct(handoff, expectedRevision, staff, admin, needsAssignee: true);
        if (refusal != BotHandoffRefusal.None) return refusal;
        return handoff!.Status != BotHandoffStatus.Assigned || handoff.AssigneeId is null ? BotHandoffRefusal.NotClaimed : BotHandoffRefusal.None;
    }

    /// <summary>
    /// D527 (#860): what the bot does with a member's message in a chat whose request is open.
    /// - <see cref="BotHandoffRoute.Close"/>: the waiting card's Close request, or typing one of <see cref="CloseWords"/>.
    /// - <see cref="BotHandoffRoute.Team"/>: with the conversation switch on, any other text goes to the team; the bot says
    ///   nothing (no card per message).
    /// - <see cref="BotHandoffRoute.Media"/>: with the switch on, a photo, place or album isn't passed on; the bot says so once.
    /// - <see cref="BotHandoffRoute.Bot"/>: otherwise the bot answers as before (D510).
    /// </summary>
    public static BotHandoffRoute Route(bool open, bool conversation, BotInputKind input, string? text, bool closeChosen)
    {
        if (!open) return BotHandoffRoute.Bot;
        if (closeChosen || input == BotInputKind.Text && CloseWords(text)) return BotHandoffRoute.Close;
        if (!conversation || input == BotInputKind.Choice) return BotHandoffRoute.Bot;
        return input == BotInputKind.Text ? BotHandoffRoute.Team : BotHandoffRoute.Media;
    }

    /// <summary>Typed words that close an open request (exact, after <see cref="BotCardPolicy.Normalise"/>), never a word inside a longer message.</summary>
    public static bool CloseWords(string? text) =>
        BotCardPolicy.Normalise(text) is "cancel" or "cancel request" or "cancel my request" or "close request" or "close my request" or "close the request";

    /// <summary>Whether the erase is due: closed (resolved or cancelled) more than 90 days ago and still holding text.</summary>
    public static bool EraseDue(BotHandoff handoff, DateTimeOffset now) =>
        handoff.Question is not null && !Open(handoff.Status) && handoff.ClosedAt is { } closed && now - closed > QuestionRetention;
}

/// <summary>
/// D556 (#893, Q224.1 A): photos a member sends in a bot chat while a request the team holds is open and shares follow-ups
/// (D527). Each photo goes through the report-image route (D499): private quarantine, malware check and screening, then its own
/// private place; it never enters the photo review queue, a profile, an album, the library or another chat, and no member link
/// serves it (the sender sees its state only). Staff see a passed or flagged one only through the request, as a sensitive view
/// (MFA and a recent sign-in). A blocked one follows the known-content route with its case and hold on the sender (owner,
/// 6 December 2026). Photos go with the request's thread, 90 days after it is resolved or cancelled, unless a hold applies.
/// </summary>
public static class HandoffPhotoPolicy
{
    public const string Purpose = "bot-handoff-photo";
    /// <summary>CONFIRMED (Q224.1 A): photos one request message may carry. Every Swoovr chat message carries one photo, so it always holds.</summary>
    public const int MaxPerMessage = 3;
    /// <summary>CONFIRMED (Q224.1 A): photos a member may send to the team in a day, across all requests.</summary>
    public const int PerDay = 10;
    public static readonly TimeSpan Day = TimeSpan.FromDays(1);
    /// <summary>DEFAULT: a photo uploaded for a request but never bound to it (the send failed, or the member closed the request
    /// before it was answered) is removed by the first media sweep after this, like an unused report image (D499).</summary>
    public static readonly TimeSpan UnboundPurgeAfter = TimeSpan.FromHours(25);

    /// <summary>What the sender reads under their photo: checking, then sent to the team (passed or flagged alike), or not approved
    /// (a blocked one reads exactly like any refusal, D203).</summary>
    public static string MemberState(MediaStatus status) => status switch
    {
        MediaStatus.Pending => "team-checking",
        MediaStatus.Passed or MediaStatus.Uncertain => "team-sent",
        MediaStatus.Removed => "removed",
        _ => "not-approved",
    };

    /// <summary>What staff read about a photo in the thread: checking, ready, flagged, withheld (blocked: no view) or removed.</summary>
    public static string StaffState(MediaItem? item) => item switch
    {
        null => "removed",
        { Status: MediaStatus.Blocked } => "withheld",
        { RemovedAt: not null } => "removed",
        { Status: MediaStatus.Pending } => "checking",
        { Status: MediaStatus.Passed, ObjectKey: not null } => "ready",
        { Status: MediaStatus.Uncertain, ObjectKey: not null } => "flagged",
        _ => "removed",
    };

    /// <summary>Whether staff may open it: screened (passed or flagged), kept, and outside the sealed evidence store.</summary>
    public static bool Openable(MediaItem item) => StaffState(item) is "ready" or "flagged" && MediaPolicy.CaseReviewable(item)
        && item.ObjectKey is { } key && !key.StartsWith("evidence/", StringComparison.Ordinal);
}
