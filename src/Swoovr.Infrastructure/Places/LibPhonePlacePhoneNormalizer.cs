using PhoneNumbers;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Places;

/// <summary>
/// D524 (issue 822): place phone numbers through libphonenumber-csharp (pinned in the project file). E.164 without the
/// extension; the area code only where the numbering plan has a geographic one (libphonenumber metadata), so mobiles,
/// toll-free and other non-geographic numbers have none; the subscriber part keeps the country's own grouping. No fixed split.
/// </summary>
public sealed class LibPhonePlacePhoneNormalizer : IPlacePhoneNormalizer
{
    static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();

    public PlacePhone? Normalize(string? number, string? regionHint)
    {
        var text = SwoovrPlacePolicy.Clean(number);
        if (text is null || text.Length > 64) return null;
        var region = SwoovrPlacePolicy.Clean(regionHint)?.ToUpperInvariant();
        PhoneNumber parsed;
        try
        {
            // "+cc ..." carries its own country; a national form needs the place's country, and without one it can't be read.
            if (!text.StartsWith('+') && (region is null || !Util.GetSupportedRegions().Contains(region))) return null;
            parsed = Util.Parse(text, text.StartsWith('+') ? null : region);
        }
        catch (NumberParseException) { return null; }
        if (!Util.IsValidNumber(parsed)) return null;

        var extension = string.IsNullOrEmpty(parsed.Extension) ? null : parsed.Extension;
        var plain = parsed.HasExtension ? parsed.ToBuilder().ClearExtension().Build() : parsed;
        var callingCode = "+" + plain.CountryCode;
        var international = Util.Format(plain, PhoneNumberFormat.INTERNATIONAL);
        // The national significant number as the country groups it internationally: "+61 8 8212 5511" -> "8 8212 5511".
        var grouped = international.StartsWith(callingCode, StringComparison.Ordinal) ? international[callingCode.Length..].Trim() : Util.GetNationalSignificantNumber(plain);
        var areaLength = Util.GetLengthOfGeographicalAreaCode(plain);
        string? area = null;
        var subscriber = grouped;
        if (areaLength > 0)
        {
            area = Util.GetNationalSignificantNumber(plain)[..areaLength];
            subscriber = SkipDigits(grouped, areaLength);
        }
        return new(Util.Format(plain, PhoneNumberFormat.E164), callingCode, area, subscriber, extension,
            Util.GetRegionCodeForNumber(plain) ?? region ?? "ZZ", Wire(Util.GetNumberType(plain)), international,
            Util.Format(plain, PhoneNumberFormat.NATIONAL));
    }

    /// <summary>The grouped text after its first <paramref name="digits"/> digits, without leading separators.</summary>
    static string SkipDigits(string grouped, int digits)
    {
        var index = 0;
        for (var seen = 0; index < grouped.Length && seen < digits; index++)
            if (char.IsAsciiDigit(grouped[index])) seen++;
        return grouped[index..].TrimStart(' ', '-', '.', ')', '(').Trim();
    }

    static string Wire(PhoneNumberType type) => type switch
    {
        PhoneNumberType.FIXED_LINE => "fixed-line",
        PhoneNumberType.MOBILE => "mobile",
        PhoneNumberType.FIXED_LINE_OR_MOBILE => "fixed-line-or-mobile",
        PhoneNumberType.TOLL_FREE => "toll-free",
        PhoneNumberType.PREMIUM_RATE => "premium-rate",
        PhoneNumberType.SHARED_COST => "shared-cost",
        PhoneNumberType.VOIP => "voip",
        PhoneNumberType.PERSONAL_NUMBER => "personal",
        PhoneNumberType.PAGER => "pager",
        PhoneNumberType.UAN => "uan",
        PhoneNumberType.VOICEMAIL => "voicemail",
        _ => "unknown",
    };
}
