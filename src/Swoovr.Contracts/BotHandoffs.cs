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

/// <summary>D527 (#860): one message in a request's thread. FromTeam: a "Swoovr team" reply (never who wrote it); otherwise the member's.
/// D555 (#893): Links are a team reply's quick links (keys, see <see cref="BotHandoffLinks"/>).</summary>
/// <param name="PhotoId">D556 (#893): a member's photo sent to the team (Text is then empty); open it with the photo view.</param>
/// <param name="PhotoState">D556: checking, ready, flagged, withheld (blocked by screening; never viewable) or removed.</param>
public sealed record BotHandoffThreadItem(Guid Id, bool FromTeam, string Text, DateTimeOffset SentAt, IReadOnlyList<string>? Links = null, Guid? PhotoId = null, string? PhotoState = null);

/// <summary>D527 (#860): what changed on a request, for the Admin page's light refresh. Ids and counts only, never text, so
/// reading it isn't a sensitive view.</summary>
/// <param name="Photos">PR 926 review: the thread's photo states in order (see <see cref="PhotoStates"/>), so a photo that finishes
/// screening while the page is open is brought in (the Open photo button appears) without counting as a change by someone else.</param>
public sealed record BotHandoffStamp(string Status, long Revision, int Messages, string Photos = "")
{
    /// <summary>The photo states of a thread, in order, as one value (states only: no ids, no text).</summary>
    public static string PhotoStates(IEnumerable<string?> states) => string.Join(",", states);
}

/// <summary>A staff action on a handoff, at the revision the caller saw.</summary>
public sealed record BotHandoffAction(long ExpectedRevision);

/// <summary>A staff reply, shown in the chat as "Swoovr team"; Resolve closes the handoff at the same time. D555 (#893): Links are
/// up to three quick links to Swoovr pages, chosen from <see cref="BotHandoffLinks"/> (text is still required).</summary>
public sealed record BotHandoffReply(string? Text, long ExpectedRevision, bool Resolve = false, IReadOnlyList<string>? Links = null);

/// <summary>D555 (#893): the quick links staff may add to a reply on this request: the fixed Swoovr pages, then the member's own
/// support cases (newest first, "support-case:{id}"). Keys only; Admin shows each with its label.</summary>
public sealed record BotHandoffLinks(IReadOnlyList<string> Keys);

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
    /// <summary>D555 (#893): a quick link that isn't on the list for this request, or more than three.</summary>
    public const string InvalidLinks = "bot-handoff-invalid-links";
}

/// <summary>D511 (#769): one row of bot counts. Count is null for 1–4 ("fewer than 5").</summary>
public sealed record BotInsightRow(Guid BotId, string? BotName, string? ModeId, int? FlowVersion, string Topic, string Metric, int? Count);

/// <summary>D511: counts for a period, totals by metric (suppressed the same way) and the handoff queue's state, all without text.</summary>
/// <param name="Truncated">More detail rows exist than are listed (totals still cover the whole period).</param>
/// <param name="ByBot">Issue 894: the whole period summed per bot (Key: the bot's id, Label: its display name).</param>
/// <param name="ByMode">Issue 894: summed per mode (Key: the mode id; "" for counts without a mode).</param>
/// <param name="ByTopic">Issue 894: summed per topic (Key: the flow topic; counts without a topic are left out), most reached first.</param>
public sealed record BotInsightsView(DateOnly From, DateOnly To, IReadOnlyList<BotInsightRow> Rows, IReadOnlyDictionary<string, int?> Totals, int Waiting, int Claimed,
    int? ResolvedInPeriod, int? CancelledInPeriod, bool Truncated = false, IReadOnlyList<BotInsightGroup>? ByBot = null, IReadOnlyList<BotInsightGroup>? ByMode = null,
    IReadOnlyList<BotInsightGroup>? ByTopic = null);

/// <summary>Issue 894 (D511 rule): one summary line, every metric summed over the whole period and then suppressed like the rows
/// (1–4 is null, "fewer than 5"). Counts only: no text and no members.</summary>
public sealed record BotInsightGroup(string Key, string? Label, IReadOnlyDictionary<string, int?> Counts);

/// <summary>D511: a draft step started from a resolved handoff; the editor opens the flow's draft at that step.</summary>
public sealed record BotDraftImprovementView(Guid FlowId, Guid DraftVersionId, string NodeId);
