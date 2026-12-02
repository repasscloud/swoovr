namespace Swoovr.Domain;

/// <summary>Ended: an accepted connection a block ended (Q42 rule 14, D143); unblocking doesn't bring it back.</summary>
/// <summary>Disconnected (D176): one member ended this mode's connection without blocking; Ended is a block (D143).</summary>
public enum ConnectionRequestStatus { Pending, Accepted, Declined, Withdrawn, Cancelled, Ended, Disconnected }

/// <summary>
/// A request from one member to another in one connection mode (D112, Q17 rules 29–31). Nothing connects on its own:
/// only the recipient's accept makes a connection. PairLow/PairHigh hold the two account ids in order so the database
/// can keep at most one pending request per pair and mode, whichever way it was sent.
/// </summary>
public sealed class ConnectionRequest
{
    public Guid Id { get; set; }
    public Guid FromAccountId { get; set; }
    public Guid ToAccountId { get; set; }
    public Guid PairLow { get; set; }
    public Guid PairHigh { get; set; }
    public string ModeId { get; set; } = "";
    public ConnectionRequestStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    /// <summary>The traveller's trip when a local sent this from the Travel feed (slice M); null from Explore.</summary>
    public Guid? TripId { get; set; }
    /// <summary>When an accepted connection was disconnected (D176), and by whom; null otherwise.</summary>
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? EndedBy { get; set; }
    /// <summary>D533 (issue 838): the sender's optional short introduction, null without one. Shown only while the request is
    /// pending; kept with the request record (export, holds, final deletion), and cleared if staff remove it.</summary>
    public string? Introduction { get; set; }

    public static (Guid Low, Guid High) Pair(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);
}

/// <summary>
/// One member blocking another (D112). A block works both ways: neither sees the other anywhere (Explore, profiles,
/// requests, Travel), and every answer about the other reads as not found, never "blocked".
/// </summary>
public sealed class Block
{
    public Guid BlockerAccountId { get; set; }
    public Guid BlockedAccountId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public static class BlockPolicy
{
    /// <summary>True when either person blocked the other.</summary>
    public static bool Separated(IEnumerable<Block> blocks, Guid a, Guid b) =>
        blocks.Any(x => x.BlockerAccountId == a && x.BlockedAccountId == b || x.BlockerAccountId == b && x.BlockedAccountId == a);
}

public enum RequestRefusal { None, SenderIsBot, NotAvailable, AlreadyConnected, AlreadyPending, RecentlyDeclined, RateLimited, RecentlyDisconnected, RequestsPaused, SenderModePaused }

/// <summary>Trusted facts about a would-be request, gathered by the API from application records.</summary>
/// <remarks>DisconnectedBySenderOf: when the recipient last disconnected the sender in this mode (D176), if they did.
/// RecipientPausedRequests: the recipient paused new requests in this mode (D534), or paused the whole mode (D535).
/// SenderModePaused: the sender paused this mode themselves (D535).</remarks>
public sealed record RequestFacts(
    bool SenderIsBot,
    bool SameAccount,
    bool Separated,
    bool RecipientShownToSender,
    bool Connected,
    bool Pending,
    DateTimeOffset? DeclinedAt,
    int SentInWindow,
    DateTimeOffset? DisconnectedBySenderOf = null,
    bool RecipientPausedRequests = false,
    bool SenderModePaused = false);

/// <summary>
/// Who may send a connection request (D112, D117). DEFAULT limits: 20 requests per sender in a rolling 24 hours, and
/// after a decline the same sender waits 30 days before asking again in that mode. A refusal for self, a block or an
/// unseen person is the same NotAvailable, so the answer never says why.
/// </summary>
public static class ConnectionRequestPolicy
{
    public const int PerDay = 20;
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    public static readonly TimeSpan AfterDecline = TimeSpan.FromDays(30);
    public static readonly TimeSpan AfterDisconnect = TimeSpan.FromDays(30);

    public static RequestRefusal CanSend(RequestFacts facts, DateTimeOffset now)
    {
        // Q11 rules 50–52: official bots never initiate.
        if (facts.SenderIsBot) return RequestRefusal.SenderIsBot;
        // D535 (issue 832): a member who paused this mode resumes it before starting anything new here.
        if (facts.SenderModePaused) return RequestRefusal.SenderModePaused;
        if (facts.SameAccount || facts.Separated || !facts.RecipientShownToSender) return RequestRefusal.NotAvailable;
        if (facts.Connected) return RequestRefusal.AlreadyConnected;
        if (facts.Pending) return RequestRefusal.AlreadyPending;
        // D534 (issue 833): the recipient paused new requests in this mode. Nothing is created, so the sender's daily
        // limit is untouched, and there is no way around it (no plan or payment changes it).
        if (facts.RecipientPausedRequests) return RequestRefusal.RequestsPaused;
        if (facts.DeclinedAt is { } declined && now - declined < AfterDecline) return RequestRefusal.RecentlyDeclined;
        // D176: the member who was disconnected waits 30 days in that mode; the one who disconnected may ask any time.
        if (facts.DisconnectedBySenderOf is { } ended && now - ended < AfterDisconnect) return RequestRefusal.RecentlyDisconnected;
        return facts.SentInWindow >= PerDay ? RequestRefusal.RateLimited : RequestRefusal.None;
    }

