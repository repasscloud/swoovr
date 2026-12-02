namespace Swoovr.Contracts;

/// <summary>
/// D510 (#768): a handed-off question in Admin → Bot conversations. The list never carries the question; it is read one
/// handoff at a time (logged as sensitive access). Status: pending, assigned, resolved or cancelled. Mine: assigned to the caller.
/// ChatOpen: the member can still receive a reply.
/// </summary>
public sealed record BotHandoffSummary(Guid Id, string Status, string? ModeId, Guid BotId, string? BotName, Guid MemberId, string? MemberName, string Reason,
    DateTimeOffset CreatedAt, DateTimeOffset? ClaimedAt, DateTimeOffset? RepliedAt, DateTimeOffset? ClosedAt, string? CancelReason, Guid? AssigneeId, string? AssigneeName,
    bool Mine, bool ChatOpen, long Revision);

/// <summary>
/// One handoff with its question (null once erased by retention, D511). D527 (#860): Thread is the rest of the request in order
/// (the member's follow-ups and the team's replies), erased with the question. Conversation: whether member follow-ups reach the
/// team on this host (<c>Bots:Handoff:Conversation:Enabled</c>).
/// </summary>
public sealed record BotHandoffDetail(BotHandoffSummary Handoff, string? Question, bool QuestionErased, IReadOnlyList<BotHandoffThreadItem>? Thread = null,
    bool Conversation = false);

/// <summary>D527 (#860): one message in a request's thread. FromTeam: a "Swoovr team" reply (never who wrote it); otherwise the member's.</summary>
public sealed record BotHandoffThreadItem(Guid Id, bool FromTeam, string Text, DateTimeOffset SentAt);

/// <summary>D527 (#860): what changed on a request, for the Admin page's light refresh. Ids and counts only, never text, so
/// reading it isn't a sensitive view.</summary>
public sealed record BotHandoffStamp(string Status, long Revision, int Messages);

/// <summary>A staff action on a handoff, at the revision the caller saw.</summary>
public sealed record BotHandoffAction(long ExpectedRevision);

/// <summary>A staff reply, shown in the chat as "Swoovr team"; Resolve closes the handoff at the same time.</summary>
public sealed record BotHandoffReply(string? Text, long ExpectedRevision, bool Resolve = false);

public static class BotHandoffCodes
{
    /// <summary>Someone else changed the handoff since the caller loaded it.</summary>
    public const string Changed = "bot-handoff-changed";
    /// <summary>It is resolved or cancelled.</summary>
    public const string Closed = "bot-handoff-closed";
    /// <summary>Only the person it's assigned to (or an Admin) can do this.</summary>
    public const string NotAssignee = "bot-handoff-not-assignee";
    /// <summary>The chat is closed (a block, a disconnect or a deleted account), so no reply can be sent.</summary>
    public const string ChatClosed = "bot-handoff-chat-closed";
    /// <summary>D527 (#860): only a claimed request can be released.</summary>
    public const string NotClaimed = "bot-handoff-not-claimed";
}

/// <summary>D511 (#769): one row of bot counts. Count is null for 1–4 ("fewer than 5").</summary>
public sealed record BotInsightRow(Guid BotId, string? BotName, string? ModeId, int? FlowVersion, string Topic, string Metric, int? Count);

/// <summary>D511: counts for a period, totals by metric (suppressed the same way) and the handoff queue's state, all without text.</summary>
/// <param name="Truncated">More detail rows exist than are listed (totals still cover the whole period).</param>
public sealed record BotInsightsView(DateOnly From, DateOnly To, IReadOnlyList<BotInsightRow> Rows, IReadOnlyDictionary<string, int?> Totals, int Waiting, int Claimed,
    int? ResolvedInPeriod, int? CancelledInPeriod, bool Truncated = false);

/// <summary>D511: a draft step started from a resolved handoff; the editor opens the flow's draft at that step.</summary>
public sealed record BotDraftImprovementView(Guid FlowId, Guid DraftVersionId, string NodeId);
