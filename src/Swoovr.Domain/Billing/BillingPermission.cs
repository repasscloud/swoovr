namespace Swoovr.Domain;

/// <summary>
/// Issue 797 (D567; B068): what a Billing staff member may do. The Billing role alone only reads. Each of these is given on
/// its own, is kept on the role grant and so ends with it, and comes from no other role: not Support, Trust &amp; Safety or Admin.
/// </summary>
[Flags]
public enum BillingPermission
{
    None = 0,
    Subscriptions = 1,
    /// <summary>Ask for a refund.</summary>
    Refunds = 2,
    /// <summary>Approve another person's refund (B070).</summary>
    ApproveRefunds = 4,
    Discounts = 8,
    /// <summary>Prepare prices; it publishes nothing.</summary>
    Pricing = 16,
    PublishPrices = 32,
    Disputes = 64,
    Export = 128,
}

public static class BillingAccess
{
    /// <summary>The names used by the API, in the order Admin shows them.</summary>
    public static readonly IReadOnlyList<(string Name, BillingPermission Permission)> Names =
    [
        ("subscriptions", BillingPermission.Subscriptions), ("refunds", BillingPermission.Refunds), ("approveRefunds", BillingPermission.ApproveRefunds),
        ("discounts", BillingPermission.Discounts), ("pricing", BillingPermission.Pricing), ("publishPrices", BillingPermission.PublishPrices),
        ("disputes", BillingPermission.Disputes), ("export", BillingPermission.Export),
    ];

    /// <summary>Exact names only: no numbers, no combined values, no repeats. Null when any is wrong.</summary>
    public static BillingPermission? Parse(IReadOnlyCollection<string>? names)
    {
        if (names is null) return null;
        var result = BillingPermission.None;
        foreach (var name in names)
        {
            var found = Names.FirstOrDefault(n => n.Name == name).Permission;
            if (found == BillingPermission.None || result.HasFlag(found)) return null;
            result |= found;
        }
        return result;
    }

    public static IReadOnlyList<string> Wire(BillingPermission permissions) => Names.Where(n => permissions.HasFlag(n.Permission)).Select(n => n.Name).ToArray();
}
