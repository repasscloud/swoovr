namespace Swoovr.Domain;

/// <summary>
/// D503, D506: the "structured" provider. Authored, deterministic answers only: no model, no network, no free composition. Until
/// a conversation flow is published for the bot's mode (D508), it answers every message with that mode's fixed holding reply,
/// in the mode's tone (#761, without the word "AI"). It never claims to have done anything, found anyone or read the chat.
/// </summary>
public sealed class BotStructuredProvider : IBotResponseProvider
{
    public string Key => BotProviders.Structured;

    public Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken)
    {
        var text = context.Input.Kind == BotInputKind.Media ? BotCopy.CantRead : BotCopy.Holding(context.ModeId);
        return Task.FromResult(new BotTurnResult([new BotTextOutput(text)], BotOutcomes.Fallback, context.FlowVersionId, context.NodeId));
    }
}

/// <summary>Fixed bot wording that isn't part of an authored flow. Plain text (never HTML or markdown).</summary>
public static class BotCopy
{
    public const string CantRead = "I can only read text and the choices I offer, so I can't open photos, places or albums. Type your question instead and I'll do my best to point you in the right direction.";

    public const string MenuLead = "Here's what I can help with.";
    public const string Goodbye = "Thanks for chatting. Send me a message any time and I'll show you the menu again.";
    public const string HandoffUnavailable = "Passing questions to the Swoovr team isn't available here yet. You can contact Support any time from Me → Support.";
    public const string HandoffCreated = "Thanks. I've passed your question to the Swoovr team. Someone will reply in this chat when they can.";
    public const string HandoffPendingPrompt = "Your question is with the Swoovr team. You can keep using the menu while you wait, or cancel the request.";
    public const string HandoffNeedsQuestion = "Type your question first, then choose Ask the Swoovr team, and I'll pass that question on.";
    public const string HandoffCancelled = "Your request is cancelled. Nothing more will be shared with the team.";
    /// <summary>D510: the card shown while a question is with the team (menu, or cancel the request).</summary>
    public const string PendingNodeId = "handoff-pending";
    public static BotCardOutput PendingCard() => new(HandoffPendingPrompt,
        [new("menu", "Main menu", BotCardAction.Menu), new("cancel-request", "Cancel my request", BotCardAction.HandoffCancel)]);
    public const string HandoffDeclined = "No problem, nothing has been shared. Here's the menu again.";

    /// <summary>The mode's holding reply when no conversation flow is published yet.</summary>
    public static string Holding(string? mode) => mode switch
    {
        ConnectionModeIds.Dating => "Thanks for your message! I'm Swoovr's dating companion. I answer with set topics rather than open conversation, and I'm still getting mine ready. In the meantime, the Safety centre has tips for meeting someone new.",
        ConnectionModeIds.Friends => "Thanks for writing! I'm Swoovr's friendship companion. I answer with set topics rather than open conversation, and mine are on their way. Meanwhile, Explore in Friends is a great place to find people with shared interests.",
        ConnectionModeIds.Activities => "Love the enthusiasm! I'm Swoovr's activities companion. I answer with set topics rather than open conversation, and I'm still lining them up. Meanwhile, have a look around Explore in Activities for people to do things with.",
        ConnectionModeIds.Business => "Thanks for your message. I'm Swoovr's business companion. I answer with set topics rather than open conversation, and mine are being prepared. Meanwhile, Explore in Business is the place to start networking.",
        _ => "Thanks for your message. I'm an official Swoovr bot. I answer with set topics rather than open conversation, and mine are being prepared.",
    };
}
