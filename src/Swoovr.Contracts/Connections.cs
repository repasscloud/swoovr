namespace Swoovr.Contracts;

/// <summary>Another member as a request or block list shows them: public id, display name and public badges only.</summary>
/// <param name="Photo">Issue 539: the person's main photo for the row's mode (approved, short-lived link), as on Explore cards; null in single answers.</param>
/// <param name="Age">Issue 539: age only where that mode shows it and the person allows it (D138, D418); never a date of birth.</param>
public sealed record PersonSummary(Guid Id, string? DisplayName, IReadOnlyList<BadgeView> Badges, PhotoView? Photo = null, int? Age = null);

/// <summary>
/// A connection request as one of its two members sees it (D112). Direction is "received" or "sent"; status is
/// "pending", "accepted", "declined", "withdrawn" or "cancelled".
/// Visiting is set when a local sent the request from the Travel feed: the traveller's trip it was about (slice M).
/// Introduction (D533, issue 838) is the sender's optional short introduction, only while the request is pending.
/// </summary>
public sealed record ConnectionRequestView(Guid Id, string Mode, string Direction, string Status, PersonSummary Person, DateTimeOffset CreatedAt,
    VisitView? Visiting = null, string? Introduction = null);

public sealed record RequestPage(IReadOnlyList<ConnectionRequestView> Items, int Page, bool More);

/// <summary>Trip is the recipient's trip when a local sends from the Travel feed; it must be one the sender can see there.
/// Introduction (D533, issue 838): optional, up to 280 characters, no contact details; blank means none.</summary>
public sealed record NewConnectionRequest(Guid To, string Mode, Guid? Trip = null, string? Introduction = null);

/// <summary>D533 (issue 838): the introduction's length for the web's counter; the API's rule is RequestIntroductionPolicy (same value, checked).</summary>
public static class RequestIntroductionLimits
{
    public const int Max = 280;
}

public sealed record BlockRequest(Guid ProfileId);
public sealed record BlockedPerson(Guid Id, string? DisplayName, DateTimeOffset Since);

/// <summary>Issue 572 (D448): whether the viewer has privately saved this member.</summary>
public sealed record FavouriteState(bool Favourite);

/// <summary>One member the viewer saved, while their profile is open to the viewer.</summary>
/// <param name="Modes">D450: the mode ids the viewer can open this profile in now, each a link on the Favourites page. The first
/// is the mode the row's name, photo and age come from (PR 605 review).</param>
public sealed record FavouriteView(PersonSummary Person, DateTimeOffset SavedAt, IReadOnlyList<string>? Modes = null);
