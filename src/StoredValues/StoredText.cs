using System.Globalization;
using System.Text.Json;
using Goodb.Abstractions.Mapping;

namespace Goodb.StoredValues;

/// <summary>
/// The text that a value of a type without one of its own in JSON and SQLite is written as, which is what columns hold:
/// the single source of the providers, for a column of one value, for a collection of values and for the list of
/// <c>in</c>. This file is compiled into each provider, so that none of it is public.
/// </summary>
internal static class StoredText
{
    // One width, so that the order of the texts is the order of the values. 'std::now()' is rendered to the same.
    private const string MomentFormat = "yyyy-MM-dd HH:mm:ss.ffffff";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Moment(UtcInstant instant) =>
        instant.Value.ToString(MomentFormat, Invariant);

    public static string Moment(WallClockDateTime wallClock) =>
        wallClock.Value.ToString(MomentFormat, Invariant);

    // A text without an offset is in UTC. Also reads what other tools stored: more or fewer digits, a 'T', an offset.
    public static DateTime ReadMoment(string text) =>
        UtcInstant.FromStored(
            DateTime.Parse(
                text,
                Invariant,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            )
        );

    public static string Day(DateOnly day) => day.ToString(@"yyyy\-MM\-dd", Invariant);

    public static DateOnly ReadDay(string text) => DateOnly.Parse(text, Invariant);

    // PostgreSQL and the literals of the constraints stop at the microsecond; a seventh digit would order the text
    // after the value it equals there.
    public static TimeOnly ToMicrosecond(TimeOnly time) =>
        new(time.Ticks - (time.Ticks % TimeSpan.TicksPerMicrosecond));

    // As Microsoft.Data.Sqlite writes a time that it is given to bind.
    public static string Time(TimeOnly time)
    {
        var stored = ToMicrosecond(time);
        var format = stored.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff";

        return stored.ToString(format, Invariant);
    }

    public static TimeOnly ReadTime(string text) => TimeOnly.Parse(text, Invariant);

    public static string Uuid(Guid id) => id.ToString().ToUpperInvariant();

    // PostgreSQL gives a number where it makes the JSON itself; Goodb stores a text.
    public static decimal ReadDecimal(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number
            ? reader.GetDecimal()
            : decimal.Parse(reader.GetString()!, NumberStyles.Float, Invariant);
}
