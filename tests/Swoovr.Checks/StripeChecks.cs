using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Stripe;
using Swoovr.Api.Billing;
using Swoovr.Domain;
using Swoovr.Infrastructure.Billing;

/// <summary>D570 (#792; B094, B095, B109, B112, B113): settings, prices, what is sent to Stripe, and how its answers are read. Offline: made-up answers only.</summary>
static class StripeChecks
{
    private sealed class Answers(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(string Method, string Path, string Body, string? Key)> Sent { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Sent.Add((request.Method.Method, Uri.UnescapeDataString(request.RequestUri!.PathAndQuery), Uri.UnescapeDataString(body), request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
            var (status, json) = answer(request, body);
            return new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    public static async Task Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Stripe check failed: " + what); checks++; }
        static bool Throws<T>(Action act) where T : Exception { try { act(); return false; } catch (T) { return true; } }

        // Settings.
        Expect(StripeSettings.Read("rk_test_x", "pk_test_x", "whsec_x").Environment == BillingEnvironment.Test, "a test key is the test side");
        foreach (var bad in new[] { null, "", " ", "rk_live_x", "sk_live_x", "pk_test_x", "rk_test_", "x" }) Expect(Throws<InvalidOperationException>(() => StripeSettings.Read(bad, null, null)), $"secret key '{bad}' is refused");
        Expect(Throws<InvalidOperationException>(() => StripeSettings.Read("rk_test_x", "pk_live_x", null)) && Throws<InvalidOperationException>(() => StripeSettings.Read("rk_test_x", null, "x")), "a live publishable key or a wrong webhook secret is refused");
        Expect(!StripeSettings.Read("rk_test_hidden", null, null).ToString()!.Contains("hidden"), "printing the settings shows no key");
        ServiceProvider Host(params (string, string)[] values)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Item1, v => (string?)v.Item2)).Build();
            return new ServiceCollection().AddSwoovrBilling(configuration).BuildServiceProvider();
        }
        Expect(Host(("Billing:Stripe:SecretKey", "rk_test_x")).GetService<IBillingProvider>() is null, "keys alone switch nothing on");
        Expect(Host(("Billing:Enabled", "true"), ("Billing:Stripe:SecretKey", "rk_test_x")).GetService<IBillingProvider>() is StripeBillingProvider { Environment: BillingEnvironment.Test }, "switched on with a test key");
        Expect(Throws<InvalidOperationException>(() => Host(("Billing:Enabled", "true"))) && Throws<InvalidOperationException>(() => Host(("Billing:Enabled", "true"), ("Billing:Stripe:SecretKey", "sk_live_x")))
            && Throws<InvalidOperationException>(() => Host(("Billing:Enabled", "true"), ("Billing:Provider", "fake"), ("Billing:Stripe:SecretKey", "rk_test_x"))), "no key, a live key or another provider stops the host");

        // Prices: equal to the approved catalogue, each with its own key.
        var root = Directory.GetCurrentDirectory();
        while (!System.IO.File.Exists(Path.Combine(root, "Swoovr.Local.sln"))) root = Path.GetDirectoryName(root)!;
        var aud = JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(root, "docs/product/pricing/swoovr-pricing-all-currencies.json"))).RootElement.GetProperty("currencies").GetProperty("AUD").GetProperty("stripeAmounts");
        foreach (var plan in PlanPrices.All)
            Expect(plan.Price == new Money(aud.GetProperty(plan.Tier.ToString().ToLowerInvariant() + (plan.Interval == BillingInterval.Year ? "Yearly" : "Monthly")).GetInt64(), "AUD"), plan.Key + " is the approved price");
        Expect(PlanPrices.All.Count == 4 && PlanPrices.All.Select(p => p.Key).Distinct().Count() == 4 && PlanPrices.Find(Swoovr.Domain.PlanTier.Free, BillingInterval.Month) is null, "four prices, none for Free");
        Expect(PlanPrices.Find(Swoovr.Domain.PlanTier.Plus, BillingInterval.Year)!.Key == "swoovr_plus_yearly_aud_v1", "the key is stable");

        // What is sent.
        (StripeBillingProvider Provider, Answers Http) Stripe(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer)
        {
            var http = new Answers(answer);
            return (new(StripeSettings.Read("rk_test_x", null, null).Client(new HttpClient(http)), BillingEnvironment.Test), http);
        }
        var account = Guid.NewGuid();
        var (provider, sent) = Stripe((r, _) => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath switch
        {
            "/v1/customers" => """{"id":"cus_1","object":"customer"}""",
            "/v1/refunds" => """{"id":"re_1","object":"refund"}""",
            _ => """{"id":"sub_1","object":"subscription","status":"active","cancel_at_period_end":true}""",
        }));
        Expect(await provider.ExecuteAsync(new CreateCustomer(account), "swoovr-k1", default) == "cus_1", "a customer is made");
        Expect(sent.Sent[0] is { Method: "POST", Path: "/v1/customers", Key: "swoovr-k1" } c && c.Body.Split('&').Order().SequenceEqual(new[] { $"metadata[swoovr_account]={account}", "metadata[swoovr_operation]=swoovr-k1" }.Order()), "with the account id and nothing else");
        await provider.ExecuteAsync(new SetRenewal("sub_1", false), "swoovr-k2", default);
        Expect(sent.Sent[1] is { Method: "POST", Path: "/v1/subscriptions/sub_1", Body: "cancel_at_period_end=true", Key: "swoovr-k2" }, "turning renewal off");
        await provider.ExecuteAsync(new EndSubscription("sub_1"), "swoovr-k3", default);
        Expect(sent.Sent[2] is { Method: "DELETE", Key: "swoovr-k3" } e && e.Path.StartsWith("/v1/subscriptions/sub_1") && (e.Path + e.Body).Contains("prorate=false", StringComparison.OrdinalIgnoreCase), "ending refunds nothing");
        await provider.ExecuteAsync(new RefundPayment("pi_1", 7_99, "AUD", true), "swoovr-k4", default);
        Expect(sent.Sent[3] is { Path: "/v1/refunds", Key: "swoovr-k4" } f && f.Body.Contains("payment_intent=pi_1") && f.Body.Contains("amount=799") && f.Body.Contains("metadata[swoovr_operation]=swoovr-k4"), "a refund names its payment, amount and operation");

        // How failures are read: only a clear refusal is final.
        async Task<string> Outcome(HttpStatusCode status, string error)
        {
            try { await Stripe((_, _) => (status, error)).Provider.ExecuteAsync(new RefundPayment("pi_1", 1, "AUD", false), "swoovr-k", default); return "ok"; }
            catch (BillingRefusedException refused) { return "refused:" + refused.Code; }
            catch (StripeException) { return "unclear"; }
        }
        string Error(string type, string? code = null) => JsonSerializer.Serialize(new { error = new { type, code, message = "secret words" } });
        Expect(await Outcome(HttpStatusCode.BadRequest, Error("invalid_request_error", "charge_already_refunded")) == "refused:charge_already_refunded", "a clear refusal, by its code");
        Expect(await Outcome(HttpStatusCode.PaymentRequired, Error("card_error")) == "refused:card_error" && await Outcome(HttpStatusCode.NotFound, Error("invalid_request_error", "resource_missing")) == "refused:resource_missing", "a card error or a missing object");
        foreach (var (status, error) in new[] { (HttpStatusCode.Unauthorized, Error("invalid_request_error")), (HttpStatusCode.Forbidden, Error("invalid_request_error")), (HttpStatusCode.Conflict, Error("idempotency_error")), (HttpStatusCode.BadRequest, Error("idempotency_error")),
            (HttpStatusCode.TooManyRequests, Error("invalid_request_error", "rate_limit")), (HttpStatusCode.InternalServerError, Error("api_error")), (HttpStatusCode.BadGateway, "<html>") })
            Expect(await Outcome(status, error) == "unclear", $"{(int)status} stays unclear");

        // Looking an earlier command up.
        Expect(await Stripe((_, _) => (HttpStatusCode.OK, """{"object":"search_result","data":[]}""")).Provider.FindAsync(new CreateCustomer(account), "k", default) == new ProviderFinding(ProviderAnswer.NeverHappened), "no such customer");
        Expect(await Stripe((_, _) => (HttpStatusCode.OK, """{"object":"search_result","data":[{"id":"cus_9","object":"customer"}]}""")).Provider.FindAsync(new CreateCustomer(account), "k", default) == new ProviderFinding(ProviderAnswer.Done, "cus_9"), "a customer found by its operation");
        const string refunds = """{"object":"list","has_more":false,"data":[{"id":"re_other","object":"refund","metadata":{}},{"id":"re_mine","object":"refund","metadata":{"swoovr_operation":"k"}}]}""";
        Expect((await Stripe((_, _) => (HttpStatusCode.OK, refunds)).Provider.FindAsync(new RefundPayment("pi_1", 1, "AUD", false), "k", default)).Reference == "re_mine"
            && (await Stripe((_, _) => (HttpStatusCode.OK, refunds)).Provider.FindAsync(new RefundPayment("pi_1", 1, "AUD", false), "z", default)).Answer == ProviderAnswer.NeverHappened, "a refund is found by its own operation only");
        string Sub(string status, bool ending) => JsonSerializer.Serialize(new { id = "sub_1", @object = "subscription", customer = "cus_1", status, cancel_at_period_end = ending, items = new { @object = "list", data = new[] { new { id = "si_1", @object = "subscription_item", current_period_end = 1800000000 } } } });
        async Task<ProviderAnswer> Asked(BillingCommand command, string status, bool ending) => (await Stripe((_, _) => (HttpStatusCode.OK, Sub(status, ending))).Provider.FindAsync(command, "k", default)).Answer;
        Expect(await Asked(new SetRenewal("sub_1", false), "active", true) == ProviderAnswer.Done && await Asked(new SetRenewal("sub_1", false), "active", false) == ProviderAnswer.NeverHappened
            && await Asked(new SetRenewal("sub_1", true), "canceled", false) == ProviderAnswer.NeverHappened, "renewal is read from the subscription");
        Expect(await Asked(new EndSubscription("sub_1"), "canceled", false) == ProviderAnswer.Done && await Asked(new EndSubscription("sub_1"), "active", false) == ProviderAnswer.NeverHappened, "and so is its end");
        // D572: what the checkout page says a plan includes, and saves, is what the rules and prices give.
        Expect(Swoovr.Client.BillingText.Includes("plus").Contains($"{MediaPolicy.ModeLimit(Swoovr.Domain.PlanTier.Plus)} photos") && Swoovr.Client.BillingText.Includes("plus").Contains($"{PhotoAlbumPolicy.MaxAlbums(Swoovr.Domain.PlanTier.Plus)} private albums")
            && Swoovr.Client.BillingText.Includes("premium").Contains($"{MediaPolicy.ModeLimit(Swoovr.Domain.PlanTier.Premium)} photos") && Swoovr.Client.BillingText.Includes("premium").Contains($"{PhotoAlbumPolicy.MaxAlbums(Swoovr.Domain.PlanTier.Premium)} private albums"), "the plan texts match the rules");
        Expect(Swoovr.Client.BillingText.Saving(new("plus", "month", "AUD", 7_99), new("plus", "year", "AUD", 79_99)) == "Save A$15.89" && Swoovr.Client.BillingText.Money("AUD", 14_99) == "A$14.99", "amounts and the yearly saving");
        // Paid invoices are the only proof of payment.
        const string price = """{"id":"price_1","object":"price","active":false,"product":"swoovr_plus","currency":"aud","unit_amount":799,"billing_scheme":"per_unit","lookup_key":"swoovr_plus_monthly_aud_v1","recurring":{"interval":"month","interval_count":1,"usage_type":"licensed"}}""";
        string Full(string status) => """{"id":"sub_1","object":"subscription","customer":"cus_1","status":"STATUS","cancel_at_period_end":false,"start_date":1700000000,"items":{"object":"list","data":[{"id":"si_1","object":"subscription_item","current_period_end":1900000000,"price":PRICE}]}}""".Replace("STATUS", status).Replace("PRICE", price);
        const string invoices = """{"object":"list","has_more":false,"data":[{"id":"in_1","object":"invoice","currency":"aud","amount_paid":799,"total_taxes":[{"amount":73}],"total_discount_amounts":[{"amount":100}],"created":1700000000,"lines":{"object":"list","data":[{"id":"il_1","object":"line_item","period":{"start":1700000000,"end":1800000000},"parent":{"type":"subscription_item_details","subscription_item_details":{"subscription_item":"si_1"}}}]},"payments":{"object":"list","data":[{"id":"inpay_1","object":"invoice_payment","status":"paid","amount_paid":799,"created":1700000000,"status_transitions":{"paid_at":1700000005},"payment":{"type":"payment_intent","payment_intent":"pi_1"}}]}}]}""";
        async Task<ProviderSubscription> Read(string status, string paid) => (await Stripe((r, _) => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath == "/v1/invoices" ? paid : Full(status))).Provider.SubscriptionAsync("sub_1", default))!;
        var active = await Read("active", invoices);
        Expect(active is { CustomerId: "cus_1", State: "active", Billing: BillingState.Active, Renews: true, PriceId: "price_1" } && active.Plan == PlanPrices.All[0] && active.PaidThrough == DateTimeOffset.FromUnixTimeSeconds(1800000000), "a plan, paid to the end of its last paid invoice; a price no longer sold still counts");
        Expect(active.Payments.Single() == new ProviderInvoicePayment("pi_1", new(7_99, "AUD"), new(73, "AUD"), new(1_00, "AUD"), DateTimeOffset.FromUnixTimeSeconds(1700000005)), "its payment, tax and discount");
        const string none = """{"object":"list","has_more":false,"data":[]}""";
        Expect(await Read("active", none) is { PaidThrough: null, Payments.Count: 0 }, "without a paid invoice nothing is paid, whatever the subscription says");
        foreach (var (word, state) in new[] { ("incomplete", BillingState.Incomplete), ("incomplete_expired", BillingState.Ended), ("past_due", BillingState.PastDue), ("unpaid", BillingState.PastDue), ("paused", BillingState.PastDue), ("something_new", BillingState.PastDue), ("canceled", BillingState.Ended) })
            Expect((await Read(word, none)).Billing == state, $"'{word}' is {state}");
        Expect(PaidAccess.EndsAt(BillingState.Incomplete, true, DateTimeOffset.UnixEpoch, null) is null && PaidAccess.EndsAt(BillingState.Active, true, null, null) is null && PaidAccess.EndsAt(BillingState.PastDue, true, DateTimeOffset.UnixEpoch, null) == DateTimeOffset.UnixEpoch.AddDays(7)
            && PaidAccess.EndsAt(BillingState.Active, false, DateTimeOffset.UnixEpoch, null) == DateTimeOffset.UnixEpoch && PaidAccess.EndsAt(BillingState.Ended, false, DateTimeOffset.UnixEpoch.AddDays(9), DateTimeOffset.UnixEpoch.AddDays(2)) == DateTimeOffset.UnixEpoch.AddDays(2), "how long a payment gives the plan");
        const string intent = """{"id":"pi_1","object":"payment_intent","customer":"cus_1","latest_charge":{"id":"ch_1","object":"charge","amount_refunded":300,"disputed":true,"balance_transaction":{"id":"txn_1","object":"balance_transaction","amount":799,"currency":"aud"}}}""";
        const string back = """{"object":"list","has_more":false,"data":[{"id":"re_1","object":"refund","amount":300,"currency":"aud","status":"succeeded","created":1700000000},{"id":"re_2","object":"refund","amount":100,"currency":"aud","status":"failed","created":1700000000}]}""";
        const string disputes = """{"object":"list","has_more":false,"data":[{"id":"dp_1","object":"dispute","amount":799,"currency":"aud","status":"won","created":1700000000},{"id":"dp_2","object":"dispute","amount":799,"currency":"aud","status":"warning_needs_response","created":1700000000}]}""";
        var paidBack = (await Stripe((r, _) => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath switch { "/v1/refunds" => back, "/v1/disputes" => disputes, _ => intent })).Provider.PaymentAsync("pi_1", default))!;
        Expect(paidBack.Settlement == new Settlement(new(7_99, "AUD"), 1m) && paidBack.Refunds.Single().Reference == "re_1" && paidBack.Disputes.Single() is { Reference: "dp_1", Returned: true }, "money that really went back: no failed refund, no mere inquiry");
        Expect(await Stripe((_, _) => (HttpStatusCode.NotFound, Error("invalid_request_error", "resource_missing"))).Provider.SubscriptionAsync("sub_1", default) is null, "an unknown subscription");

        // The catalogue.
        string Listed(long amount, string product = "swoovr_plus", bool active = true, string usage = "licensed", string scheme = "per_unit", object? pack = null) => JsonSerializer.Serialize(new { @object = "list", data = new[] { new { id = "price_1", @object = "price", active, product, currency = "aud", unit_amount = amount, billing_scheme = scheme, transform_quantity = pack, lookup_key = "swoovr_plus_monthly_aud_v1", recurring = new { interval = "month", interval_count = 1, usage_type = usage } } } });
        var plus = PlanPrices.Find(Swoovr.Domain.PlanTier.Plus, BillingInterval.Month)!;
        async Task<string?> Price(string json) => await new StripeCatalogue(StripeSettings.Read("rk_test_x", null, null).Client(new HttpClient(new Answers((_, _) => (HttpStatusCode.OK, json))))).PriceAsync(plus, default);
        Expect(await Price(Listed(7_99)) == "price_1", "the approved price is used");
        Expect(await Price(Listed(9_99)) is null && await Price(Listed(7_99, "swoovr_premium")) is null && await Price(Listed(7_99, active: false)) is null && await Price("""{"object":"list","data":[]}""") is null, "a changed, moved, switched-off or missing price is refused");
        Expect(await Price(Listed(7_99, usage: "metered")) is null && await Price(Listed(7_99, scheme: "tiered")) is null && await Price(Listed(7_99, pack: new { divide_by = 2, round = "up" })) is null, "so is one billed by use, in tiers or in packages, even at the right amount");
        Console.WriteLine($"PASS: Stripe adapter ({checks}): test keys only, approved prices, idempotent changes, clear refusals (offline).");
    }

    /// <summary>
    /// Against Stripe's own test side, only when asked for with --stripe-test-mode and a test key in SWOOVR_STRIPE_SECRET_KEY. It
    /// makes the test catalogue, one customer and its subscription, and removes the customer again.
    /// </summary>
    public static async Task RunAgainstStripeTestMode()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Stripe test-mode check failed: " + what); Interlocked.Increment(ref checks); Console.WriteLine("  ok " + what); }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = StripeSettings.Read(Environment.GetEnvironmentVariable("SWOOVR_STRIPE_SECRET_KEY"), null, null).Client(http);
        var provider = new StripeBillingProvider(client, BillingEnvironment.Test); var catalogue = new StripeCatalogue(client);
        foreach (var line in await catalogue.EnsureAsync(default)) Console.WriteLine("  " + line);
        Expect((await catalogue.EnsureAsync(default)).All(l => l.EndsWith("(already there)")), "the catalogue is made once");
        foreach (var plan in PlanPrices.All) Expect(await catalogue.PriceAsync(plan, default) is not null, plan.Key + " matches");

        string Key() => "swoovr-" + Guid.NewGuid().ToString("N");
        var made = Key(); var customer = await provider.ExecuteAsync(new CreateCustomer(Guid.NewGuid()), made, default);
        try
        {
            var stored = await new CustomerService(client).GetAsync(customer);
            Expect(!stored.Livemode && stored.Email is null && stored.Name is null, "a test customer without a name or email");
            var fields = stored.Metadata[StripeBillingProvider.AccountMetadata];
            Expect(await provider.ExecuteAsync(new CreateCustomer(Guid.Parse(fields)), made, default) == customer, "the same key gives the same customer");
            ProviderFinding found = new(ProviderAnswer.NeverHappened);
            for (var i = 0; i < 20 && found.Answer != ProviderAnswer.Done; i++) { await Task.Delay(3000); found = await provider.FindAsync(new CreateCustomer(Guid.Parse(fields)), made, default); }
            Expect(found.Reference == customer, "it is found by its operation");
            await new PaymentMethodService(client).AttachAsync("pm_card_visa", new PaymentMethodAttachOptions { Customer = customer });
            var method = (await new CustomerPaymentMethodService(client).ListAsync(customer)).Data[0].Id;
            var subscription = await new SubscriptionService(client).CreateAsync(new SubscriptionCreateOptions { Customer = customer, DefaultPaymentMethod = method, Items = [new() { Price = await catalogue.PriceAsync(PlanPrices.All[0], default) }], Expand = ["latest_invoice.payments"] });
            Expect(await provider.SubscriptionAsync(subscription.Id, default) is { Billing: BillingState.Active, Renews: true } s && s.CustomerId == customer && s.Plan == PlanPrices.All[0] && s.PaidThrough > DateTimeOffset.UtcNow.AddDays(27) && s.Payments.Single().Amount == PlanPrices.All[0].Price, "an active subscription, paid for a month");
            var off = Key(); await provider.ExecuteAsync(new SetRenewal(subscription.Id, false), off, default);
            Expect(await provider.SubscriptionAsync(subscription.Id, default) is { State: "active", Renews: false } && (await provider.FindAsync(new SetRenewal(subscription.Id, false), off, default)).Answer == ProviderAnswer.Done, "renewal off, still active");
            await provider.ExecuteAsync(new SetRenewal(subscription.Id, true), Key(), default);
            Expect(await provider.SubscriptionAsync(subscription.Id, default) is { Renews: true }, "renewal on again");
            var intent = subscription.LatestInvoice.Payments.Data[0].Payment.PaymentIntentId;
            var part = Key(); var refund = await provider.ExecuteAsync(new RefundPayment(intent, 3_00, "AUD", false), part, default);
            Expect((await provider.FindAsync(new RefundPayment(intent, 3_00, "AUD", false), part, default)).Reference == refund && await provider.ExecuteAsync(new RefundPayment(intent, 3_00, "AUD", false), part, default) == refund, "a part refund is made once and found");
            Expect(await provider.PaymentAsync(intent, default) is { Settlement: { } settled } back && back.CustomerId == customer && settled.Amount.Currency == "AUD" && back.Refunds.Single().Reference == refund && back.Disputes.Count == 0, "its settlement and refund are read back");
            var refused = false; try { await provider.ExecuteAsync(new RefundPayment(intent, 7_99, "AUD", false), Key(), default); } catch (BillingRefusedException) { refused = true; }
            Expect(refused, "more than is left is refused");
            var end = Key(); await provider.ExecuteAsync(new EndSubscription(subscription.Id), end, default);
            Expect((await provider.FindAsync(new EndSubscription(subscription.Id), end, default)).Answer == ProviderAnswer.Done && await provider.SubscriptionAsync(subscription.Id, default) is { Billing: BillingState.Ended, Renews: false, EndedAt: not null }, "ended");
        }
        finally { await new CustomerService(client).DeleteAsync(customer); }
        await Task.WhenAll(PlanPrices.All.Select((plan, i) => RenewAsync(client, provider, catalogue, plan, cancel: i % 2 == 1, Expect)).Append(CheckoutAsync(client, provider, catalogue, Expect)));
        Console.WriteLine($"PASS: Stripe test mode ({checks}).");
    }

    /// <summary>D572: one plan through time on Stripe's test clock: paid, renewed, then either cancelled to its end or declined. Deleting the clock deletes its customer.</summary>
    private static async Task RenewAsync(IStripeClient client, StripeBillingProvider provider, StripeCatalogue catalogue, PlanPrice plan, bool cancel, Action<bool, string> expect)
    {
        var clocks = new Stripe.TestHelpers.TestClockService(client); var start = DateTime.UtcNow; var at = start;
        DateTime Later() => at = plan.Interval == BillingInterval.Year ? at.AddYears(1) : at.AddMonths(1);
        var clock = await clocks.CreateAsync(new() { FrozenTime = start });
        async Task Advance()
        {
            // Two hours over: Stripe leaves a renewal invoice open for an hour before it charges.
            await clocks.AdvanceAsync(clock.Id, new() { FrozenTime = Later().AddHours(2) });
            for (var i = 0; i < 60; i++) { await Task.Delay(2000); if ((await clocks.GetAsync(clock.Id)).Status == "ready") return; }
            throw new Exception("Stripe's test clock didn't finish.");
        }
        try
        {
            var customer = await new CustomerService(client).CreateAsync(new CustomerCreateOptions { TestClock = clock.Id });
            async Task<string> Card(string card) => (await new PaymentMethodService(client).AttachAsync(card, new PaymentMethodAttachOptions { Customer = customer.Id })).Id;
            var id = (await new SubscriptionService(client).CreateAsync(new SubscriptionCreateOptions { Customer = customer.Id, DefaultPaymentMethod = await Card("pm_card_visa"), Items = [new() { Price = await catalogue.PriceAsync(plan, default) }] })).Id;
            bool Until(DateTimeOffset? paid, DateTime expected) => paid is { } p && Math.Abs((p.UtcDateTime - expected).TotalHours) < 3;
            var bought = (await provider.SubscriptionAsync(id, default))!;
            expect(bought.Plan == plan && bought.Payments.Single().Amount == plan.Price && Until(bought.PaidThrough, plan.Interval == BillingInterval.Year ? start.AddYears(1) : start.AddMonths(1)), plan.Key + ": bought and paid for one period");
            await Advance(); var renewed = (await provider.SubscriptionAsync(id, default))!;
            expect(renewed is { Billing: BillingState.Active, Payments.Count: 2 } && renewed.PaidThrough > bought.PaidThrough!.Value.AddDays(27), plan.Key + ": renewed and paid again");
            if (cancel) await provider.ExecuteAsync(new SetRenewal(id, false), "swoovr-" + Guid.NewGuid().ToString("N"), default);
            else await new SubscriptionService(client).UpdateAsync(id, new SubscriptionUpdateOptions { DefaultPaymentMethod = await Card("pm_card_chargeCustomerFail") });
            await Advance(); var after = (await provider.SubscriptionAsync(id, default))!;
            if (cancel) expect(after is { Billing: BillingState.Ended, Renews: false, Payments.Count: 2 } && after.PaidThrough == renewed.PaidThrough && PaidAccess.EndsAt(after.Billing, after.Renews, after.PaidThrough, after.EndedAt) <= after.PaidThrough, plan.Key + ": cancelled, kept to the end of the paid time, never charged again");
            else expect(after is { Billing: BillingState.PastDue, Payments.Count: 2 } && after.PaidThrough == renewed.PaidThrough, plan.Key + ": a declined renewal adds no paid time");
        }
        finally { await clocks.DeleteAsync(clock.Id); }
    }

    /// <summary>D572: the checkout form and portal as members get them, a first payment that is declined, and a dispute.</summary>
    private static async Task CheckoutAsync(IStripeClient client, StripeBillingProvider provider, StripeCatalogue catalogue, Action<bool, string> expect)
    {
        var checkout = new StripeCheckout(client, catalogue); var returnTo = new Uri("http://localhost:5081/account/membership");
        var customer = await provider.ExecuteAsync(new CreateCustomer(Guid.NewGuid()), "swoovr-" + Guid.NewGuid().ToString("N"), default);
        try
        {
            foreach (var plan in PlanPrices.All)
            {
                var one = await checkout.StartAsync(customer, plan, returnTo, default);
                expect(one.ClientSecret.StartsWith(one.Id, StringComparison.Ordinal) && await checkout.ReadAsync(one.Id, default) is { State: CheckoutState.Open, SubscriptionId: null } read && read.CustomerId == customer, plan.Key + ": the form opens at the approved price");
            }
            var last = await checkout.StartAsync(customer, PlanPrices.All[0], returnTo, default);
            expect(await checkout.CloseOpenAsync(customer, default) && await checkout.ReadAsync(last.Id, default) is { State: CheckoutState.Expired } && await checkout.ReadAsync("cs_test_unknown", default) is null, "open forms are closed");
            expect((await checkout.ManageAsync(customer, returnTo, default)).Host == "billing.stripe.com", "the member's billing page opens");
            var bad = await new PaymentMethodService(client).AttachAsync("pm_card_chargeCustomerFail", new PaymentMethodAttachOptions { Customer = customer });
            var declined = await new SubscriptionService(client).CreateAsync(new SubscriptionCreateOptions { Customer = customer, DefaultPaymentMethod = bad.Id, PaymentBehavior = "allow_incomplete", Items = [new() { Price = await catalogue.PriceAsync(PlanPrices.All[0], default) }] });
            var unpaid = (await provider.SubscriptionAsync(declined.Id, default))!;
            expect(unpaid is { Billing: BillingState.Incomplete, PaidThrough: null, Payments.Count: 0 } && PaidAccess.EndsAt(unpaid.Billing, unpaid.Renews, unpaid.PaidThrough, unpaid.EndedAt) is null, "a declined first payment gives nothing");
            expect((await checkout.SubscriptionsAsync(customer, default)).SequenceEqual([declined.Id]), "but it is seen, so nothing is sold beside it");
            await provider.ExecuteAsync(new EndSubscription(declined.Id), "swoovr-" + Guid.NewGuid().ToString("N"), default);
            var disputed = await new PaymentMethodService(client).AttachAsync("pm_card_createDispute", new PaymentMethodAttachOptions { Customer = customer });
            var bought = await new SubscriptionService(client).CreateAsync(new SubscriptionCreateOptions { Customer = customer, DefaultPaymentMethod = disputed.Id, Items = [new() { Price = await catalogue.PriceAsync(PlanPrices.All[2], default) }] });
            var reference = (await provider.SubscriptionAsync(bought.Id, default))!.Payments.Single().Reference; ProviderPayment? payment = null;
            for (var i = 0; i < 20 && payment is not { Disputes.Count: 1 }; i++) { await Task.Delay(2000); payment = await provider.PaymentAsync(reference, default); }
            expect(payment!.Disputes.Single() is { Returned: false } d && d.Amount == PlanPrices.All[2].Price, "a disputed payment is seen as taken back");
        }
        finally { await new CustomerService(client).DeleteAsync(customer); }
    }
}
