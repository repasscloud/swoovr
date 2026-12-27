using Swoovr.Domain;

/// <summary>#797 (D568; B070, B071): the AUD 100 limit, its conversion and who may approve.</summary>
static class RefundPolicyChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Refund policy check failed: " + what); checks++; }
        var now = DateTimeOffset.UtcNow;
        var customer = new BillingCustomer { Id = Guid.NewGuid(), AccountId = Guid.NewGuid(), ProviderCustomerId = "cus_a", CreatedAt = now };
        FinancialEntry Paid(Money amount, Settlement? settlement = null) => FinancialEntry.Payment(customer, null, amount, new(0, amount.Currency), new(0, amount.Currency), "in_a", now, now, settlement);

        Expect(!RefundPolicy.NeedsApproval(100_00, []), "exactly AUD 100 needs none");
        Expect(RefundPolicy.NeedsApproval(100_01, []), "a cent more does");
        Expect(!RefundPolicy.NeedsApproval(50_00, [30_00, 20_00]) && RefundPolicy.NeedsApproval(50_00, [30_00, 20_01]), "the others count");
        Expect(RefundPolicy.NeedsApproval(1, [-100_00]), "a ledger refund counts although it is negative");
        Expect(RefundPolicy.NeedsApproval(null, []) && RefundPolicy.NeedsApproval(1, [null]), "an unknown amount needs approval");

        Expect(RefundPolicy.ToAud(new(799, "AUD"), Paid(new(799, "AUD")), 2m) == (799, 1m, RefundRateSource.SameCurrency), "AUD is itself");
        var usd = Paid(new(4999, "USD"), new(new(7603, "AUD"), 1.521m));
        Expect(RefundPolicy.ToAud(new(4999, "USD"), usd, 0.6m) == (7604, 1.521m, RefundRateSource.Settlement), "the settlement rate comes first, rounded up");
        Expect(RefundPolicy.ToAud(new(6000, "USD"), Paid(new(6000, "USD")), 0.6m) is (100_00, _, RefundRateSource.Catalogue), "then the catalogue rate");
        Expect(RefundPolicy.ToAud(new(6001, "USD"), Paid(new(6001, "USD")), 0.6m).AudMinor == 100_02, "part of a cent counts as a whole one");
        Expect(RefundPolicy.ToAud(new(800, "JPY"), Paid(new(800, "JPY")), 100m).AudMinor == 8_00, "a currency without cents");
        Expect(RefundPolicy.ToAud(new(100, "USD"), Paid(new(100, "USD")), null) == (null, null, RefundRateSource.Unknown), "no rate, no amount");
        Expect(RefundPolicy.ToAud(new(100, "USD"), Paid(new(100, "USD"), new(new(90, "EUR"), 0.9m)), null).Source == RefundRateSource.Unknown, "a settlement in another currency is no AUD rate");

        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        Expect(RefundPolicy.Approves(b, false, a, true) == false && RefundPolicy.Approves(b, true, a, false) == false, "another person approves normally");
        Expect(RefundPolicy.Approves(a, false, a, false) is null, "never one's own, even when nobody else can");
        Expect(RefundPolicy.Approves(a, true, a, true) is null, "nor the owner while someone else can");
        Expect(RefundPolicy.Approves(a, true, a, false) == true, "only the owner, alone, as a recorded exception");
        foreach (var bad in new[] { null, "", " ", "12a", "-1", "1234567890123456789", "١٢" }) Expect(!RefundPolicy.ValidCase(bad), $"'{bad}' is no case number");
        Expect(RefundPolicy.ValidCase("120045"), "a case number");
        Expect(StaffAccessPolicy.Classify("POST", "/api/admin/billing/refund-requests/" + a + "/approve", 403) == ("billing", a.ToString(), "refused"), "a refused approval is logged");
        Expect(StaffAccessPolicy.Classify("GET", "/api/admin/billing/audit", 200) == ("billing", null, "query"), "reading the audit is logged");
        Console.WriteLine($"PASS: refund policy ({checks}): AUD 100 limit, conversion, approval by another person.");
    }
}
