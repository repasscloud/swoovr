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
    public const string HandoffPendingPrompt = "Your question is with the Swoovr team. You can keep using the menu while you wait, or close the request.";
    /// <summary>D527 (#860): the waiting card while the conversation switch is on: the chat is with the team until the request closes.</summary>
    public const string HandoffConversationPrompt = "Your request is open with the Swoovr team. Anything you type here goes to them, and their replies appear here, until the request is closed.";
    /// <summary>D527 (#860): said before the consent card while the conversation switch is on, so the member knows before saying yes.</summary>
    public const string HandoffConversationConsent = "Before you choose: if you pass your question on, anything you type in this chat while the request is open also goes to the team, so you can keep talking with them. Earlier messages aren't shared.";
    /// <summary>D556 (#893): the same line when photos go to the team too (Privacy Notice 0.27, D553).</summary>
    public const string HandoffConversationConsentPhotos = "Before you choose: if you pass your question on, anything you type and any photos you send in this chat while the request is open also go to the team, so you can keep talking with them. Earlier messages aren't shared.";
    /// <summary>D527: a photo, place or album sent while the request is open isn't passed on.</summary>
    /// <summary>D527 (PR 868 review): a text that wasn't passed on when it was sent (switch off, or a Close request was waiting).</summary>
    public const string HandoffTextNotShared = "I haven't passed that message on to the Swoovr team. Send it again if it's for them.";
    public const string HandoffMediaNotShared = "Only text goes to the Swoovr team, so I haven't passed that on. Type your message instead.";
    /// <summary>D556 (#893): with photos on, a place or album still isn't passed on to the team.</summary>
    public const string HandoffPlacesNotShared = "Places and albums don't go to the Swoovr team, so I haven't passed that on. You can type a message or send a photo instead.";
    /// <summary>D556: a photo sent while the request was closing, so it wasn't passed on.</summary>
    public const string HandoffPhotoNotShared = "I haven't passed that photo on to the Swoovr team. Send it again if it's for them.";
    /// <summary>
    /// D541 (#893): said instead of the waiting card when the request's card is already in the chat and still says what is
    /// shared, for a message that isn't passed on (the card is posted at most once per request, never again with each reply).
    /// </summary>
    public const string HandoffStillOpen = "Your question is still with the Swoovr team, and I haven't passed that message on. Type “close request” if you want to close it.";
    public const string HandoffNeedsQuestion = "Type your question first, then choose Ask the Swoovr team, and I'll pass that question on.";
    public const string HandoffCancelled = "Your request is closed. Nothing more will be shared with the team.";
    /// <summary>D510: the card shown while a question is with the team. D527 (#860): its cancel option reads "Close request".</summary>
    public const string PendingNodeId = "handoff-pending";
    public const string CloseRequestOption = "cancel-request";
    public const string CloseRequestLabel = "Close request";
    /// <summary>
    /// D510: menu or close. D527 (#860): with the conversation switch on, only Close request: the chat is with the team until
    /// the request closes, so typed text never goes to the menu by mistake.
    /// </summary>
    public static BotCardOutput PendingCard(bool conversation = false) => conversation
        ? new(HandoffConversationPrompt, [new(CloseRequestOption, CloseRequestLabel, BotCardAction.HandoffCancel)])
        : new(HandoffPendingPrompt, [new("menu", "Main menu", BotCardAction.Menu), new(CloseRequestOption, CloseRequestLabel, BotCardAction.HandoffCancel)]);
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