    /// <summary>D534: whether the member takes new requests in a mode. No row (never set up) reads as open. D535: a paused
    /// mode takes none either, whatever the request switch says.</summary>
    public static bool TakesRequests(MemberMode? recipient) => recipient?.RequestsPausedAt is null && recipient?.PausedAt is null;

    public enum Answer { Accept, Decline, Withdraw }

    /// <summary>
    /// The recipient accepts or declines a pending request; the sender withdraws it. Anyone else, or any request that is
    /// no longer pending, gets nothing (the API answers 404 for another member's ids, 409 for a settled request).
    /// </summary>
    public static bool MayAnswer(ConnectionRequest request, Guid caller, Answer answer) =>
        answer == Answer.Withdraw ? request.FromAccountId == caller : request.ToAccountId == caller;

    /// <summary>
    /// D176: either member may end an accepted connection in one mode without blocking. Nobody else, and nothing that
    /// isn't an accepted connection (the API answers 404 for another member's ids, 409 for anything not connected).
    /// </summary>
    public static bool MayDisconnect(ConnectionRequest request, Guid caller) =>
        request.FromAccountId == caller || request.ToAccountId == caller;

    public static bool Disconnect(ConnectionRequest request, Guid caller, DateTimeOffset now)
    {
        if (!MayDisconnect(request, caller) || request.Status != ConnectionRequestStatus.Accepted) return false;
        (request.Status, request.EndedAt, request.EndedBy) = (ConnectionRequestStatus.Disconnected, now, caller);
        return true;
    }

    public static ConnectionRequestStatus Outcome(Answer answer) => answer switch
    {
        Answer.Accept => ConnectionRequestStatus.Accepted,
        Answer.Decline => ConnectionRequestStatus.Declined,
        _ => ConnectionRequestStatus.Withdrawn,
    };
}

/// <summary>
/// D533 (issue 838): the optional introduction a member may send with a connection request. DEFAULT: up to 280 characters
/// after trimming, a few lines at most (new lines allowed, no other control characters), and no contact details (email
/// addresses, links, handles, phone numbers), refused with the same rule and words as profile text and captions
/// (<see cref="PictureTextPolicy.ContactDetails"/>), because the recipient hasn't agreed to anything yet. Screened like a chat
/// message (the text-harm queue, source <see cref="TextHarmSource.RequestIntroduction"/>). Both members see it only while
/// the request is pending: once it's withdrawn, declined, cancelled (a block or a deletion request) or answered it's gone
/// from both sides' lists. A reply is never required; accepting or declining works as before.
/// </summary>
public static class RequestIntroductionPolicy
{
    public const int Max = 280, MaxLines = 5;

    /// <summary>Trimmed, Windows line endings made plain; null when blank (no introduction).</summary>
    public static string? Clean(string? text)
    {
        var trimmed = text?.Replace("\r\n", "\n").Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public static PictureTextError Check(string? text)
    {
        if (text is null) return PictureTextError.None;
        if (text.Any(c => char.IsControl(c) && c != '\n') || text.Count(c => c == '\n') >= MaxLines) return PictureTextError.ControlCharacters;
        if (text.Length > Max) return PictureTextError.TooLong;
        return PictureTextPolicy.ContactDetails(text) ? PictureTextError.ContactDetails : PictureTextError.None;
    }

    /// <summary>What either member of the request reads: the introduction only while the request is pending.</summary>
    public static string? Shown(ConnectionRequest request) => request.Status == ConnectionRequestStatus.Pending ? request.Introduction : null;
}

/// <summary>
/// D536 (DEFAULT, #834): the optional Explore filter "Hide people I've declined". Direction is the viewer's own decisions
/// only: a person is left out when they sent the viewer a request in this mode and the viewer declined it. It never looks
/// at requests the viewer sent, so nothing about who declined the viewer can be learned from it. Only Declined counts:
/// withdrawn, cancelled, ended and disconnected requests are not hidden (no blanket exclusion). A pending or accepted
/// request between the two in this mode (a later request, a reconnection) supersedes the old decline, so they show again.
/// Another mode's history never counts. If the declined record is gone (deleted with either account), so is the effect.
/// The API applies the same rule in the candidate query (ProfileEndpoints.ExceptDeclined); keep the two in step.
/// </summary>
public static class DeclinedFilterPolicy
{
    public static bool Hides(bool hideDeclined, Guid viewer, Guid person, string modeId, IEnumerable<ConnectionRequest> requests)
    {
        if (!hideDeclined) return false;
        var between = requests.Where(r => r.ModeId == modeId
            && (r.FromAccountId == person && r.ToAccountId == viewer || r.FromAccountId == viewer && r.ToAccountId == person)).ToList();
        return between.Any(r => r.FromAccountId == person && r.Status == ConnectionRequestStatus.Declined)
            && !between.Any(r => r.Status is ConnectionRequestStatus.Pending or ConnectionRequestStatus.Accepted);
    }
}
