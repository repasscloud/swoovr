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
        return s.State == "pastDue" ? s.Provider == "stripe" ? "Your last payment didn't go through. Update your card to keep your plan." : $"Your last payment didn't go through. Update how you pay in {Store(s.Provider)} to keep your plan."
            : until is null ? "Waiting for your payment to be confirmed."
            : s.Renews ? $"Renews on {until}." : $"Cancelled. You keep your plan until {until}; it won't renew.";
    }

    /// <summary>D574 (B031): who takes the payment. A store's subscription can only be changed in that store.</summary>
    public static string Store(string provider) => provider switch { "apple" => "the App Store", "google" => "Google Play", _ => "Stripe" };
    public static string BilledBy(string provider) => provider switch { "apple" => "Apple App Store", "google" => "Google Play", _ => "Swoovr website, through Stripe" };
    public static string ManageLabel(string provider) => provider == "apple" ? "Open Apple" : "Open Google Play";
    public static string ManageHelp(string provider) => provider == "apple"
        ? "You bought this plan on an iPhone or iPad. To change how you pay or to cancel, open Settings on that device, then your name and Subscriptions. You can also use Apple's page, signed in with the same Apple account."
        : "You bought this plan on an Android device. To change how you pay or to cancel, open the Play Store on that device, then your profile picture and Payments & subscriptions. You can also use Google's page, signed in with the same Google account.";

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
