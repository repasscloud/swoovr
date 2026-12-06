namespace Swoovr.Domain;

/// <summary>What a member sent that a bot answers (D506): text, a card choice (D507) or something it can't read (photo, place, album).</summary>
public enum BotInputKind { Text, Choice, Media }

/// <summary>Pending until the responder answers it (Done) or it can no longer be answered (Cancelled: the chat closed, a block, an inactive account).</summary>
public enum BotTurnStatus { Pending, Done, Cancelled }

/// <summary>
/// D506 (#764): one member message to an official bot, waiting for the bot's answer. Written in the same transaction as the
/// message (no fire-and-forget), one per message (unique <see cref="TriggerMessageId"/>), and finished in the same transaction
/// as the bot's reply, so a retry, a restart or two hosts never answer twice. Holds ids and machine values only, never text.
/// It goes with the message (cascade): deleting the member's messages removes their turns.
/// </summary>
public sealed class BotTurn
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid BotAccountId { get; set; }
    public Guid MemberAccountId { get; set; }
    public Guid TriggerMessageId { get; set; }
    public BotInputKind InputKind { get; set; }
    /// <summary>D507: for a card choice, the card's message and the option chosen (checked against the card when it was chosen).</summary>
    public Guid? CardMessageId { get; set; }
    public string? OptionId { get; set; }
    public BotTurnStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>When the responder may next try; set forward after a failed attempt.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>The provider's outcome on Done (<see cref="BotOutcomes"/>), or why it was cancelled (<see cref="BotTurnCancel"/>).</summary>
    public string? Outcome { get; set; }
    /// <summary>A machine code for the last failed attempt (an exception type name), never content.</summary>
    public string? FailureCode { get; set; }
}

/// <summary>
/// D506: where one bot conversation stands. Created on the first turn (so chats from before this change start at the menu on
/// the member's next message, with no greeting replay). The mode is the conversation's origin mode. Flow version and step
/// are pinned here (D508); null until a flow answers.
/// </summary>
public sealed class BotConversationState
{
    public Guid ConversationId { get; set; }
    public Guid BotAccountId { get; set; }
    public string? ModeId { get; set; }
    public Guid? FlowVersionId { get; set; }
    public string? NodeId { get; set; }
    /// <summary>D510: the member's last message the bot couldn't answer; the question a handoff would share.</summary>
    public Guid? PendingQuestionMessageId { get; set; }
    /// <summary>D510: the chat's open handoff, if any.</summary>
    public Guid? HandoffId { get; set; }
    /// <summary>D527 (PR 868 review): the latest handoff offer shown here carried the follow-ups line, so accepting it shares them.</summary>
    public bool FollowUpsOffered { get; set; }
    /// <summary>D556 (#893): the latest offer's line also said photos go to the team, so accepting it shares them.</summary>
    public bool PhotosOffered { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Revision { get; set; }
}

public static class BotOutcomes
{
    public const string Answered = "answered", Fallback = "fallback", HandoffOffered = "handoff-offered", HandoffRequested = "handoff-requested", Deferred = "deferred";
    public static readonly IReadOnlyList<string> All = [Answered, Fallback, HandoffOffered, HandoffRequested, Deferred];
    /// <summary>D527 (#860): a turn's record when the member's message went to the team and the bot said nothing (never a provider's outcome).</summary>
    public const string ToTeam = "to-team";
}

public static class BotTurnCancel
{
    public const string Closed = "cancelled-closed", Unavailable = "cancelled-unavailable", NotABot = "cancelled-not-a-bot", Failed = "cancelled-failed";
}

/// <summary>
/// D506: the limits on answering. A provider's answer is capped (outputs, text length), failures back off and stop after a few
/// tries, and the reply's time is always after the member's message, each output a microsecond after the one before, so a
/// thread's order (sent time, then id) is the order the bot wrote in.
/// </summary>
public static class BotTurnPolicy
{
    /// <summary>PR 784 review: room for a flow's longest rendering (<see cref="BotFlowGraph.MaxRenderedOutputs"/>) plus two fixed lines
    /// the engine may add before it (the can't-read or menu lead line, and a handoff note).</summary>
    public const int MaxOutputs = BotFlowGraph.MaxRenderedOutputs + 2, MaxAttempts = 5, Batch = 50;
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(3, Math.Max(0, attempts - 1))));

    /// <summary>The input kind of a member message, or null when a bot has nothing to answer (farewells, system notes, cards a bot sent).</summary>
    public static BotInputKind? InputFor(MessageKind kind) => kind switch
    {
        MessageKind.Text => BotInputKind.Text,
        MessageKind.BotChoice => BotInputKind.Choice,
        MessageKind.Photo or MessageKind.Location or MessageKind.Album or MessageKind.AlbumRequest or MessageKind.Meetup => BotInputKind.Media,
        _ => null,
    };

    /// <summary>The sent time of the i-th output: after the trigger and after the newest message, one microsecond apart.</summary>
    public static DateTimeOffset SentAt(DateTimeOffset now, DateTimeOffset latest, int index)
    {
        var start = now > latest ? now : latest.AddTicks(10);
        return start.AddTicks(10L * index);
    }

    /// <summary>
    /// Whether a provider's answer may be written: at least one output, at most <see cref="MaxOutputs"/>, every text a clean
    /// message (1–2,000 characters, no control characters), and a known outcome.
    /// </summary>
    public static bool Acceptable(BotTurnResult result) =>
        result.Outputs.Count is > 0 and <= MaxOutputs && BotOutcomes.All.Contains(result.Outcome)
        && result.Outputs.All(o => o switch
        {
            BotTextOutput t => MessagingPolicy.CleanText(t.Text) == t.Text,
            BotCardOutput card => BotCardPolicy.Valid(card),
            _ => false,
        });
}

