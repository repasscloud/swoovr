extern alias AdminHost;
using Swoovr.Domain;
using PlaceAdminText = AdminHost::Swoovr.Admin.PlaceAdminText;

// D531 (issue 826): ownership rules without a database. The partner scope is built only from a venues-realm session that
// AccountAccessPolicy allows for that organisation (no social sign-in, no staff session, no other tenant), names and
// verification references are checked, and Admin's ownership wording. Fictional ids only.
static class PlaceOwnershipChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Place ownership: " + label); count++; }

        var (mine, theirs, account) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var policy = new AccountAccessPolicy();
        AccessSession Venue(SignInMethod method = SignInMethod.EmailPassword, bool fresh = true, bool verified = true, AccountRealm realm = AccountRealm.Venues,
            AccountRole role = AccountRole.VenuePartner) => new(role, realm, method, false, verified, fresh, true, false, new HashSet<Guid> { mine });
        Check(PlacePartnerScope.ForSession(Venue(), account, mine, policy) is { } scope && scope.Covers(mine) && !scope.Covers(theirs) && scope.AccountId == account, "a partner's own organisation");
        Check(PlacePartnerScope.ForSession(Venue(SignInMethod.EmailLink), account, mine, policy) is not null, "an email link session is a direct sign-in");
        Check(PlacePartnerScope.ForSession(Venue(), account, theirs, policy) is null, "another tenant's organisation is refused");
        Check(PlacePartnerScope.ForSession(Venue(SignInMethod.Google), account, mine, policy) is null && PlacePartnerScope.ForSession(Venue(SignInMethod.Apple), account, mine, policy) is null,
            "never with social sign-in");
        Check(PlacePartnerScope.ForSession(Venue(fresh: false), account, mine, policy) is null, "needs a fresh session");
        Check(PlacePartnerScope.ForSession(Venue(verified: false), account, mine, policy) is null, "needs a verified email");
        Check(PlacePartnerScope.ForSession(Venue(realm: AccountRealm.Members), account, mine, policy) is null, "never from the members realm");
        Check(PlacePartnerScope.ForSession(Venue(SignInMethod.CorporateSso, realm: AccountRealm.Staff, role: AccountRole.Admin), account, mine, policy) is null, "staff sessions never get a partner scope");
        Check(PlacePartnerScope.ForSession(null, account, mine, policy) is null && PlacePartnerScope.ForSession(Venue(), account, Guid.Empty, policy) is null, "no session or no organisation");
        Check(!new PlacePartnerScope(account, new HashSet<Guid> { Guid.Empty }).Covers(Guid.Empty), "the empty id is never covered");

        Check(PlaceOwnershipPolicy.ReferenceProblem(null) is not null && PlaceOwnershipPolicy.ReferenceProblem("  ") is not null, "a reference is required");
        Check(PlaceOwnershipPolicy.ReferenceProblem(new string('x', PlaceOwnershipPolicy.ReferenceMax + 1)) is not null && PlaceOwnershipPolicy.ReferenceProblem("PA-\u00071") is not null,
            "a reference is short, without control characters");
        Check(PlaceOwnershipPolicy.ReferenceProblem("Partner agreement PA-0042") is null, "a usable reference");
        Check(PlaceOwnershipPolicy.NameProblem("") is not null && PlaceOwnershipPolicy.NameProblem("Fictional\u0007Group") is not null && PlaceOwnershipPolicy.NameProblem("Fictional Group") is null, "organisation names");
        Check(new[] { "", null, "claimed", "unclaimed", "pending" }.All(PlaceOwnershipPolicy.ValidFilter) && !PlaceOwnershipPolicy.ValidFilter("owned"), "ownership filter values");
        Check(PlaceOwnershipPolicy.Wire(PlaceClaimStatus.Approved) == "approved" && PlaceOwnershipPolicy.Wire(PlaceClaimStatus.Revoked) == "revoked", "claim wire values");

        Check(PlaceAdminText.ClaimLabel("revoked", "transferred") == "Ended (transferred)" && PlaceAdminText.ClaimLabel("revoked", "revoked") == "Ended (revoked)"
            && PlaceAdminText.ClaimLabel("pending") == "Waiting for review", "claim labels");
        Check(PlaceAdminText.Ownerships.Select(o => o.Value).SequenceEqual(["", "claimed", "unclaimed", "pending"]), "the Ownership filter offers every value the API takes");
        Check(PlaceAdminText.OwnershipRefusal(409, "owner-changed") is { } changed && changed.Contains("meanwhile") && PlaceAdminText.OwnershipRefusal(403, null) is null, "refusal wording");
        Check(PlaceAdminText.When(new DateTimeOffset(2026, 12, 3, 9, 5, 0, TimeSpan.FromHours(10.5))) == "2 Dec 2026, 22:35 UTC", "timestamps in UTC");

        Check(PlaceAdminText.OrganisationLimit == PlaceOwnershipPolicy.OrganisationListLimit, "Admin knows when the organisations list is capped");
        Console.WriteLine($"PASS: {count} place ownership checks (D531).");
    }
}
