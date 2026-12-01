namespace Swoovr.Domain;

public enum BotHandoffStatus { Pending, Assigned, Resolved, Cancelled }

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
}

public enum BotHandoffRefusal { None, NotFound, Closed, NotAssignee, Stale, ChatClosed }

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

    /// <summary>Whether the erase is due: closed (resolved or cancelled) more than 90 days ago and still holding text.</summary>
    public static bool EraseDue(BotHandoff handoff, DateTimeOffset now) =>
        handoff.Question is not null && !Open(handoff.Status) && handoff.ClosedAt is { } closed && now - closed > QuestionRetention;
}
