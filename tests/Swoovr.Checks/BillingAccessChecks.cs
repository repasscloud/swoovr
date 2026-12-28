extern alias AdminHost;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>#797 (D567; B068, B117, B136): Billing gives nothing else, nothing else gives Billing, and the role alone only reads.</summary>
static class BillingAccessChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Billing access check failed: " + what); checks++; }
        var now = DateTimeOffset.UtcNow;
        CurrentAccount Staff(BillingPermission? permissions, bool mfa, bool fresh, AccountStatus status, params AccountRole[] roles)
        {
            var account = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Staff, Status = status };
            return new(new ValidatedSessionFacts(AccountRealm.Staff, "fictional-billing", true, ["otp"], "repasscloud-entra", now, null),
                new SessionEvidence(SignInMethod.CorporateSso, mfa, fresh), "billing@example.test", account,
                roles.Select(r => new RoleGrant { Id = Guid.NewGuid(), AccountId = account.Id, Role = r, BillingPermissions = r == AccountRole.Billing ? permissions : null }).ToList(), null, BetaAccess.NotRequired);
        }
        var all = BillingAccess.Names.Aggregate(BillingPermission.None, (sum, n) => sum | n.Permission);
        Expect(Enum.GetValues<BillingPermission>().Where(p => p != BillingPermission.None).All(p => BillingAccess.Names.Count(n => n.Permission == p) == 1), "every permission has one name");

        var full = Staff(all, true, true, AccountStatus.Active, AccountRole.Billing);
        Expect(full.AllowsBilling(all) && full.AllowsBilling(BillingPermission.None), "a full Billing grant");
        foreach (var area in Enum.GetValues<AccountRole>().Where(r => r != AccountRole.Billing)) Expect(!full.Allows(area), $"Billing doesn't include {area}");
        Expect(full.StaffRole == AccountRole.Unknown && TicketingPolicy.EffectiveRoles([AccountRole.Billing], false).Count == 0, "Billing is no moderator or helpdesk agent");
        foreach (var other in new[] { AccountRole.Admin, AccountRole.Support, AccountRole.TrustSafety, AccountRole.Legal, AccountRole.Business })
            Expect(!Staff(null, true, true, AccountStatus.Active, other).AllowsBilling(BillingPermission.None), $"{other} doesn't include Billing");
        Expect(!Staff(null, true, true, AccountStatus.Active, AccountRole.Admin, AccountRole.Support, AccountRole.TrustSafety, AccountRole.Legal, AccountRole.Business).AllowsBilling(BillingPermission.None), "every other role together doesn't");

        foreach (var permissions in new BillingPermission?[] { null, BillingPermission.None })
        {
            var reader = Staff(permissions, true, true, AccountStatus.Active, AccountRole.Billing);
            Expect(reader.AllowsBilling(BillingPermission.None) && BillingAccess.Names.All(n => !reader.AllowsBilling(n.Permission)), "the role alone only reads");
        }
        foreach (var (name, permission) in BillingAccess.Names)
        {
            var one = Staff(permission, true, true, AccountStatus.Active, AccountRole.Billing);
            Expect(BillingAccess.Names.All(n => one.AllowsBilling(n.Permission) == (n.Permission == permission)), $"{name} gives only itself");
        }
        Expect(!Staff(BillingPermission.Refunds, true, true, AccountStatus.Active, AccountRole.Billing).AllowsBilling(BillingPermission.Refunds | BillingPermission.ApproveRefunds), "every permission asked for is needed");
        Expect(!Staff(all, false, true, AccountStatus.Active, AccountRole.Billing).AllowsBilling(BillingPermission.None), "no MFA");
        Expect(!Staff(all, true, false, AccountStatus.Active, AccountRole.Billing).AllowsBilling(BillingPermission.None), "an old session");
        foreach (var status in new[] { AccountStatus.Locked, AccountStatus.Suspended, AccountStatus.Deleted }) Expect(!Staff(all, true, true, status, AccountRole.Billing).AllowsBilling(BillingPermission.None), $"{status} account");
        var member = full with { Facts = full.Facts with { Realm = AccountRealm.Members } };
        Expect(!member.AllowsBilling(BillingPermission.None), "a Billing grant outside the staff realm gives nothing");

        Expect(BillingAccess.Parse([]) == BillingPermission.None && BillingAccess.Parse(BillingAccess.Wire(all).ToList()) == all, "names round-trip");
        foreach (var bad in new[] { "Refunds", "1", "255", "none", "", "refunds,export", "admin", " refunds" }) Expect(BillingAccess.Parse([bad]) is null, $"'{bad}' is refused");
        Expect(BillingAccess.Parse(["refunds", "refunds"]) is null && BillingAccess.Parse(null) is null, "repeats and nothing at all are refused");
        Expect(AdminHost::Swoovr.Admin.StaffRoleText.BillingPermissions.SequenceEqual(BillingAccess.Names.Select(n => n.Name))
            && BillingAccess.Names.All(n => AdminHost::Swoovr.Admin.StaffRoleText.BillingPermission(n.Name) != n.Name), "Admin offers every permission, in words");

        var target = new Account { Id = Guid.NewGuid(), Realm = AccountRealm.Staff, Status = AccountStatus.Active };
        bool Manage(bool root, AccountRole[] existing, AccountRole[] desired) => StaffManagementPolicy.CanManage(Guid.NewGuid(), root, target, existing, desired);
        Expect(!Manage(false, [], [AccountRole.Billing]) && !Manage(false, [AccountRole.Billing], []) && !Manage(false, [AccountRole.Billing], [AccountRole.Billing]), "only the root admin gives, removes or edits Billing");
        Expect(Manage(true, [], [AccountRole.Billing]) && Manage(true, [AccountRole.Billing], []), "the root admin can");
        Expect(!StaffManagementPolicy.CanManage(target.Id, true, target, [], [AccountRole.Billing]), "never to oneself");
        Expect(StaffAccountEndpoints.Roles(["support", "trustSafety", "admin", "legal", "business", "billing"], out _), "all six roles can be held");
        // D578: the Entra group gives the role and never a permission; leaving the group takes both away.
        var fromEntra = EntraRoleSync.Compute([], EntraRoleSync.Parse(["Billing"]));
        Expect(fromEntra.Add.SequenceEqual([AccountRole.Billing]) && EntraRoleSync.Parse(["billing", "Billing:requestRefunds", "Refunds"]).Count == 0, "Microsoft Entra gives Billing by its exact name, and no permission");
        var widened = new RoleGrant { Id = Guid.NewGuid(), Role = AccountRole.Billing, Source = RoleGrant.EntraSource, BillingPermissions = BillingPermission.Refunds };
        Expect(!EntraRoleSync.Compute([widened], EntraRoleSync.Parse(["Billing"])).Changes, "the root admin's permissions stay at the next sign-in");
        Expect(EntraRoleSync.Compute([widened], EntraRoleSync.Parse([])).Remove.SequenceEqual([widened]), "leaving the group removes the role with its permissions");
        Expect(InvitationPolicy.RealmFor(AccountRole.Billing) == AccountRealm.Staff, "Billing is a staff role");
        Expect(RecentSignInPolicy.RoleWindow(AccountRole.Billing) == TimeSpan.FromHours(2), "recent sign-in within 2 hours");

        StaffWorkspace Workspace(bool business, bool billing, bool members, bool admin, bool legal) => new(business, members, admin, legal, false, Billing: billing);
        Expect(Workspace(false, true, false, false, false).HomeOnly && Workspace(true, false, false, false, false).HomeOnly && Workspace(true, true, false, false, false).HomeOnly, "Billing alone opens no other Admin page");
        Expect(!Workspace(false, true, true, false, false).HomeOnly && !Workspace(false, true, false, false, true).HomeOnly && !Workspace(false, false, true, true, false).HomeOnly, "other roles keep their pages");
        Console.WriteLine($"PASS: Billing access ({checks}): role isolation both ways, separate permissions, MFA and session evidence, root-only grants.");
    }
}
