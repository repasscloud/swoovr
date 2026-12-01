namespace Swoovr.Contracts;

// D509 (#767): Admin → Bots → Conversation flows. Admin only; changes need a recent sign-in. Flow copy is plain text, always.

/// <summary>The refusal codes the flow editor adds (the rest are <see cref="ProblemCodes"/>).</summary>
public static class BotFlowCodes
{
    /// <summary>Someone saved or published the draft since this copy was read.</summary>
    public const string RevisionConflict = "revision-conflict";
    /// <summary>The draft doesn't validate, so it can't be published (or previewed); the body lists the errors.</summary>
    public const string InvalidFlow = "invalid-flow";
    /// <summary>The JSON is too large or isn't a flow's shape, so it can't even be saved.</summary>
    public const string InvalidFlowJson = "invalid-flow-json";
    public const string NoDraft = "no-draft";
    public const string DraftExists = "draft-exists";
    public const string UnknownFlow = "unknown-flow";
    public const string UnknownVersion = "unknown-version";
    /// <summary>An assignment names a flow for another mode.</summary>
    public const string FlowModeMismatch = "flow-mode-mismatch";
    /// <summary>An assignment names a flow with no published version (the bot would have nothing to say).</summary>
    public const string FlowNotPublished = "flow-not-published";
    public const string InvalidPreview = "invalid-preview";
}

/// <summary>A bot that answers with a flow: assigned to it for the mode, or the mode's starter because nothing is assigned.</summary>
public sealed record BotFlowUseView(Guid BotId, string? DisplayName, string ModeId, bool Starter);

/// <summary>One flow in the list, with its dependency view.</summary>
public sealed record BotFlowSummaryView(Guid Id, string Key, string ModeId, string Name, int? PublishedNumber, bool Draft, IReadOnlyList<BotFlowUseView> UsedBy);

/// <summary>A bot's mode it is authorised in, and the flow it uses there (null: the mode's starter).</summary>
public sealed record BotFlowSlotView(Guid BotId, string? DisplayName, string ModeId, Guid? FlowId);

public sealed record BotFlowListView(IReadOnlyList<BotFlowSummaryView> Flows, IReadOnlyList<BotFlowSlotView> Slots);

/// <summary>A version as listed: number, status (draft, published, retired), who made and published it, and its revision.</summary>
public sealed record BotFlowVersionSummaryView(Guid Id, int Number, string Status, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset? PublishedAt, Guid? PublishedBy,
    long Revision, bool Seeded);

public sealed record BotFlowDetailView(Guid Id, string Key, string ModeId, string Name, IReadOnlyList<BotFlowVersionSummaryView> Versions, IReadOnlyList<BotFlowUseView> UsedBy);

/// <summary>A version with its graph (JSON, see <see cref="BotFlowGraphDocument"/>) and what stops it publishing.</summary>
public sealed record BotFlowVersionView(Guid Id, Guid FlowId, int Number, string Status, long Revision, string Graph, IReadOnlyList<string> Errors);

/// <summary>Create a flow for a mode: from the smallest valid flow, or a copy of another flow's published graph.</summary>
public sealed record BotFlowCreateRequest(string? ModeId, string? Name, Guid? CopyFrom = null);

/// <summary>Start a draft from the published version, or from an older version (rollback).</summary>
public sealed record BotFlowDraftRequest(Guid? FromVersionId = null);

/// <summary>Save the draft's graph (JSON), naming the draft and the revision it was read at (a replaced draft is a conflict).</summary>
public sealed record BotFlowSaveRequest(string? Graph, Guid DraftId, long ExpectedRevision);

/// <summary>Publish the draft the Admin reviewed: its id and revision.</summary>
public sealed record BotFlowPublishRequest(Guid DraftId, long ExpectedRevision);

/// <summary>Validation's answer: an empty list means the draft can be published.</summary>
public sealed record BotFlowErrorsView(IReadOnlyList<string> Errors);

/// <summary>
/// One preview turn. Kind: "start" (show NodeId, or the entry), "text" (Text typed at NodeId) or "choice" (OptionId of NodeId's
/// card). Mode is the chat's connection mode (the flow's own mode when empty).
/// </summary>
public sealed record BotFlowPreviewRequest(string? Kind, string? NodeId, string? Text, string? OptionId, string? Mode);

public sealed record BotFlowPreviewOptionView(string Id, string Label, string Action, string? Target);

/// <summary>What the bot would send: "text" (Text) or "card" (Text is the prompt, with Options).</summary>
public sealed record BotFlowPreviewOutputView(string Kind, string Text, IReadOnlyList<BotFlowPreviewOptionView> Options);

/// <summary>A preview turn's answer and where the chat would stand. Nothing was written.</summary>
public sealed record BotFlowPreviewView(IReadOnlyList<BotFlowPreviewOutputView> Outputs, string? NodeId, string Outcome, string? Topic, bool HandoffRequested);

/// <summary>Set (or clear with null) the flow a bot answers with in one mode.</summary>
public sealed record BotFlowAssignmentRequest(string? ModeId, Guid? FlowId);

/// <summary>
/// A flow's graph as JSON, for the Admin editor. The same shape the API stores (kebab-case kinds and actions); every field is
/// optional here so a half-built draft round-trips.
/// </summary>
public sealed record BotFlowGraphDocument(int Schema, string? Entry, string? Fallback, IReadOnlyList<BotFlowNodeDocument>? Nodes);

public sealed record BotFlowNodeDocument(string? Id, string? Kind, string? Text, IReadOnlyList<BotFlowOptionDocument>? Options = null, string? Next = null,
    IReadOnlyList<string>? Keywords = null, string? Back = null, IReadOnlyList<BotFlowBranchDocument>? Branches = null, string? Else = null, string? Topic = null);

public sealed record BotFlowOptionDocument(string? Id, string? Label, string? Action, string? Target = null, IReadOnlyList<string>? Aliases = null);

public sealed record BotFlowBranchDocument(string? When, string? Next);
