using System.Globalization;
using Swoovr.Contracts;
using Swoovr.Domain;

namespace Swoovr.Api.Places;

/// <summary>D528 (issue 823): the wire shapes of a place's hours, phone parts and card, to and from the domain.</summary>
public static class SwoovrPlaceDetailsMapping
{
    /// <summary>The domain hours for the wire hours, or a problem. Times are "HH:mm" (00:00–23:59).</summary>
    public static (PlaceOpeningHours? Hours, string? Problem) Hours(SwoovrPlaceHours? wire)
    {
        if (wire is null) return (null, null);
        if (wire.Days is null) return (null, "Give the opening hours for each day, or leave them unknown.");
        var days = new List<PlaceDayHours>();
        foreach (var day in wire.Days)
        {
            if (day is null || PlaceDetailsPolicy.Day(day.Day) is not { } weekday) return (null, "Name each day from sunday to saturday.");
            if (PlaceDetailsPolicy.State(day.State) is not { } state) return (null, "Each day is open, closed or open-24h.");
            var intervals = new List<PlaceInterval>();
            foreach (var interval in day.Intervals ?? [])
            {
                if (interval is null || Time(interval.Opens) is not { } opens || Time(interval.Closes) is not { } closes)
                    return (null, "Give opening times as HH:mm, for example 12:00.");
                intervals.Add(new(opens, closes, interval.NextDay));
            }
            days.Add(new(weekday, state, intervals.Count == 0 ? null : intervals));
        }
        var hours = new PlaceOpeningHours(days.OrderBy(d => d.Day).ToList());
        return PlaceDetailsPolicy.HoursProblem(hours) is { } problem ? (null, problem) : (hours, null);
    }

    static TimeOnly? Time(string? value) =>
        value is { Length: 5 } && TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static SwoovrPlaceInterval Wire(PlaceInterval interval) => new(Time(interval.Opens), Time(interval.Closes), interval.NextDay);

    public static SwoovrPlaceDayHours Wire(PlaceDayHours day) =>
        new(PlaceDetailsPolicy.Wire(day.Day), PlaceDetailsPolicy.Wire(day.State), day.Intervals is { Count: > 0 } list ? list.Select(Wire).ToList() : null);

    public static SwoovrPlaceHours? Wire(PlaceOpeningHours? hours) => hours is { Days.Count: > 0 } ? new(hours.Days.Select(Wire).ToList()) : null;

    public static SwoovrPlacePhone? Phone(SwoovrPlace p) =>
        p is { PhoneE164: { } e164, PhoneCountryCode: { } code, PhoneSubscriber: { } subscriber } ? new(e164, code, p.PhoneAreaCode, subscriber, p.PhoneExtension) : null;

    /// <summary>The member's place card: the country's own address order (D524), and today's hours only when reliable.</summary>
    public static SwoovrPlaceDetails Details(SwoovrPlace p, DateTimeOffset now)
    {
        var today = PlaceDetailsPolicy.Today(p.OpeningHours, p.TimeZone, now);
        return new(p.Id, p.Name, SwoovrPlacePolicy.Wire(p.Kind), p.Status == SwoovrPlaceStatus.Claimed, LocalAddress(p), p.CountryCode, p.Phone, Phone(p),
            p.Website, Wire(p.OpeningHours), PlaceDetailsPolicy.ValidTimeZone(p.TimeZone) ? p.TimeZone : null, PlaceDetailsPolicy.Wire(p.PriceLevel),
            today is null ? null : new(today.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Wire(today.Hours), today.FromYesterday is { } late ? Wire(late) : null));
    }

    /// <summary>The address in the country's own order (D524 templates). The invitation and calendar keep D491's format.</summary>
    public static string LocalAddress(SwoovrPlace p) =>
        PlaceAddressNormalizer.Display(p.CountryCode, p.AddressLine1, p.AddressLine2, p.DependentLocality, p.Suburb, p.State, p.Postcode);
}
