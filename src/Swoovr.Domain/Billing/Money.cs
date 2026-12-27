namespace Swoovr.Domain;

/// <summary>
/// B109: how many minor units make one unit, as Stripe expects them. The catalogue (docs/product/pricing) carries the same
/// factors, and a check keeps the two equal. A currency that isn't listed is refused rather than guessed.
/// </summary>
public static class BillingCurrencies
{
    private static readonly HashSet<string> ZeroDecimal = ["CLP", "JPY", "KRW", "VND"];
    private static readonly HashSet<string> TwoDecimal =
    [
        "AED", "ARS", "AUD", "BDT", "BRL", "CAD", "CHF", "CNY", "COP", "CZK", "DKK", "EGP", "EUR", "GBP", "HKD", "HUF", "IDR", "ILS", "INR", "ISK",
        "KES", "LKR", "MXN", "MYR", "NGN", "NOK", "NZD", "PEN", "PHP", "PKR", "PLN", "RON", "SAR", "SEK", "SGD", "THB", "TRY", "TWD", "UAH", "USD", "ZAR",
    ];

    public static bool Known(string? currency) => currency is not null && (TwoDecimal.Contains(currency) || ZeroDecimal.Contains(currency));

    public static int Factor(string currency) => ZeroDecimal.Contains(currency) ? 1 : TwoDecimal.Contains(currency) ? 100
        : throw new ArgumentException("Unknown billing currency.", nameof(currency));

    /// <summary>The smallest amount that can be charged. Stripe takes ISK with two decimals, always 00.</summary>
    public static int Step(string currency) => currency == "ISK" ? 100 : 1;
}

/// <summary>
/// B109: an amount in whole minor units with its currency. Calculations use decimal and say how they round; two currencies
/// never mix, and an overflow throws.
/// </summary>
public readonly record struct Money
{
    public Money(long minor, string currency)
    {
        if (!BillingCurrencies.Known(currency)) throw new ArgumentException("Unknown billing currency.", nameof(currency));
        if (minor % BillingCurrencies.Step(currency) != 0) throw new ArgumentException("Not a chargeable amount in this currency.", nameof(minor));
        (Minor, Currency) = (minor, currency);
    }

    public long Minor { get; }
    public string Currency { get; }

    /// <summary>An exact amount such as 7.99. Anything finer than the currency allows is refused, never rounded.</summary>
    public static Money From(decimal amount, string currency)
    {
        var minor = amount * BillingCurrencies.Factor(currency);
        return minor == decimal.Truncate(minor) ? new(decimal.ToInt64(minor), currency) : throw new ArgumentException("Finer than the currency's minor unit.", nameof(amount));
    }

    public decimal Amount => (decimal)Minor / BillingCurrencies.Factor(Currency);

    public static Money operator +(Money a, Money b) => new(checked(a.Minor + Same(a, b).Minor), a.Currency);
    public static Money operator -(Money a, Money b) => new(checked(a.Minor - Same(a, b).Minor), a.Currency);
    public static Money operator -(Money a) => new(checked(-a.Minor), a.Currency);

    /// <summary>A proportion of the amount, rounded to the smallest chargeable amount the way the caller says.</summary>
    public Money Multiply(decimal factor, MidpointRounding rounding)
    {
        var step = BillingCurrencies.Step(Currency);
        return new(checked(decimal.ToInt64(decimal.Round(Minor * factor / step, 0, rounding)) * step), Currency);
    }

    private static Money Same(Money a, Money b) => a.Currency is not null && a.Currency == b.Currency ? b : throw new InvalidOperationException("Amounts in different currencies can't be combined.");
}