/// <summary>What the member sent: their text (cleaned), or the kind of thing a bot can't read.</summary>
/// <param name="OptionId">D507: the option a member chose on a card (Kind Choice); already checked against that card.</param>
/// <param name="Chosen">PR 782 review: that option exactly as the card offered it (label, action, target), from the card the member used.</param>
public sealed record BotTurnInput(BotInputKind Kind, string? Text, string? OptionId = null, BotCardOption? Chosen = null);

/// <summary>
/// D506: everything a provider gets for one turn. Ids, the mode, the pinned flow version and step, and this input. Never an
/// account token, a credential or the chat's history. <see cref="TurnId"/> is the correlation and idempotency key.
/// </summary>
/// <param name="OpenCard">D507: the options of the chat's newest open card, if any, so typed text can pick one.</param>
/// <param name="HandoffPending">D510: the member's question is with the Swoovr team.</param>
public sealed record BotTurnContext(Guid TurnId, Guid BotAccountId, Guid ConversationId, string? ModeId, Guid? FlowVersionId, string? NodeId, BotTurnInput Input,
    IReadOnlyList<BotCardOption>? OpenCard = null, bool HandoffPending = false);

/// <summary>One thing the bot sends: text, or a card of choices (<see cref="BotCardOutput"/>, D507).</summary>
public abstract record BotOutput;
public sealed record BotTextOutput(string Text) : BotOutput;

/// <summary>A provider's answer: what to send, where the conversation now stands, and the outcome (<see cref="BotOutcomes"/>).</summary>
/// <param name="HandoffCancelled">D510: the member cancelled their waiting question; the responder closes it.</param>
/// <param name="Topic">D511: the topic the answer reached, for counts.</param>
/// <param name="Event">D511: a handoff event this turn caused (<see cref="BotMetrics"/>), for counts.</param>
/// <param name="Unanswered">PR 787 review: the member's text matched nothing (even when the fallback step offers a person).</param>
public sealed record BotTurnResult(IReadOnlyList<BotOutput> Outputs, string Outcome, Guid? FlowVersionId = null, string? NodeId = null, bool HandoffCancelled = false,
    string? Topic = null, string? Event = null, bool Unanswered = false);

/// <summary>
/// D506: the one contract every way of answering sits behind. Phase one has only "structured" (authored, deterministic text;
/// D503). A future provider (#770: an external or local model, a human operator) needs the owner's approval (Q216) and plugs
/// in here without changing chat. A provider never writes to the database or sends anything itself; the responder does.
/// </summary>
public interface IBotResponseProvider
{
    string Key { get; }
    Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken);
}

public static class BotProviders
{
    public const string Structured = "structured";
    /// <summary>D506 kill switch: the only provider that may be configured. Anything else stops the API at start.</summary>
    public static readonly IReadOnlyList<string> Allowed = [Structured];
}
