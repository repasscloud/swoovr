namespace Swoovr.Domain;

/// <summary>
/// #231 (owner, 6–7 November 2026): a member's private album. The plan sets how many (<see cref="PhotoAlbumPolicy.MaxAlbums"/>). Album photos are library photos (they use library spots); an adult photo approved for albums only
/// (<see cref="MediaItem.AlbumOnly"/>) lives in the one album it was uploaded into.
/// </summary>
public sealed class PhotoAlbum
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A photo in an album, in order. Removing a library photo from an album keeps it in the library.</summary>
public sealed class PhotoAlbumItem
{
    public Guid AlbumId { get; set; }
    public Guid MediaId { get; set; }
    public int Position { get; set; }
}

/// <summary>A mode whose chats the album may be shared in. Sharing itself is a later slice.</summary>
public sealed class PhotoAlbumMode
{
    public Guid AlbumId { get; set; }
    public string ModeId { get; set; } = "";
}

/// <summary>
/// #231: "Receive explicit media", one row per profile (mode). Off unless a row says otherwise, and only effective while
/// the member is ID Verified (<see cref="ExplicitMediaPolicy.Effective"/>).
/// </summary>
public sealed class ExplicitMediaPreference
{
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
    public bool Receive { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class PhotoAlbumPolicy
{
    /// <summary>
    /// CONFIRMED (owner, 28 December 2026, D569; amends D338): eight albums for Premium, four for Free and Plus. It limits only
    /// making new ones: after a downgrade every album stays, private as before.
    /// </summary>
    public static int MaxAlbums(PlanTier tier) => tier == PlanTier.Premium ? 8 : 4;
    /// <summary>CONFIRMED (#231): up to ten photos per album.</summary>
    public const int MaxPhotos = 10;
    public const int NameMax = 40;

    /// <summary>A trimmed name of 1–40 characters without control characters, or null.</summary>
    public static string? Name(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is { Length: > 0 and <= NameMax } && !trimmed.Any(char.IsControl) ? trimmed : null;
    }

    /// <summary>
    /// Only approved library photos that aren't album-only can be added from the library; an album-only photo stays in
    /// the album it was uploaded into.
    /// </summary>
    public static bool Addable(MediaItem item) => item is { Purpose: null, Status: MediaStatus.Passed, RemovedAt: null, AlbumOnly: false, ContentRating: ContentRating.Standard };

    /// <summary>A library photo can be removed from an album; an album-only one can only be deleted.</summary>
    public static bool Removable(MediaItem item) => !item.AlbumOnly;
}

public static class ExplicitMediaPolicy
{
    /// <summary>
    /// CONFIRMED (owner, 6 November 2026; supersedes D178): explicit media needs ID Verified status. A preference stored
    /// while verified stops counting if verification lapses.
    /// </summary>
    public static bool Allowed(MemberProfile profile) => IdVerificationPolicy.Current(profile);

    public static bool Effective(MemberProfile profile, bool stored) => stored && Allowed(profile);

    /// <summary>
    /// A reviewer may approve a photo for private albums only when it was uploaded into an album and its owner is ID
    /// Verified; explicit media is never approved for a profile mode.
    /// </summary>
    public static bool AlbumApprovalAllowed(MediaItem item, MemberProfile owner) => item.AlbumId is not null && item.Purpose is null && Allowed(owner);
}

/// <summary>
/// D470 (#653, F4 CONFIRMED by the owner 29 November 2026): a whole album shared in one chat. It covers the photos in the album
/// at that moment (<see cref="AlbumShareItem"/>, a snapshot: photos added later aren't shared), for one mode the pair is
/// connected in and the album is assigned to. The owner can stop it; the gate is checked again every time it is viewed.
/// </summary>
public sealed class AlbumShare
{
    public Guid Id { get; set; }
    public Guid AlbumId { get; set; }
    public Guid OwnerAccountId { get; set; }
    public Guid RecipientAccountId { get; set; }
    public Guid ConversationId { get; set; }
    /// <summary>The chat card ("album" message) that opens it.</summary>
    public Guid MessageId { get; set; }
    /// <summary>The mode it was shared for: connected in, album assigned to, and (for adult photos) the recipient's switch.</summary>
    public string ModeId { get; set; } = "";
    /// <summary>The album's name when it was shared.</summary>
    public string AlbumName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }
}

/// <summary>D470: one photo in a share's snapshot. Its id is what the recipient's signed link names (variant "share").</summary>
public sealed class AlbumShareItem
{
    public Guid Id { get; set; }
    public Guid ShareId { get; set; }
    public Guid MediaId { get; set; }
    public int Position { get; set; }
}

public static class AlbumSharePolicy
{
    /// <summary>
    /// D470: whether the recipient may see one photo of a share now. The photo is still approved, live and in the album (an
    /// owner who removes or deletes it takes it out of every share); an adult one also needs the explicit gate (D466).
    /// </summary>
    public static bool Visible(MediaItem item, bool stillInAlbum, bool standardAccess, bool explicitAccess) =>
        standardAccess && stillInAlbum && item is { Purpose: null, Status: MediaStatus.Passed, RemovedAt: null, ObjectDeletedAt: null } && item.ObjectKey is not null
        && (AttachmentPolicy.InheritedRating(item) == ContentRating.Standard || explicitAccess);
}

/// <summary>
/// D479 (#569, Q202, CONFIRMED by the owner 29 November 2026): a connected member asked to see the other's albums. It is a
/// chat card ("albumRequest" message) for both; only the album owner sees it as a request, with Share an album (the D470
/// flow) and Not now. The asker is never told how it was answered. One request per pair per 30 days, either way round.
/// </summary>
public sealed class AlbumRequest
{
    public Guid Id { get; set; }
    public Guid PairLow { get; set; }
    public Guid PairHigh { get; set; }
    public Guid AskerAccountId { get; set; }
    /// <summary>The member asked: whose albums.</summary>
    public Guid OwnerAccountId { get; set; }
    public Guid ConversationId { get; set; }
    /// <summary>The chat card ("albumRequest" message).</summary>
    public Guid MessageId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>When the owner answered it (shared an album in the chat, or Not now). Never shown to the asker.</summary>
    public DateTimeOffset? AnsweredAt { get; set; }
    /// <summary><see cref="AlbumRequestPolicy.Shared"/> or <see cref="AlbumRequestPolicy.NotNow"/>.</summary>
    public string? Answer { get; set; }
}

public static class AlbumRequestPolicy
{
    /// <summary>CONFIRMED (D479): one request per pair per 30 days. DEFAULT: whichever of the two asked, however it was answered.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);
    public const string Shared = "shared", NotNow = "not-now";
    public const int AnswerMax = 16;

    /// <summary>D479: the pair's last request (either way round) is under 30 days old.</summary>
    public static bool Limited(DateTimeOffset? lastAsked, DateTimeOffset now) => lastAsked is { } at && now - at < Window;

    /// <summary>
    /// D479 (202.2 A): the card offers Share an album and Not now to the owner only, while it isn't answered and the chat is
    /// open (ending the chat or a block closes it). The asker's card never changes, so a Not now is never shown to them.
    /// </summary>
    public static bool Pending(AlbumRequest request, Guid viewer, bool chatOpen) =>
        chatOpen && viewer == request.OwnerAccountId && request.AnsweredAt is null;
}
