using System.Globalization;
using Swoovr.Contracts;

namespace Swoovr.Client;

/// <summary>D572 (issue 792): the words and amounts members see when they buy or manage a plan.</summary>
public static class BillingText
{
    public static string Plan(string tier) => tier switch { "plus" => "Swoovr Plus", "premium" => "Swoovr Premium", "free" => "Swoovr Free", _ => tier };

    /// <summary>Only what a plan really changes today; a check keeps the numbers equal to the rules.</summary>
    public static string Includes(string tier) => tier == "premium"
        ? "Everything in Plus, with up to 24 photos in each mode and 8 private albums."
        : "Up to 16 photos in each mode, 4 private albums, saved filters, sorting by compatibility and a wider search distance.";

    public static string Money(string currency, long minor) => (currency == "AUD" ? "A$" : currency + " ") + (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    public static string Price(PlanOffer offer) => Price(offer.Currency, offer.AmountMinor, offer.Interval);
    public static string Price(string currency, long minor, string interval) => $"{Money(currency, minor)} {(interval == "year" ? "a year" : "a month")}";
    public static string Saving(PlanOffer month, PlanOffer year) => $"Save {Money(year.Currency, 12 * month.AmountMinor - year.AmountMinor)}";
    public static string Next(string interval, DateTime today) => (interval == "year" ? today.AddYears(1) : today.AddMonths(1)).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    public static string Subscription(MemberSubscriptionView s)
    {
        var until = s.PaidThrough?.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        return s.State == "pastDue" ? "Your last payment didn't go through. Update your card to keep your plan."
            : until is null ? "Waiting for your payment to be confirmed."
            : s.Renews ? $"Renews on {until}." : $"Cancelled. You keep your plan until {until}; it won't renew.";
    }

    public static string Result(string? state) => state switch
    {
        "paid" => "Payment received. Your plan is active.",
        "open" => "Your payment wasn't finished, and you haven't been charged.",
        "expired" => "That checkout has expired, and you haven't been charged.",
        _ => "Your payment is being confirmed. Your plan starts as soon as it is.",
    };

    public static string Problem(string? code) => code switch
    {
        BillingProblems.AlreadySubscribed => "You already have a paid plan. You can manage it on Membership & billing.",
        BillingProblems.PaymentPending => "A payment is still being processed. Wait a few minutes before you try again.",
        BillingProblems.Complimentary => "You already have this plan for free. You can buy it when that ends.",
        BillingProblems.ComplimentaryLower => "Confirm that you want to pay now while your complimentary plan is running.",
        _ => "Payments aren't available right now. Nothing was charged. Try again later.",
    };
}
