namespace Swoovr.Contracts;

/// <summary>
/// A conversation as one member sees it (D143): the other person, when it last moved, and whether the member may write
/// now (CanSend; the API checks again on every send). No read receipts, presence or typing (Q42 rules 6–7).
/// AwaitingReply (#300, D380; set when one conversation is opened): the member reached the other person's
/// unanswered-message limit and can write again once they reply. It never says what the limit is.
/// Issue 541: Unread counts the other person's delivered messages since this member last opened the conversation (their own
/// state only; never shown to the sender). ModeId is the mode the conversation started in (OriginModeId), so the list can
/// name it truthfully; null for conversations from before modes were recorded.
/// </summary>
public sealed record ConversationView(Guid Id, PersonSummary Person, DateTimeOffset CreatedAt, DateTimeOffset? LastMessageAt, bool CanSend, bool Closed = false,
    bool AwaitingReply = false, int Unread = 0, string? ModeId = null, bool Archived = false);

/// <summary>
/// A message as one member sees it. Kind removed-by-moderation carries neutral text and cannot be unsent; it is distinct from member deletion. CanDelete: theirs and within five minutes (delete for both, rule 8). Deleted: shown
/// as deleted, with no text (Q59, D167); the text stays on the server for 30 days for investigations. A photo message
/// (#41) carries Photo (a short-lived link) once it passed screening; the sender also sees PhotoState: checking,
/// in-review, approved or not-approved (a blocked photo reads as not-approved). The recipient never sees a photo message before it passed.
/// D423 (#546): Explicit is true for an explicit photo (it opens blurred with Show, for both), and absent otherwise. The sender's PhotoState is
/// not-accepted when it couldn't be delivered; the recipient then never sees the message at all.
/// D555 (#893): Links are a "staffReply" message's quick links to Swoovr pages, as keys the client maps to its own routes.
/// </summary>
public sealed record MessageView(Guid Id, Guid ConversationId, bool Mine, string Kind, string Text, DateTimeOffset SentAt, bool CanDelete, bool Deleted = false,
    PhotoView? Photo = null, string? PhotoState = null, MeetupView? Meetup = null, bool? Explicit = null, ChatLocationView? Location = null, SharedAlbumCard? Album = null,
    AlbumRequestCard? AlbumRequest = null, BotCardView? BotCard = null, IReadOnlyList<string>? Links = null);

/// <summary>
/// D507 (#765): a "botCard" message's card. Open is true only for the member while it can still be answered (the chat's newest
/// card, nothing chosen). Chosen names the option picked, if any. Each option's Action is one of goto, link, back, menu,
/// handoff-offer, handoff-accept, handoff-decline, handoff-cancel, restart, end; Link is a screen key for action "link".
/// </summary>
public sealed record BotCardView(string Prompt, IReadOnlyList<BotCardOptionView> Options, bool Open, string? Chosen);

public sealed record BotCardOptionView(string Id, string Label, string Action, string? Link = null);

/// <summary>D507: the member's choice on a bot's card.</summary>
public sealed record BotChoiceRequest(string? OptionId);

/// <summary>
/// D479 (#569): an "albumRequest" message's card. Pending is true only for the album owner while it can still be answered
/// (Share an album or Not now). The asker's card is always the same, so it never says how it was answered.
/// </summary>
public sealed record AlbumRequestCard(Guid Id, bool Pending);

/// <summary>
/// D470 (#653, F4): an "album" message's card. Open is whether it can be opened now (for the recipient: shared, not stopped and
/// the gate holds; for the owner: not stopped). Photos is how many this viewer would see; never which ones are hidden or why.
/// </summary>
public sealed record SharedAlbumCard(Guid ShareId, string Name, int Photos, bool Open, bool Stopped);

/// <summary>D470: a shared album as its viewer sees it. Links are short-lived; the recipient's are checked again when served.</summary>
public sealed record SharedAlbumView(Guid ShareId, string Name, bool Mine, IReadOnlyList<SharedAlbumPhoto> Photos);
public sealed record SharedAlbumPhoto(Guid Id, string Link, bool Explicit);

