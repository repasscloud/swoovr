using Swoovr.Domain;

/// <summary>Issue 790 (D565; B091, B095): billing commands are stable, checked and carry ids and amounts only. Pure rules.</summary>
static class BillingCommandChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string what, bool condition) { if (!condition) throw new Exception($"Billing commands: {what}"); count++; }
        void Refused(string what, Action act) { try { act(); } catch (ArgumentException) { count++; return; } throw new Exception($"Billing commands: {what} was accepted"); }
        var account = Guid.Parse("11111111-2222-3333-4444-555555555555");
        foreach (var command in new BillingCommand[] { new CreateCustomer(account), new SetRenewal("sub_1", false), new EndSubscription("sub_1"), new RefundPayment("ch_1", 799, "AUD", true), new RefundPayment("ch_1", 100, "AUD", false) })
        {
            var read = BillingCommand.Read(command.Kind, command.Payload());
            Check($"{command.Kind} reads back the same", read == command && read.Fingerprint() == command.Fingerprint());
            Check($"{command.Kind} fits its column", command.Payload().Length <= BillingOperation.PayloadMax && command.Kind.Length <= 32 && command.Fingerprint().Length == 64);
        }
        Check("another amount is another request", new RefundPayment("ch_1", 799, "AUD", true).Fingerprint() != new RefundPayment("ch_1", 798, "AUD", true).Fingerprint());
        Check("turning renewal on isn't turning it off", new SetRenewal("sub_1", true).Fingerprint() != new SetRenewal("sub_1", false).Fingerprint());
        Check("ending isn't stopping renewal", new EndSubscription("sub_1").Fingerprint() != new SetRenewal("sub_1", false).Fingerprint());
        Check("a partial refund needs more than a full one", new RefundPayment("ch_1", 1, "AUD", false).Needs.HasFlag(BillingCapabilities.PartialRefunds) && new RefundPayment("ch_1", 1, "AUD", true).Needs == BillingCapabilities.Refunds);
        Refused("a refund of nothing", () => _ = new RefundPayment("ch_1", 0, "AUD", true));
        Refused("a negative refund", () => _ = new RefundPayment("ch_1", -1, "AUD", true));
        Refused("a refund in an unknown currency", () => _ = new RefundPayment("ch_1", 1, "XXX", true));
        Refused("a subscription without an id", () => _ = new EndSubscription(" "));
        Refused("a payment without an id", () => _ = new RefundPayment("", 1, "AUD", true));
        var id = Guid.NewGuid();
        Check("an operation always has the same key", new BillingOperation { Id = id }.Key == new BillingOperation { Id = id, Attempts = 5 }.Key);
        Console.WriteLine($"PASS: {count} billing command cases (D565).");
    }
}
