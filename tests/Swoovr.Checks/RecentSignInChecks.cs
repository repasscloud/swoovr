using Swoovr.Api.Accounts;
using Swoovr.Domain;

/// <summary>D481 (#691): the recent sign-in window by staff role, the strictest of the roles held, within the session evidence limit.</summary>
static class RecentSignInChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Recent sign-in check failed: " + what); checks++; }
        var maxAge = new SessionEvidenceOptions().MaxAge;
        TimeSpan W(params AccountRole[] roles) => RecentSignInPolicy.Window(roles, maxAge);
        var two = TimeSpan.FromHours(2); var four = TimeSpan.FromHours(4); var fifteen = TimeSpan.FromMinutes(15);

        // Each role (owner's values).
        Expect(W(AccountRole.Admin) == two, "Admin 2 hours");
        Expect(W(AccountRole.Legal) == two, "Legal 2 hours");
        Expect(W(AccountRole.TrustSafety) == two, "Trust & Safety 2 hours");
        Expect(W(AccountRole.Support) == four, "Support 4 hours");
        Expect(W(AccountRole.Business) == four, "another staff role 4 hours");
        Expect(W() == fifteen && W(AccountRole.Member) == fifteen && W(AccountRole.VenuePartner) == fifteen && W(AccountRole.Unknown) == fifteen,
            "no staff role keeps 15 minutes");
        // Several roles: the strictest wins, in any order.
        Expect(W(AccountRole.Support, AccountRole.Admin) == two && W(AccountRole.Admin, AccountRole.Support) == two, "Support + Admin is 2 hours");
        Expect(W(AccountRole.Support, AccountRole.TrustSafety) == two && W(AccountRole.Business, AccountRole.Legal) == two, "Support + T&S, Business + Legal are 2 hours");
        Expect(W(AccountRole.Member, AccountRole.Support) == four, "a member role doesn't shorten a staff window");
        // Bounded by the session evidence limit.
        Expect(maxAge == TimeSpan.FromHours(12) && W(AccountRole.Support) <= maxAge, "within the default 12-hour session evidence limit");
        Expect(RecentSignInPolicy.Window([AccountRole.Support], TimeSpan.FromHours(1)) == TimeSpan.FromHours(1)
            && RecentSignInPolicy.Window([AccountRole.Admin], TimeSpan.FromMinutes(90)) == TimeSpan.FromMinutes(90), "a shorter evidence limit caps the window");
        Expect(RecentSignInPolicy.Window([AccountRole.Admin], TimeSpan.FromHours(24)) == two, "a longer evidence limit never widens it");
        // D327 sensitive queues stay 15 minutes.
        Expect(RecentSignInPolicy.SensitiveQueue == fifteen, "sensitive helpdesk queues 15 minutes (D327)");

        // Boundaries through CurrentAccount (staff realm, roles from grants).
        var now = new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
        CurrentAccount Staff(DateTimeOffset at, bool root, params AccountRole[] roles)
        {
            var account = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Staff, Status = AccountStatus.Active, IsRootAdmin = root };
            var facts = new ValidatedSessionFacts(AccountRealm.Staff, "staff-subject", true, ["pwd", "otp"], null, at, null);
            return new(facts, new SessionEvidence(SignInMethod.EmailPassword, true, true), "staff@example.test", account,
                roles.Select(r => new RoleGrant { Id = Guid.NewGuid(), AccountId = account.Id, Role = r, GrantedAt = at }).ToList(), null, BetaAccess.NotRequired);
        }
        var second = TimeSpan.FromSeconds(1);
        Expect(Staff(now - two + second, false, AccountRole.Admin).RecentlyAuthenticated(now), "Admin just inside 2 hours");
        Expect(Staff(now - two, false, AccountRole.Admin).RecentlyAuthenticated(now), "Admin at exactly 2 hours");
        Expect(!Staff(now - two - second, false, AccountRole.Admin).RecentlyAuthenticated(now), "Admin just outside 2 hours");
        Expect(Staff(now - two - second, false, AccountRole.Support).RecentlyAuthenticated(now), "Support past 2 hours still recent");
        Expect(Staff(now - four + second, false, AccountRole.Support).RecentlyAuthenticated(now), "Support just inside 4 hours");
        Expect(!Staff(now - four - second, false, AccountRole.Support).RecentlyAuthenticated(now), "Support just outside 4 hours");
        Expect(!Staff(now - two - second, false, AccountRole.Support, AccountRole.TrustSafety).RecentlyAuthenticated(now), "Support + T&S uses 2 hours");
        Expect(!Staff(now - two - second, false, AccountRole.Legal).RecentlyAuthenticated(now), "Legal just outside 2 hours");
        Expect(!Staff(now - two - second, true).RecentlyAuthenticated(now) && Staff(now - two + second, true).RecentlyAuthenticated(now), "root admin 2 hours");
        Expect(!Staff(now - two - second, true, AccountRole.Support).RecentlyAuthenticated(now), "root admin with Support keeps 2 hours");
        Expect(Staff(now.AddSeconds(4), false, AccountRole.Support).RecentlyAuthenticated(now) && !Staff(now.AddSeconds(6), false, AccountRole.Support).RecentlyAuthenticated(now),
            "a sign-in time more than 5 seconds in the future is refused");
        Expect(Staff(now - TimeSpan.FromMinutes(14), false, AccountRole.Admin).RecentlyAuthenticatedWithin(now, RecentSignInPolicy.SensitiveQueue)
            && !Staff(now - TimeSpan.FromMinutes(16), false, AccountRole.Admin).RecentlyAuthenticatedWithin(now, RecentSignInPolicy.SensitiveQueue), "sensitive queues 15 minutes");
        Expect(!Staff(now - two - second, false, AccountRole.Admin).RecentlyAuthenticatedWithin(now, TimeSpan.FromHours(3)),
            "a wider requested window never relaxes the role window");
        var support = Staff(now - TimeSpan.FromMinutes(90), false, AccountRole.Support);
        Expect(support.RecentlyAuthenticated(now) && !(support with { SessionMaxAge = TimeSpan.FromHours(1) }).RecentlyAuthenticated(now),
            "the session evidence limit caps a Support window");
        // A member (members realm) with no staff role keeps 15 minutes, as before.
        var member = new CurrentAccount(new ValidatedSessionFacts(AccountRealm.Members, "member-subject", true, ["pwd", "otp"], null, now - TimeSpan.FromMinutes(16), null),
            new SessionEvidence(SignInMethod.EmailPassword, true, true), "member@example.test", new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Members }, [], null, BetaAccess.NotRequired);
        Expect(!member.RecentlyAuthenticated(now) && member.RecentSignInWindow == fifteen, "a member keeps 15 minutes");
        var smuggled = new CurrentAccount(member.Facts, member.Evidence, member.VerifiedEmail, member.Account,
            [new RoleGrant { Id = Guid.NewGuid(), Role = AccountRole.Support }], null, BetaAccess.NotRequired);
        Expect(smuggled.RecentSignInWindow == fifteen, "a staff grant outside the staff realm doesn't widen the window");
        Console.WriteLine($"PASS: Recent sign-in by role ({checks}): D481 Admin/Legal/T&S 2 h, Support 4 h, strictest of held roles, within session evidence max age; D327 queues 15 min; members 15 min.");
    }
}
