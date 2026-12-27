namespace Swoovr.Domain;

/// <summary>
/// How recent a staff sign-in must be for a sensitive staff action (`403 stale-session` otherwise). D481 (owner,
/// 29 November 2026, #691) replaces the single 15-minute window: Admin (and the root admin), Legal and Trust &amp; Safety
/// 2 hours; Support and any other staff role 4 hours. An account holding several staff roles gets the shortest window
/// of them (DEFAULT), so a Support window never relaxes an Admin action. A caller without a staff role in the staff realm
/// (a member, for example disabling their own MFA) keeps the original 15 minutes. The window never exceeds the session
/// evidence limit (<see cref="SessionEvidenceOptions.MaxAge"/>, 12 hours by default). The sign-in itself must still be a
/// direct email/password or approved email-link sign-in (or staff SSO); that is <see cref="AccountAccessPolicy"/>'s job.
/// </summary>
public static class RecentSignInPolicy
{
    /// <summary>Admin, root admin, Legal and Trust &amp; Safety (D481, CONFIRMED); Billing, because it can move money (D567, DEFAULT).</summary>
    public static readonly TimeSpan Privileged = TimeSpan.FromHours(2);
    /// <summary>Support and any other staff-realm role (D481, CONFIRMED for Support; DEFAULT for Business).</summary>
    public static readonly TimeSpan Staff = TimeSpan.FromHours(4);
    /// <summary>No staff role: the original Keycloak-design window, unchanged by D481.</summary>
    public static readonly TimeSpan NonStaff = TimeSpan.FromMinutes(15);
    /// <summary>
    /// D327 (CONFIRMED, Q133 B): the restricted, legal, privacy and security helpdesk queues need a sign-in within
    /// 15 minutes. A separate confirmed decision, so D481 leaves it narrower than the role window.
    /// </summary>
    public static readonly TimeSpan SensitiveQueue = TimeSpan.FromMinutes(15);
    /// <summary>Clock skew allowed for a sign-in time slightly in the future (as <see cref="SessionEvidencePolicy"/>).</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromSeconds(5);

    /// <summary>The window for one role, or null when the role isn't a staff role.</summary>
    public static TimeSpan? RoleWindow(AccountRole role) => role switch
    {
        AccountRole.Admin or AccountRole.Legal or AccountRole.TrustSafety or AccountRole.Billing => Privileged,
        AccountRole.Support or AccountRole.Business => Staff,
        _ => null,
    };

    /// <summary>The shortest window of the staff roles held, capped at <paramref name="maxAge"/>; 15 minutes without one.</summary>
    public static TimeSpan Window(IEnumerable<AccountRole> roles, TimeSpan maxAge)
    {
        TimeSpan? shortest = null;
        foreach (var role in roles)
            if (RoleWindow(role) is { } window && (shortest is null || window < shortest))
                shortest = window;
        var result = shortest ?? NonStaff;
        return maxAge > TimeSpan.Zero && maxAge < result ? maxAge : result;
    }

    /// <summary>True when the sign-in was at most <paramref name="window"/> ago (and not more than the skew in the future).</summary>
    public static bool Recent(DateTimeOffset authenticatedAt, DateTimeOffset now, TimeSpan window) =>
        now - authenticatedAt is var age && age >= -Skew && age <= window;
}
