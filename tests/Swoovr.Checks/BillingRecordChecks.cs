using System.Text.Json;
using Swoovr.Domain;

/// <summary>Issue 790 (D564; B093, B109): money in whole minor units and the ledger's entry rules. Pure rules.</summary>
static class BillingRecordChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string what, bool condition) { if (!condition) throw new Exception($"Billing records: {what}"); count++; }
        void Refused(string what, Action act)
        {
            try { act(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException) { count++; return; }
            throw new Exception($"Billing records: {what} was accepted");
        }
        Money Aud(long minor) => new(minor, "AUD");

        // Money.
        Check("a decimal price becomes minor units", Money.From(7.99m, "AUD") == Aud(799));
        Check("a zero-decimal currency has no cents", Money.From(1200m, "JPY").Minor == 1200 && new Money(1200, "JPY").Amount == 1200m);
        Check("ISK is stored with two decimals", Money.From(700m, "ISK").Minor == 70000);
        Check("minor units read back as a price", Aud(799).Amount == 7.99m);
        Refused("a fraction of a cent", () => Money.From(7.995m, "AUD"));
        Refused("a fraction of a yen", () => Money.From(1200.5m, "JPY"));
        Refused("a fraction of a krona", () => Money.From(700.5m, "ISK"));
        Refused("ISK minor units that aren't whole kronur", () => _ = new Money(70050, "ISK"));
        Refused("an unknown currency", () => _ = new Money(100, "XXX"));
        Refused("a lower-case currency", () => _ = new Money(100, "aud"));
        Check("adding and subtracting", Aud(799) + Aud(1) == Aud(800) && Aud(799) - Aud(800) == Aud(-1) && -Aud(5) == Aud(-5));
        Refused("adding two currencies", () => _ = Aud(1) + new Money(1, "NZD"));
        Refused("subtracting two currencies", () => _ = Aud(1) - new Money(1, "NZD"));
        Refused("an overflow", () => _ = Aud(long.MaxValue) + Aud(1));
        Refused("a value with no currency", () => _ = default(Money) + default(Money));
        Check("a calculation rounds to the minor unit, as told", Aud(799).Multiply(0.5m, MidpointRounding.ToNegativeInfinity) == Aud(399) && Aud(799).Multiply(0.5m, MidpointRounding.ToPositiveInfinity) == Aud(400));
        Check("an ISK calculation rounds to whole kronur", new Money(70100, "ISK").Multiply(0.5m, MidpointRounding.ToNegativeInfinity) == new Money(35000, "ISK"));

        // The price catalogue and the code agree on every currency.
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Swoovr.sln"))) root = Path.GetDirectoryName(root) ?? throw new Exception("Repository root not found");
        using var catalogue = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "docs/product/pricing/swoovr-pricing-all-currencies.json")));
        var currencies = catalogue.RootElement.GetProperty("currencies").EnumerateObject().ToList();
        Check("45 catalogue currencies", currencies.Count == 45);
        foreach (var item in currencies)
        {
            Check($"{item.Name} factor", BillingCurrencies.Factor(item.Name) == item.Value.GetProperty("stripeMinorUnitFactor").GetInt32());
            foreach (var amount in item.Value.GetProperty("stripeAmounts").EnumerateObject())
                Check($"{item.Name} {amount.Name}", Money.From(item.Value.GetProperty(amount.Name).GetDecimal(), item.Name).Minor == amount.Value.GetInt64());
        }

        // Ledger entries.
        var at = new DateTimeOffset(2027, 1, 5, 9, 0, 0, TimeSpan.Zero);
        var customer = new BillingCustomer { Id = Guid.NewGuid(), AccountId = Guid.NewGuid(), ProviderCustomerId = "cus_fictional" };
        FinancialEntry Pay(long amount = 799, long tax = 73, long discount = 0, string reference = "in_1") => FinancialEntry.Payment(customer, null, Aud(amount), Aud(tax), Aud(discount), reference, at, at);
        FinancialEntry Link(FinancialEntryKind kind, FinancialEntry original, Money amount, long tax = 0) => FinancialEntry.Linked(kind, original, amount, new Money(tax, amount.Currency), "re_1", at, at);
        var paid = Pay();
        Check("a payment stands alone", paid is { Kind: FinancialEntryKind.Payment, OriginalEntryId: null, AmountMinor: 799, TaxMinor: 73, Currency: "AUD" } && paid.AccountId == customer.AccountId);
        Refused("a payment of nothing", () => Pay(0, 0));
        Refused("a negative payment", () => Pay(-799, 0));
        Refused("more tax than payment", () => Pay(799, 800));
        Refused("negative tax on a payment", () => Pay(799, -1));
        Refused("a negative discount", () => Pay(discount: -1));
        Refused("tax in another currency", () => FinancialEntry.Payment(customer, null, Aud(799), new Money(73, "NZD"), Aud(0), "in_1", at, at));
        Refused("an entry without a provider reference", () => Pay(reference: " "));
        var refund = Link(FinancialEntryKind.Refund, paid, Aud(-799), -73);
        Check("a refund is a new entry linked to its payment", refund.OriginalEntryId == paid.Id && refund.CustomerId == paid.CustomerId && refund.AmountMinor == -799 && refund.TaxMinor == -73);
        Refused("a refund that adds money", () => Link(FinancialEntryKind.Refund, paid, Aud(100)));
        Refused("a refund in another currency", () => Link(FinancialEntryKind.Refund, paid, new Money(-100, "NZD")));
        Refused("a refund of a refund", () => Link(FinancialEntryKind.Refund, refund, Aud(-1)));
        Refused("a refund larger than its payment", () => Link(FinancialEntryKind.Refund, paid, Aud(-800)));
        Refused("refund tax of the wrong sign", () => Link(FinancialEntryKind.Refund, paid, Aud(-799), 73));
        Refused("a payment made as a linked entry", () => Link(FinancialEntryKind.Payment, paid, Aud(799)));
        Check("a fee may be in the settlement currency", Link(FinancialEntryKind.Fee, paid, new Money(-30, "USD")).Currency == "USD");
        var dispute = Link(FinancialEntryKind.Dispute, paid, Aud(-799));
        Check("a won dispute gives the money back", Link(FinancialEntryKind.DisputeReversal, dispute, Aud(799)).OriginalEntryId == dispute.Id);
        Refused("a reversal of something that isn't a dispute", () => Link(FinancialEntryKind.DisputeReversal, paid, Aud(799)));
        Check("a correction may go either way, on any entry", Link(FinancialEntryKind.Correction, refund, Aud(5)).AmountMinor == 5 && Link(FinancialEntryKind.Correction, paid, Aud(-5)).AmountMinor == -5);
        Refused("a correction of nothing", () => Link(FinancialEntryKind.Correction, paid, Aud(0)));
        Refused("a settlement without a real rate", () => FinancialEntry.Payment(customer, null, new Money(500, "USD"), new Money(0, "USD"), new Money(0, "USD"), "in_2", at, at, new Settlement(Aud(770), 0m)));
        Refused("another customer's subscription", () => FinancialEntry.Payment(customer, new BillingSubscription { Id = Guid.NewGuid(), CustomerId = Guid.NewGuid() }, Aud(799), Aud(0), Aud(0), "in_3", at, at));
        Console.WriteLine($"PASS: {count} billing record cases (D564).");
    }
}