/// <summary>
/// Issue 544 (D455): a "location" message's place: the exact point the sender chose (5 decimal places) and an optional label.
/// Absent once the message is deleted for both or removed by Swoovr. Text carries the label (or is empty).
/// </summary>
public sealed record ChatLocationView(double Latitude, double Longitude, string? Label);

/// <summary>Issue 543 (D456): send one of my own approved library photos in a chat.</summary>
public sealed record LibraryPhoto(Guid? PhotoId);

/// <summary>D466 (#543, #431 §4): send one photo from one of my own albums.</summary>
public sealed record AlbumPhoto(Guid? AlbumId, Guid? PhotoId);

/// <summary>
/// D466: one of my albums I may send from in this chat (shared in a mode we're connected in). ExplicitAccepted is whether its
/// explicit photos may be sent to this person now; it says no more than a refused send would (never which check failed).
/// </summary>
public sealed record ChatAlbumOption(Guid Id, string Name, bool ExplicitAccepted, Guid? SharedHere = null);

/// <summary>Issue 544: share one place in a chat. Label is optional, one line of up to 80 characters.</summary>
public sealed record ShareLocation(double? Latitude, double? Longitude, string? Label);

/// <summary>
/// Issue 545 (D430): a private 1-on-1 meet-up invitation as one of its two members sees it (the card of a "meetup" message).
/// State is pending, accepted, declined, withdrawn, superseded, cancelled, expired (pending past its time) or past (accepted
/// and over). Mine: this member proposed it. The Can… flags are what this member may do now; the API checks again.
/// </summary>
public sealed record MeetupView(Guid Id, Guid ConversationId, string ModeId, string Category, string CategoryLabel, string Venue, DateTimeOffset StartsAt,
    int? DurationMinutes, string? Note, string State, bool Mine, bool CanAccept, bool CanDecline, bool CanSuggest, bool CanWithdraw, bool CanCancel,
    string? WithName = null, string? Address = null, Guid? PlaceId = null);

/// <summary>Issue 545: a proposal (or suggested changes). StartsAt carries the member's own offset; Note is optional.
/// D491 (issue 712): PlaceId picks a Swoovr place; its name and address are used and Venue is ignored.</summary>
public sealed record MeetupRequest(string? Category, string? Venue, DateTimeOffset StartsAt, int? DurationMinutes, string? Note, Guid? PlaceId = null);

/// <summary>Issue 545: the categories offered in a mode, in order.</summary>
public sealed record MeetupCategoryView(string Id, string Label);

/// <summary>Newest first; Before is the cursor for the next page (the oldest message's time).</summary>
/// <param name="FirstUnread">PR 579 review: on the newest page only, the first message that was unread before this read
/// (the unread count's own rule), which may be on an earlier page; null when nothing was unread.</param>
public sealed record MessagePage(IReadOnlyList<MessageView> Items, bool More, DateTimeOffset? Before, Guid? FirstUnread = null);

/// <summary>Opens (or returns) the conversation with a connected member, by their public profile id.</summary>
public sealed record StartConversation(Guid To, string? Mode = null);

public sealed record NewMessage(string? Text);

/// <summary>#41, Q85: ends the conversation; Closing is "thanks", "not-a-match", "take-care" or null for none.</summary>
public sealed record EndConversation(string? Closing);

/// <summary>#41: a suggested first line from an intention chip both members picked in a mode they share. Fills the box; never sent by itself.</summary>
public sealed record ConversationStarter(string Chip, string Text);

/// <summary>
/// What the messaging hub pushes (SignalR, D143): "message" with a MessageView, "deleted" with the conversation and
/// message ids, "closed" with the conversation id when a block closes it, "released" (#300, D380) with the conversation
/// id when the other member loosened their unanswered-message limit enough for this member to write again (only to a
/// member it frees; clients read the conversation again). Clients send through the REST routes.
/// </summary>
public sealed record MessageDeleted(Guid ConversationId, Guid MessageId);
public sealed record ConversationClosed(Guid ConversationId);
public sealed record ConversationReleased(Guid ConversationId);
