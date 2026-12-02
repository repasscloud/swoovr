using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Persistence;

/// <summary>
/// D528 (issue 823): a place's weekly hours as one jsonb document:
/// <c>{"days":[{"day":"friday","state":"open","intervals":[{"opens":"12:00:00","closes":"02:00:00","nextDay":true}]}]}</c>.
/// Days and states are stored by name, so reordering an enum never changes stored meaning.
/// </summary>
public static class PlaceHoursJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write(PlaceOpeningHours hours) => JsonSerializer.Serialize(hours, Options);
    public static PlaceOpeningHours Read(string json) => JsonSerializer.Deserialize<PlaceOpeningHours>(json, Options)!;

    public static readonly ValueConverter<PlaceOpeningHours?, string?> Converter = new(
        hours => hours == null ? null : Write(hours),
        json => json == null ? null : Read(json));

    public static readonly ValueComparer<PlaceOpeningHours?> Comparer = new(
        (a, b) => (a == null ? null : Write(a)) == (b == null ? null : Write(b)),
        hours => hours == null ? 0 : Write(hours).GetHashCode(),
        hours => hours == null ? null : Read(Write(hours)));
}
