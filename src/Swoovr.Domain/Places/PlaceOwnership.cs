namespace Swoovr.Domain;

/// <summary>
/// D531 (issue 826, epic 820): a business that can own Swoovr places, the venue partner tenant. Its id is the tenant key the
/// venue partner model already uses: <see cref="RoleGrant.VenueId"/> on a VenuePartner grant, <see cref="Invitation.VenueId"/>
/// and <see cref="AccessSession.VenueIds"/>. It is a business record, not an identity: partner staff still sign in through
/// the Keycloak venues realm (email and password or an email link, never social sign-in, D31) and their membership is still
/// a VenuePartner role grant. Organisation onboarding, profiles and organisation-level roles (issues 42, 196, 206) extend this
/// record later; nothing here creates partner accounts.
/// </summary>
public sealed class VenueOrganisation
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>PlaceNames.Key(Name): one organisation per name (case and accents ignored), so staff don't create twins.</summary>
    public string NameKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The staff account that created it (Admin, from a place's ownership form).</summary>
    public Guid CreatedBy { get; set; }
}

/// <summary>
/// D531: Pending (requested, not verified; never sets ownership), Approved (verified; the place's one active owner),
/// Rejected (refused before approval), Revoked (ownership ended by staff, including by a transfer).
/// </summary>
public enum PlaceClaimStatus { Pending, Approved, Rejected, Revoked }

/// <summary>
/// D531: one organisation's claim to one place. Only an Approved claim makes the organisation the owner, and a place has at
/// most one (a partial unique index, <c>ix_place_claims_one_owner</c>, enforces it under concurrency). Claims are never made
/// automatically from a Google listing, an email address or domain, or a place import: staff approve them after checking
/// the business's evidence, and say how in <see cref="Reference"/>. Rows are kept as history (revoked and rejected included).
/// </summary>
public sealed class PlaceClaim
{
    public Guid Id { get; set; }
    public Guid PlaceId { get; set; }
    public Guid OrganisationId { get; set; }
    public PlaceClaimStatus Status { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    /// <summary>Who asked: a partner account (issue 827, later) or the Admin who assigned ownership directly.</summary>
    public Guid? RequestedBy { get; set; }
    /// <summary>When it was approved or rejected, and by which Admin.</summary>
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    /// <summary>How staff verified the business runs the place (for example a partner agreement or registration number). Required to approve.</summary>
    public string? Reference { get; set; }
    /// <summary>When an approved claim ended (revoked or transferred), by whom, and why (<see cref="PlaceOwnershipPolicy.EndReasons"/>).</summary>
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? EndedBy { get; set; }
    public string? EndReason { get; set; }
}

/// <summary>
/// D531: what a venue partner session may reach, built only from a validated venues-realm session (see
/// <see cref="ForSession"/>). Future partner portal endpoints (issue 827) pass this to the same place services staff use, so
/// tenant isolation is enforced in one place: an organisation outside <see cref="OrganisationIds"/> is never read or changed.
/// </summary>
public sealed record PlacePartnerScope(Guid AccountId, IReadOnlySet<Guid> OrganisationIds)
{
    public bool Covers(Guid organisationId) => organisationId != Guid.Empty && OrganisationIds.Contains(organisationId);

    /// <summary>
    /// The scope for one organisation, or null when <see cref="AccountAccessPolicy"/> refuses the session for it (wrong realm,
    /// social sign-in, stale, unverified, inactive, or not a member of that organisation). Staff roles never produce a scope.
    /// </summary>
    public static PlacePartnerScope? ForSession(AccessSession? session, Guid accountId, Guid organisationId, AccountAccessPolicy policy) =>
        policy.Allows(session, AccountRole.VenuePartner, organisationId) ? new PlacePartnerScope(accountId, new HashSet<Guid> { organisationId }) : null;
}

public static class PlaceOwnershipPolicy
{
    public const int OrganisationNameMax = 120, ReferenceMax = 120;
    /// <summary>The most organisations the Admin list returns; more are found by searching by name (PR 882 review).</summary>
    public const int OrganisationListLimit = 200;
    /// <summary>Why an approved claim ended: staff revoked it, or ownership moved to another organisation.</summary>
    public const string Revoked = "revoked", Transferred = "transferred";
    public static readonly IReadOnlyList<string> EndReasons = [Revoked, Transferred];

    public static string Wire(PlaceClaimStatus status) => status.ToString().ToLowerInvariant();

    /// <summary>Admin › Places ownership filter: claimed (an approved owner), unclaimed (none) or pending (a claim waits).</summary>
    public static bool ValidFilter(string? value) => value is null or "" or "claimed" or "unclaimed" or "pending";

    /// <summary>Why the organisation name can't be used, or null.</summary>
    public static string? NameProblem(string? name) =>
        SwoovrPlacePolicy.Clean(name) is not { } text || text.Length > OrganisationNameMax || text.Any(char.IsControl)
            ? $"Give the organisation's name, up to {OrganisationNameMax} characters." : null;

    /// <summary>Why the verification reference can't be used, or null. Approving needs one: ownership is never assumed.</summary>
    public static string? ReferenceProblem(string? reference) =>
        SwoovrPlacePolicy.Clean(reference) is not { } text || text.Length > ReferenceMax || text.Any(char.IsControl)
            ? $"Say how the business was verified (for example its partner agreement), up to {ReferenceMax} characters." : null;
}
