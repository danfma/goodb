using System.Globalization;
using System.Text.Json;
using Goodb.Abstractions.Mapping;

namespace Goodb.StoredValues;

/// <summary>
/// The text that a value of a type without one of its own in JSON and SQLite is written as, for the collections of
/// values and the lists of <c>in</c> of the providers. A column of one value on SQLite holds the same text, which for a
/// <c>Uuid</c>, a time of day and a <c>Decimal</c> the driver writes; only a <c>Decimal</c> in a collection differs
/// (<see cref="CollectionDecimal"/>). This file is compiled into each provider, so that none of it is public.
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

    // As Microsoft.Data.Sqlite writes a time that it is given to bind.
    public static string Time(TimeOnly time)
    {
        var stored = StoredPrecision.TimeOfDay(time);
        var format = stored.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff";

        return stored.ToString(format, Invariant);
    }

    public static TimeOnly ReadTime(string text) => TimeOnly.Parse(text, Invariant);

    public static string Uuid(Guid id) => id.ToString().ToUpperInvariant();

    // A collection keeps the zeros that the value has.
    public static string CollectionDecimal(decimal number) => number.ToString(Invariant);

    // A column of one value has at least one place, as Microsoft.Data.Sqlite writes it, which a list of 'in' has to
    // match. The two forms are stored: neither may take the other's.
    public static string ColumnDecimal(decimal number) =>
        number.ToString("0.0###########################", Invariant);

    // PostgreSQL gives a number where it makes the JSON itself; Goodb stores a text.
    public static decimal ReadDecimal(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number
            ? reader.GetDecimal()
            : decimal.Parse(reader.GetString()!, NumberStyles.Float, Invariant);
}
