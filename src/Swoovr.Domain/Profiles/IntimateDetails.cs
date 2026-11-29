namespace Swoovr.Domain;

/// <summary>
/// D473 part 2 (#663 §2, notice 0.23): who may see a member's intimate details, decided by the profile view for one viewer
/// and one profile. Connected: the two are connected in Dating now (an accepted, unended Dating connection), which a
/// connections-only detail needs.
/// </summary>
public sealed record IntimateAudience(bool Connected);

/// <summary>
/// D473 part 2 (#663 §2, owner: "Apply all proposed intimate attribute safeguards"; notice 0.23: "Intimate details are hidden
/// by default, available only in Dating, and never shown on Explore cards or non-Dating profiles. Both the person
/// publishing and the person viewing intimate details must be ID Verified; the viewer must separately opt in. You may
/// restrict intimate details to connections. Blocking, account restrictions and current permissions override
/// publication."). Every rule is decided on the server, for every request.
/// </summary>
public static class IntimateDetailPolicy
{
    /// <summary>The only mode intimate details are ever published or shown in.</summary>
    public const string Mode = "dating";

    /// <summary>
    /// "Viewing these details is not consent to sexual contact, explicit messages or images." Shown where the viewer opts
    /// in and on every profile's intimate card.
    /// </summary>
    public const string NotConsent = "Viewing these details is not consent to sexual contact, explicit messages or images.";

    /// <summary>
    /// D480 (#693): ID Verified now, the same rule as the badge: an approved check with no name or date-of-birth review open.
    /// (PR 700 adds this rule as IdVerificationPolicy.Current; it is written out here so this change stands on its own, and
    /// can call that helper once both are merged.)
    /// </summary>
    public static bool IdVerified(MemberProfile profile) =>
        profile.IdStatus == VerificationStatus.Verified && profile.DobCheck == DobCheck.None && profile.NameCheck == NameCheck.None;

    /// <summary>
    /// The member's "Show me intimate details" (Dating) counts only while they are ID Verified, like Receive explicit media.
    /// It is a viewing preference, not consent to collecting their own details and not the notice acknowledgement.
    /// </summary>
    public static bool ShowsToViewer(MemberProfile viewer) => viewer.ShowIntimateDetails && IdVerified(viewer);

    /// <summary>
    /// Whether a viewer may see any of the publisher's intimate details: the flag on; the profile shown to them in Dating;
    /// the publisher ID Verified now (a lapse or an open review hides what they published); the viewer ID Verified now and
    /// opted in; neither of them under any live restriction, suspension or termination (DEFAULT: any restriction, whatever
    /// it names, as the safer reading of "account restrictions override publication"); never oneself. Blocks are decided
    /// before this (a blocked pair never sees the profile at all). Null: nothing intimate is sent.
    /// </summary>
    public static IntimateAudience? Audience(bool enabled, bool shownInDating, MemberProfile viewer, Enforcement viewerEnforcement, MemberProfile publisher,
        Enforcement publisherEnforcement, bool connectedInDating)
    {
        if (!enabled || !shownInDating || viewer.AccountId == publisher.AccountId) return null;
        if (!IdVerified(publisher) || !ShowsToViewer(viewer)) return null;
        if (viewerEnforcement.Restricted || viewerEnforcement.Barred || publisherEnforcement.Restricted || publisherEnforcement.Barred) return null;
        if (viewer.Bot || publisher.Bot) return null;
        return new IntimateAudience(connectedInDating);
    }
}
